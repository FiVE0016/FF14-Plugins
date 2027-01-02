namespace LocalToolkit;

// The first numbered packet is a targeted acknowledgement. Its later
// victim effect has a different global sequence and normally no source seq.
internal sealed class PvpExecutionDefense
{
    internal const uint Spite = 29415, Opener = 29515, Chain = 29516;
    internal const int GuardUntil = 1000, HealUntil = 820;
    internal enum Outcome { Warning, Damage, Execute, Avoided, Other }
    internal readonly record struct Signal(long At, uint Source, uint Action, uint Sequence,
        Outcome Result, long Damage = 0, bool Redirected = false);
    private readonly Signal[] recent = new Signal[12];
    private int head;

    internal static bool Supported(uint id) => id is Spite or Opener or Chain;

    internal static bool ToSelf(uint owner, uint source, uint action, uint primary, uint victim, int count) =>
        Supported(action) && owner is not (0 or 0xE0000000) && source is not (0 or 0xE0000000) &&
        owner != source && count == 1 && victim == owner &&
        (primary == owner || action == Spite && primary is not (0 or 0xE0000000) && primary != source);

    internal static Outcome Decode(uint action, Outcome previous, byte type, byte flags, ushort value)
    {
        if (type == 0 || PvpNinjaExecution.SourceCombo(action, type, flags, value)) return previous;
        if ((flags & 0x80) == 0)
        {
            if (type == 61 && action is Opener or Chain) return Outcome.Execute;
            if (previous != Outcome.Execute && type is 3 or 5 or 6) return Outcome.Damage;
            if (previous is Outcome.Warning or Outcome.Other && type is 1 or 2 or 7) return Outcome.Avoided;
        }
        return previous == Outcome.Warning ? Outcome.Other : previous;
    }

    internal void Reset()
    {
        Array.Clear(recent);
        head = 0;
    }

    // Retain a closed record briefly, so duplicates cannot restart the clock.
    internal bool Observe(Signal signal, out long elapsed)
    {
        elapsed = -1;
        if (!Supported(signal.Action) || signal.Source is 0 or 0xE0000000 ||
            signal.Result == Outcome.Warning && signal.Sequence == 0) return false;
        foreach (ref var old in recent.AsSpan())
        {
            if (old.Source != signal.Source || old.Action != signal.Action ||
                signal.At - old.At is < 0 or > 2500) continue;
            if (signal.Result == Outcome.Warning)
            {
                if (old.Sequence == signal.Sequence) return false;
                continue;
            }
            if (old.Result != Outcome.Warning || signal.Sequence != 0 && old.Sequence != signal.Sequence) continue;
            elapsed = signal.At - old.At;
            old = old with { Result = signal.Result };
            return true;
        }
        if (signal.Result != Outcome.Warning) return false;
        recent[head] = signal;
        head = (head + 1) % recent.Length;
        return true;
    }

    // Leave about 240 ms for Guard status or 420 ms for a heal to
    // propagate before the earliest paired effect seen in CN replays.
    internal Signal Current(long now, bool spite, bool ninja)
    {
        Signal best = default;
        foreach (var s in recent)
        {
            if (s.Source == 0 || s.Result != Outcome.Warning || now < s.At ||
                (s.Action == Spite ? !spite || now - s.At > GuardUntil : !ninja || now - s.At > HealUntil)) continue;
            if (best.Source == 0 || best.Action != Spite && s.Action == Spite ||
                (s.Action == Spite) == (best.Action == Spite) && s.At < best.At) best = s;
        }
        return best;
    }

    internal static bool CanRespond(bool automatic, bool active, bool guard, bool heal,
        bool spite, bool ninja, bool preheal) =>
        automatic && active && (guard && spite || heal && (spite || ninja || preheal));

    internal static bool HealWindow(Signal hit, long now, uint hp, uint max, uint mp) =>
        hit.Source != 0 && hit.Result == Outcome.Warning && now - hit.At is >= 0 and <= HealUntil &&
        hp > 0 && hp < max && mp >= 2000;

    internal static bool Preheal(uint hp, uint max, int shield, long pending, uint mp, bool chain)
    {
        if (hp == 0 || hp >= max || mp < 2000 || shield is < 0 or > 100) return false;
        // A barrier absorbs pending damage, but cannot raise raw HP over 50%.
        var loss = Math.Max(0, Math.Max(0, pending) - max * (long)shield / 100);
        var left = Math.Max(0, (long)hp - loss);
        return left * 100 <= (long)max * (chain ? 70 : 60);
    }

    internal static bool CredibleLock(bool enemy, bool aimed, bool recentLimit, bool chain,
        float edge, ReadOnlySpan<uint> statuses) =>
        enemy && aimed && (!recentLimit || chain) && edge is >= 0 and <= 20 &&
        !PvpGuardPolicy.Guarded(statuses) && !PvpAbilityPolicy.Incapacitated(statuses) &&
        !statuses.Contains(1345u);
}
