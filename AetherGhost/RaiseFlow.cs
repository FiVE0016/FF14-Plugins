namespace LocalToolkit;

internal enum RaiseSource { Manual, Macro, Wrath, Alliance, External, Party }
internal enum RaiseStep { Idle, Ready, SwiftSent, Prepared, RaiseSent }

// One fixed recipient per operation. A successful local call is not a server acknowledgement.
internal sealed class RaiseFlow
{
    internal const uint Swift = 7561;
    internal RaiseStep Step { get; private set; }
    internal RaiseSource Source { get; private set; }
    internal uint Spell { get; private set; }
    internal ulong Target { get; private set; }
    internal uint Sequence { get; private set; }
    internal long Until { get; private set; }
    internal long SentAt { get; private set; }
    internal bool Manual => Source is RaiseSource.Manual or RaiseSource.Macro;
    internal bool Active => Step != RaiseStep.Idle;
    internal uint Expected => Step switch { RaiseStep.SwiftSent => Swift, RaiseStep.RaiseSent => Spell, _ => 0 };
    private readonly Dictionary<ulong, long> retry = [];
    private long nextAuto, nextWrathProbe, instantWaitUntil;
    internal uint WaitingSpell { get; private set; }

    internal bool ManualPending(long now) => Active && Manual && now < Until;
    internal bool ReservingInstant(long now) =>
        Source is RaiseSource.Wrath or RaiseSource.Alliance or RaiseSource.Party &&
        Step is RaiseStep.SwiftSent or RaiseStep.Prepared && now < Until;

    // Missing Dualcast/Swiftcast is a temporary readiness condition, not a
    // failed action. Suspend only Wrath's raise stage, never damage or manual
    // inputs. Periodically re-enter the original selector even if the spell
    // source changed (e.g. a different duty action was equipped).
    internal bool WaitForWrathInstant(long now)
    {
        if (Source != RaiseSource.Wrath || Step != RaiseStep.Ready) return false;
        Step = RaiseStep.Idle;
        WaitingSpell = Spell;
        instantWaitUntil = now + 2500;
        nextWrathProbe = now + 125;
        return true;
    }

    internal bool MayScanWrath(long now)
    {
        if (Active) return Source == RaiseSource.Wrath && Step == RaiseStep.Prepared && now < Until;
        if (now < nextAuto || now < nextWrathProbe) return false;
        if (now >= instantWaitUntil) WaitingSpell = 0;
        return true;
    }

    internal bool CheckWrathInstant(long now, bool available)
    {
        if (available)
        {
            WaitingSpell = 0;
            nextWrathProbe = 0;
        }
        else nextWrathProbe = now + 125;
        return available;
    }

    internal bool Eligible(long now, ulong target) =>
        (Step == RaiseStep.Prepared && Target == target && Source == RaiseSource.Wrath) ||
        !Active && now >= nextAuto && (!retry.TryGetValue(target, out var until) || now >= until);

    internal bool Begin(long now, RaiseSource source, uint spell, ulong target)
    {
        if (Active || target is 0 or 0xE0000000 or ulong.MaxValue ||
            source is not (RaiseSource.Manual or RaiseSource.Macro) && now < nextAuto ||
            retry.TryGetValue(target, out var time) && now < time) return false;
        WaitingSpell = 0;
        nextWrathProbe = 0;
        Source = source;
        Spell = spell;
        Target = target;
        Sequence = 0;
        Step = RaiseStep.Ready;
        Until = now + 900;
        return true;
    }

    // A player can take over a Swiftcast which is already on its way.
    // Never restart the timer, submit a second Swiftcast, change a manual
    // input, or transfer a raise which was already sent to the game.
    internal bool TakePreparation(long now, RaiseSource source, uint spell, ulong target)
    {
        if (source is not (RaiseSource.Manual or RaiseSource.Macro) ||
            Source is not (RaiseSource.Wrath or RaiseSource.Party or RaiseSource.Alliance) ||
            Step is not (RaiseStep.SwiftSent or RaiseStep.Prepared) || now >= Until ||
            spell != Spell || target is 0 or 0xE0000000 or ulong.MaxValue ||
            retry.TryGetValue(target, out var held) && now < held) return false;
        Source = source;
        Target = target;
        return true;
    }

    internal bool Continue(RaiseSource source, uint spell, ulong target) =>
        Step == RaiseStep.Prepared && Source == source && Spell == spell && Target == target;

    internal bool Commit(long now, uint action, uint sequence, bool instant)
    {
        if (Step is not (RaiseStep.Ready or RaiseStep.Prepared) ||
            action != Spell && (Step != RaiseStep.Ready || action != Swift) || now >= Until) return false;
        SentAt = now;
        Sequence = sequence;
        Step = action == Swift ? RaiseStep.SwiftSent : RaiseStep.RaiseSent;
        Until = now + (action == Swift || instant ? 2300 : 12500);
        return true;
    }

    internal bool Matches(uint action, uint sequence, long at) =>
        action != 0 && action == Expected && at >= SentAt && at <= Until &&
        (Sequence == 0 || sequence == Sequence);

    internal bool Prepare(long now)
    {
        if (Step != RaiseStep.SwiftSent || now >= Until) return false;
        Step = RaiseStep.Prepared;
        Until = now + 3000;
        return true;
    }

    internal void Finish(long now, bool confirmed)
    {
        if (!Active) return;
        Hold(now, Target, Manual, confirmed);
        Step = RaiseStep.Idle;
        Sequence = 0;
    }

    internal void Hold(long now, ulong target, bool manual, bool confirmed = false)
    {
        if (!manual || !confirmed) nextAuto = Math.Max(nextAuto, now + (confirmed ? 700 : 1500));
        if (retry.Count > 32)
            foreach (var id in retry.Where(x => now >= x.Value).Select(x => x.Key).ToArray()) retry.Remove(id);
        var until = now + (confirmed ? 4000 : manual ? 1100 : 2500);
        if (target != 0 && (!retry.TryGetValue(target, out var old) || old < until)) retry[target] = until;
    }

    internal void ResetPending()
    {
        if (Step == RaiseStep.Ready) Step = RaiseStep.Idle;
    }

    internal void Reset()
    {
        Step = RaiseStep.Idle;
        Sequence = 0;
        nextAuto = nextWrathProbe = instantWaitUntil = 0;
        WaitingSpell = 0;
        retry.Clear();
    }

    internal static string Reason(uint code) => code switch
    {
        562 => "看不到目标", 563 => "无法指定目标", 565 => "目标在范围之外",
        566 => "目标在射程之外", 568 => "魔力不足", 573 => "该技能还没有学会",
        574 => "在当前职业下无法使用", 576 => "移动中无法咏唱",
        579 => "当前状态无法使用", 580 => "正在咏唱", 582 => "暂时无法发动",
        _ => "技能未获受理",
    };
}
