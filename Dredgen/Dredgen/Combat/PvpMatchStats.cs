using System.Numerics;
using Smn = LocalToolkit.PvpSummonerPolicy;
using War = LocalToolkit.PvpWarriorPolicy;

namespace LocalToolkit;

// Only the framework thread updates this ledger. Match delayed effects to a
// confirmed request, never treat a missing reply as a rejection or a hit.
internal sealed partial class PvpMatchStats
{
    internal sealed class Row
    {
        internal int Attempts, Confirmed, LocalRejects, ServerRejects, Hits;
        internal long Damage;
        internal int Unknown => Attempts - Confirmed - LocalRejects - ServerRejects;
    }

    // Each target has several effect slots. A source-side Inner Release identifies
    // the delayed packet even when no enemy received the Guard restriction.
    internal struct ScreamEffects
    {
        private uint targets;
        private bool release;
        internal readonly int? Count => release ? BitOperations.PopCount(targets) : null;

        internal void Observe(int target, byte type, ushort value, byte param4)
        {
            var source = (param4 & 0x80) != 0;
            if (source && type == 15 && value == War.Release) release = true;
            if (!source && type == 14 && value == 3021 && (uint)target < 32)
                targets |= 1u << target;
        }
    }

    internal readonly record struct Reply(long At, uint Action, uint Sequence, uint Error = 0,
        int Hits = 0, long Damage = 0, bool OwnedTurret = false, bool OwnedPet = false, int? ScreamTargets = null,
        WhiteEffect White = WhiteEffect.None, uint EffectTarget = 0, uint Global = 0,
        long SourceHeal = 0, bool SelfMarker = false, NinjaEffect Ninja = NinjaEffect.None);
    private readonly record struct Request(long At, uint Action, uint Sequence, PvpTargetRetry.Aim Aim, bool Execution = false);
    internal PvpTargetRetry TargetRetry { get; } = new();
    private readonly List<Request> open = [];
    private readonly Dictionary<uint, long> delayed = [];
    private readonly Dictionary<uint, Row> rows = [];
    internal IReadOnlyDictionary<uint, Row> Rows => rows;
    private long turretUntil, wildfireUntil;
    private const uint SheltronBurst = 29068;
    private long? sheltronConfirmedAt;
    private (long At, uint Sequence)? pendingScream;
    private int screamReplies, screamTargets;
    internal string ScreamText => rows.TryGetValue(War.Scream, out var row) && row.Confirmed > 0
        ? $"　怒号禁防 {screamTargets} 人次，效果回执 {screamReplies}/{row.Confirmed}" : "";
    private uint activeSummon;
    private long summonedAt;
    private Request? last;
    private long nextAuto, nextFastGuard;
    private readonly Dictionary<uint, long> nextFastSupplement = [];
    private uint latestSupplementSequence, latestSprintSequence;
    private long nextSprintRetry;
    internal long? SprintRetryAt { get; private set; }
    internal long? SprintLatency { get; private set; }
    private Reply? supplementRejection;
    internal long GuardReadyAt { get; private set; }
    // A confirmed Recuperate permits an earlier readiness check under focus.
    // The caller must still read actual HP/MP, action lock and game readiness.
    private long? urgentHealAt;
    internal bool CanRecheckHeal(long now) => urgentHealAt is { } at && now - at is >= 0 and < 300;

    // Read immediately after Receive. Only shorten our provisional hold.
    // The normal action, resource and status checks still run on the next poll.
    internal long SupplementReadyAt(uint action, long normalReadyAt) =>
        supplementRejection is { } reply && reply.Action == action
            ? Math.Min(normalReadyAt, reply.At + 500) : normalReadyAt;

    // A false return plus a changed sequence or an occupied queue does not
    // establish ownership. Keep it unknown, never attach a foreign receipt.
    internal void Uncertain(long now, uint action)
    {
        if (!rows.TryGetValue(action, out var row)) rows[action] = row = new();
        ++row.Attempts;
        nextAuto = Math.Max(nextAuto, now + (action == PvpMachinistPolicy.Spite ? 2400 : 1100));
    }

