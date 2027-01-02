using System.Numerics;

namespace LocalToolkit;

// Applies to actions chosen by DREDGEN only. A game key never enters this policy.
internal static class PvpWhiteMagePolicy
{
    internal const uint Job = 24, Glare = 29223, Cure = 29224, CureArea = 29225, Aquaveil = 29227,
        Miracle = 29228, Transformed = 3085, Mech = 1420;
    internal static bool HardCast(uint id) => id is Glare or Cure;
    internal static bool Aid(uint id) => id is Cure or CureArea or Aquaveil;

    // CN ActionTransient 29228. Ordinary mounts and knockback immunity alone
    // do not establish control immunity. Never exclude a target from damage here.
    internal static bool CanTransform(bool player, ReadOnlySpan<uint> effects)
    {
        if (!player) return false;
        foreach (var status in effects)
            if (status is Mech or Transformed or 3052 or 3162 or
                1303 or 1320 or 3054 or 3096 or 3143 or 3248 or 3673 or 4096 or 4477) return false;
        return true;
    }
}

internal sealed class PvpWhiteMageCast
{
    internal const int StableMs = 180;
    private const int MaxGap = 120;
    private const float Tolerance = .05f;
    private Vector2 anchor;
    private long since = -1, sampled = -1;
    private uint owner, zone;
    private long lastMove = -1;
    private struct Retry
    {
        internal long At;
        internal uint Sequence;
        internal int Extra;
    }
    private Retry cure, glare;
    private ref Retry Window(uint id) => ref (id == PvpWhiteMagePolicy.Cure ? ref cure : ref glare);
    private uint pending, sequence;
    private long requested, lastCastFrame, expectedEnd;
    internal bool Tracking => pending != 0;
    internal long StillMs => since < 0 ? 0 : sampled - since;
    internal bool Active => owner != 0;

    internal void Reset()
    {
        owner = zone = pending = sequence = 0;
        since = sampled = lastMove = -1;
        cure = glare = default;
    }

    // Sample before the normal rotation poll, even on frames without a combo key.
    internal void Sample(long now, uint actor, uint area, Vector3 position, bool moving)
    {
        var xz = new Vector2(position.X, position.Z);
        if (actor == 0 || area == 0 || !float.IsFinite(xz.LengthSquared()))
        {
            Reset();
            return;
        }
        if (actor != owner || area != zone || now < sampled || now - sampled > MaxGap)
        {
            Reset();
            (owner, zone) = (actor, area);
        }
        sampled = now;
        if (since >= 0 && Vector2.DistanceSquared(xz, anchor) > Tolerance * Tolerance)
        {
            since = -1;
            lastMove = now;
        }
        if (moving)
        {
            lastMove = now;
            since = -1;
        }
        else if (since < 0) (since, anchor) = (now, xz);
    }

    internal bool Ready(uint id, long now, bool stationary, bool enabled, bool instant)
    {
        if (!PvpWhiteMagePolicy.HardCast(id) || instant) return true;
        if (!stationary || !enabled) return stationary;
        if (since < 0 || now < sampled || now - sampled > MaxGap) return false;
        var window = Window(id);
        var extra = now - window.At is >= 0 and < 4000 ? window.Extra : 0;
        return sampled - since >= StableMs + extra;
    }

    internal void Submitted(long now, uint action, uint seq)
    {
        if (!Active || seq == 0 || !PvpWhiteMagePolicy.HardCast(action)) return;
        (pending, sequence, requested, lastCastFrame, expectedEnd) = (action, seq, now, -1, 0);
    }

    // Never infer a cancellation from the reply timeout. Only a numbered cast
    // seen in progress, disappearing well before slidecast with nearby motion,
    // merits a temporary longer stop. The original request stays in the ledger.
    internal uint Observe(long now, uint latest, uint cast, float remaining)
    {
        if (pending == 0) return 0;
        if (latest != sequence || now < requested || now - requested > 2000 || cast != 0 && cast != pending)
        {
            pending = 0;
            return 0;
        }
        if (cast == pending && float.IsFinite(remaining) && remaining > 0)
        {
            lastCastFrame = now;
            expectedEnd = now + (long)(remaining * 1000);
            return 0;
        }
        if (lastCastFrame < 0) return 0;
        var id = pending;
        pending = 0;
        if (now - lastCastFrame > MaxGap || expectedEnd - now < 550 || lastMove < requested ||
            now - lastMove > MaxGap) return 0;
        ref var retry = ref Window(id);
        var extra = now - retry.At is >= 0 and < 4000 ? retry.Extra : 0;
        retry = new Retry { At = now, Sequence = sequence, Extra = Math.Min(420, extra + 180) };
        return id;
    }

    // Only called after the match ledger has matched our own action.
    internal void Resolved(uint id, uint seq)
    {
        if (!PvpWhiteMagePolicy.HardCast(id) || seq == 0) return;
        var current = pending == id && seq == sequence;
        if (current) pending = 0;
        ref var retry = ref Window(id);
        if (current || seq == retry.Sequence) retry = default;
    }
}