    internal void Submit(long now, uint action, uint sequence, bool accepted, PvpTargetRetry.Aim aim = default)
    {
        if (action == PvpAbilityPolicy.Recuperate) urgentHealAt = null;
        supplementRejection = null;
        SprintRetryAt = SprintLatency = null;
        latestSprintSequence = accepted && action == PvpAbilityPolicy.Sprint ? sequence : 0;
        latestSupplementSequence = accepted && action is PvpAbilityPolicy.Recuperate or PvpAbilityPolicy.Purify
            ? sequence : 0;
        if (!rows.TryGetValue(action, out var row)) rows[action] = row = new();
        ++row.Attempts;
        if (!accepted)
        {
            ++row.LocalRejects;
            nextAuto = Math.Max(nextAuto, now + 200);
            return;
        }
        // Keep the normal poll interval once the actual effect arrives. Short
        // weaves can legitimately be confirmed in as little as 100 ms.
        var guard = action == PvpAbilityPolicy.Guard;
        nextAuto = now + (guard ? 1100 : 200);
        if (guard) GuardReadyAt = now + 1500;
        var request = new Request(now, action, sequence, aim);
        if (action is Blade or BladeEnd) BeginBlade(request);
        last = request;
        open.RemoveAll(x => now - x.At > 5000);
        open.Add(request);
    }

    // Never hold manual inputs. The client can clear AnimationLock before the
    // server has answered, particularly when an action is rejected.
    // A self-only wake cannot retire somebody else's outstanding receipt.
    internal bool CanProbeHeal(long now) => last == null && now >= nextAuto;

    internal bool Waiting(long now, uint handled)
    {
        if (now < nextAuto) return true;
        if (last is not { } pending) return false;
        if ((pending.Sequence == 0 || pending.Sequence != handled || now - pending.At < 450) &&
            now - pending.At < (pending.Action == PvpMachinistPolicy.Spite ? 2400 : 1100))
            return true;
        last = null;
        return false;
    }

    // Demi-Bahamut's Megaflare and Wyrmwave, or Demi-Phoenix's Scarlet Flame.
    // Exclude healing, periodic ticks and the player's own follow-up actions.
    internal static uint SummonFor(uint action) => action switch
    {
        29675 or 29676 => Smn.Bahamut,
        29681 => Smn.Phoenix,
        _ => 0,
    };

    internal bool Receive(Reply e)
    {
        supplementRejection = null;
        SprintRetryAt = SprintLatency = null;
        AidRecheckAt = null;
        LastAttribution = null;
        NinjaReceipt = null;
        var id = e.Action;
        if (id is 29558 or >= 29423 and <= 29427) return BladeEffect(e);
        if (id is Blade or BladeEnd && (e.OwnedPet || e.OwnedTurret || e.Sequence == 0 && e.Error == 0))
            return false;
        if (id is 39187 or 39188 or 29559 or 41477) return FollowUp(e);
        if (id is 29515 or 29516)
        {
            if (e.OwnedPet || e.OwnedTurret) return false;
            if (e.Sequence == 0 && e.Error == 0) return NinjaReceived(e);
        }
        var white = id is PvpWhiteMagePolicy.Cure or PvpWhiteMagePolicy.Miracle;
        if (white)
        {
            if (e.OwnedPet || e.OwnedTurret) return false;
            if (e.Sequence == 0 && e.Error == 0) return WhiteReceived(e);
        }
        if (id == War.Scream)
        {
            if (e.OwnedPet || e.OwnedTurret) return false;
            if (e.Sequence == 0 && e.Error == 0)
            {
                // CN replays show a single effect about 1.2s after the numbered
                // confirmation. Keep control effects separate from damage hits.
                if (pendingScream is not { } pending || e.At - pending.At is < 500 or > 2500 ||
                    e.ScreamTargets is not int count || count is < 0 or > 32) return false;
                pendingScream = null;
                ++screamReplies;
                screamTargets += count;
                return true;
            }
        }
        if (id == SheltronBurst)
        {
            // The owner's shield expires once, about four seconds after confirmation.
            // Its separate effect packet contains all targets and has no source sequence.
            if (e.OwnedPet || e.OwnedTurret || e.Sequence != 0 || e.Error != 0 ||
                sheltronConfirmedAt is not long start || e.At - start is < 3500 or > 4500 ||
                e.Hits <= 0 || e.Damage <= 0) return false;
            sheltronConfirmedAt = null;
            id = PvpPaladinPolicy.Sheltron;
        }
        else if (e.OwnedPet)
        {
            id = SummonFor(id);
            if (id == 0 || id != activeSummon || e.Error != 0 || e.Sequence != 0 ||
                e.Hits <= 0 || e.Damage <= 0 || e.At < summonedAt || e.At - summonedAt > 20000) return false;
        }
        else if (e.Error != 0 || e.Sequence != 0)
        {
            if (id == PvpPaladinPolicy.Sheltron && e.OwnedTurret) return false;
            // Some server rejections carry sequence 0. Attribute only a single
            // recent request of the same action, never a previous use.
            var index = -1;
            for (var i = open.Count - 1; i >= 0; --i)
            {
                var r = open[i];
                if (r.Action != id || e.At < r.At || e.At - r.At > 5000) continue;
                if (e.Sequence == 0)
                {
                    if (e.At - r.At > 1000) continue;
                    if (index >= 0) return false;
                }
                else if (r.Sequence != e.Sequence) continue;
                index = i;
                if (e.Sequence != 0) break;
            }
            if (index < 0)
            {
                if (e.Error == 0)
                {
                    CancelSpecial(id, e.Sequence);
                    if (id is Blade or BladeEnd) CancelBlade(id, e.Sequence);
                    if (white) Receipt(id) = default;
                    delayed.Remove(id);
                    if (id == 29412) turretUntil = 0;
                    if (id == 29409) wildfireUntil = 0;
                    if (id == PvpPaladinPolicy.Sheltron) sheltronConfirmedAt = null;
                    if (id == War.Scream && pendingScream?.Sequence != e.Sequence) pendingScream = null;
                    if (id is Smn.Bahamut or Smn.Phoenix) activeSummon = 0;
                }
                return false;
            }
            var request = open[index];
            open.RemoveAt(index);
            if (id is 29515 or 29516)
            {
                var victim = (uint)request.Aim.Target;
                if (victim is 0 or 0xE0000000) victim = e.EffectTarget;
                if (victim is not (0 or 0xE0000000) && (e.EffectTarget == 0 || e.EffectTarget == victim))
                    NinjaReceipt = (victim, request.Sequence);
            }
            TargetRetry.Resolve(request.At, request.Aim, e);
            RecordExecutionReply(request, e);
            var current = last == request;
            if (current) last = null;
            var row = rows[id];
            if (id == PvpAbilityPolicy.Sprint && e.Sequence != 0)
            {
                SprintLatency = e.At - request.At;
                // Only relax Sprint's own speculative timer for a recent, exact
                // rejection. Never release another action or enqueue a retry.
                if (current && e.Error == 582 && e.Sequence == latestSprintSequence &&
                    SprintLatency <= 1000 && e.At >= nextSprintRetry)
                {
                    SprintRetryAt = e.At + 300;
                    nextSprintRetry = e.At + 2000;
                }
            }
            if (e.Error != 0)
            {
                if (id == 39186) special.Remove(id);
                ++row.ServerRejects;
                if (current && e.Error is 562 or 563 or 564 or 566 && e.Sequence != 0 && PvpWhiteMagePolicy.Aid(id) &&
                    request.Aim.Target is not (0 or 0xE0000000) && request.Aim.Range > 0)
                    AidRecheckAt = e.At + 300;
                // Guard can be rejected as crowd control ends. Only release
                // our own provisional delay on a timely, matched rejection.
                // Leave manual input, active Guard and the game cooldown alone.
                if (e.Error == 579 && id == PvpAbilityPolicy.Guard && current &&
                    e.At - request.At <= 1000 && e.At >= nextFastGuard)
                {
                    nextAuto = GuardReadyAt = e.At + 200;
                    nextFastGuard = e.At + 2000;
                }
                else if (e.Error == 579)
                {
                    nextAuto = Math.Max(nextAuto, e.At + 500);
                    // Only the newest numbered Purify or Recuperate request may
                    // release its own longer hold. Rate-limit each independently.
                    if (current && e.Sequence != 0 && e.Sequence == latestSupplementSequence &&
                        e.At - request.At <= 1000 && e.At >= nextFastSupplement.GetValueOrDefault(id))
                    {
                        supplementRejection = e;
                        nextFastSupplement[id] = e.At + 2000;
                    }
                }
                return true;
            }
            ++row.Confirmed;
            if (id is Blade or BladeEnd && e.Damage == 0)
            {
                ConfirmBlade(request, e);
                return true;
            }
            if (id is 29515 or 29516 or 29514 or 41476)
            {
                ConfirmSpecial(request, e);
                if (id is 29515 or 29516) return true;
            }
            if (id == 39186 && e.Damage > 0) special.Remove(id);
            // Sprint has no delayed damage. The unnumbered buff effect is
            // not a second confirmation and must not wake the retry path.
            if (id == PvpAbilityPolicy.Sprint) return true;
            if (white)
            {
                Receipt(id) = new(e.At, (uint)request.Aim.Target);
                WhiteReceived(e);
                return true;
            }
            if (id == PvpAbilityPolicy.Recuperate && current && e.At - request.At <= 500 &&
                e.Sequence != 0 && e.Sequence == latestSupplementSequence)
                urgentHealAt = Math.Max(request.At + 750, e.At + 500);
            if (id == War.Scream)
            {
                pendingScream = (e.At, e.Sequence);
                return true;
            }
            if (id == PvpPaladinPolicy.Sheltron)
            {
                sheltronConfirmedAt = e.At;
                return true;
            }
            if (id == 29412) turretUntil = e.At + 12500;
            if (id == 29409) wildfireUntil = e.At + 10500;
            if (id is Smn.Bahamut or Smn.Phoenix)
            {
                activeSummon = id;
                summonedAt = e.At;
            }
            if (e.Damage == 0) delayed[id] = e.At + 3500;
            else delayed.Remove(id);
        }
        else if (id == 29413)
        {
            if (!e.OwnedTurret || turretUntil == 0 || e.At > turretUntil) return false;
            id = 29412;
        }
        else if (id is 29410 or 29411)
        {
            if (wildfireUntil == 0 || e.At > wildfireUntil) return false;
            id = 29409;
        }
        else if (!delayed.Remove(id, out var until) || e.At > until)
        {
            if (id is Smn.Bahamut or Smn.Phoenix) activeSummon = 0;
            return false;
        }
        if (id is 29514 or 41476 && e.Sequence == 0 && special.TryGetValue(id, out var field) &&
            e.At - field.At is >= 0 and <= 1600 && e.Damage == 0 && e.Global != 0)
            special[id] = field with { At = e.At };
        // The ground cast confirms the summon. Its damage comes exclusively
        // from the owned pet effects above, never from the player's packet.
        if (!e.OwnedPet && id is Smn.Bahamut or Smn.Phoenix) return true;
        if (e.Damage > 0 && e.Hits > 0 && rows.TryGetValue(id, out var credit))
        {
            credit.Hits += e.Hits;
            credit.Damage += e.Damage;
        }
        return true;
    }
}
