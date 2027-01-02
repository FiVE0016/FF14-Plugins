namespace LocalToolkit;

// A targeted action with no effects yet is evidence of intent, never damage.
// Separate from the HP history and the original confirmed-pressure counter.
internal sealed class PvpArrivalPolicy
{
    internal readonly record struct Signal(long At, uint Source, uint Target, uint Action, uint Sequence, bool Settled,
        bool SourceComboOnly = false);
    private readonly Signal[] pending = new Signal[8];
    private readonly Signal[] closed = new Signal[8];
    private int nextClosed;
    internal PvpNinjaExecution? Ninja { get; set; }

    internal bool HasPending(long now)
    {
        foreach (var hit in pending)
            if (hit.Source != 0 && now >= hit.At && now - hit.At <= Window(hit.Action) + 160) return true;
        return false;
    }

    // Only a numbered confirmation with a single, explicit primary target
    // may start a forecast. An empty splash list or a cast start cannot.
    internal static bool Primary(uint source, uint self, uint target, uint primary, int count, uint sequence) =>
        sequence != 0 && count == 1 && target == primary && target is not (0 or 0xE0000000) &&
        source is not (0 or 0xE0000000) && source != self && source != target && target != self;

    internal static bool Settles(bool primary, uint action, byte type, byte flags, ushort value) =>
        type != 0 && !(primary && PvpNinjaExecution.SourceCombo(action, type, flags, value));

    internal static bool Tracks(uint action) =>
        action is 29415 or 29515 or 29516 or 29230 or 29404 || PvpExecution.HasDirectHit(action);

    // Approximate time from game acknowledgement to the primary effect, not
    // request-to-effect. Never add a second cast time to an acknowledged action.
    private static int Window(uint id) => id switch
    {
        29415 or 41495 or 29515 or 29516 => 1400,
        41429 or 41431 or 29393 or 29405 or 29407 => 1100,
        29495 or 29404 or 29230 or 41469 => 1000,
        41483 => 550,
        29421 => 800,
        _ => 750
    };

    internal void Observe(Signal hit)
    {
        if (hit.Source is 0 or 0xE0000000 || hit.Source == hit.Target || hit.Target is 0 or 0xE0000000 ||
            !Tracks(hit.Action) || !hit.Settled && hit.Sequence == 0) return;
        if (hit.Settled)
        {
            // Keep a tombstone for duplicate numbered confirmations. Damage,
            // zero, miss, resist and immunity all close the same pending shot.
            foreach (var old in pending)
                if (old.Source == hit.Source && old.Target == hit.Target && old.Action == hit.Action &&
                    hit.At >= old.At && (hit.Sequence == 0 || old.Sequence == hit.Sequence))
                {
                    closed[nextClosed] = old with { At = hit.At };
                    nextClosed = (nextClosed + 1) % closed.Length;
                    break;
                }
        }
        else
            foreach (var old in closed)
                if (old.Source == hit.Source && old.Target == hit.Target && old.Action == hit.Action &&
                    old.Sequence == hit.Sequence && hit.At - old.At <= 1800) return;
        Remember(pending, hit);
    }

    internal static void Remember(Span<Signal> pending, Signal hit)
    {
        var replace = 0;
        for (var i = 0; i < pending.Length; ++i)
        {
            var old = pending[i];
            if (old.Source == hit.Source && old.Target == hit.Target && old.Action == hit.Action)
            {
                if (hit.At < old.At) return;
                if (hit.Settled)
                {
                    if (hit.Sequence == 0 || old.Sequence == hit.Sequence) pending[i] = default;
                    return;
                }
                if (old.Sequence != hit.Sequence) pending[i] = hit;
                return;
            }
            if (old.At < pending[replace].At) replace = i;
        }
        if (!hit.Settled) pending[replace] = hit;
    }

    internal static int Delay(uint id, int measured, int cast) =>
        id == 41429 && measured <= 0 ? 1200 : PvpOffensePolicy.Delay(id, measured, cast);

    internal readonly record struct Forecast(int Sources, int Estimated, int LastMs, bool Focus, bool Strong);

    // Each allied player contributes at most the largest conservative primary
    // hit that should land before ours. No conjectured follow-ups or DoT ticks.
    internal Forecast Assess(long now, uint target, uint hp, uint max, int shield, int delay,
        ReadOnlySpan<uint> effects, uint zone, long recentLoss)
    {
        if (delay < 950 || hp == 0 || hp > max || shield is < 0 or > 100 ||
            PvpMitigation.IsInvulnerable(effects) || effects.Contains(3119u) || effects.Contains(3180u) ||
            effects.Contains(1420u) || PvpGuardPolicy.Guarded(effects)) return default;
        Span<(uint Source, int Amount, int Remaining)> unique = stackalloc (uint, int, int)[8];
        var count = 0;
        foreach (var hit in pending)
        {
            if (hit.Source == 0 || hit.Target != target || now < hit.At) continue;
            var remaining = Window(hit.Action) - (now - hit.At);
            if (remaining < -80 || remaining + 80 >= delay) continue;
            var scale = Math.Min(1, PvpMitigation.DamageTaken(hit.Action, effects, []));
            var estimate = (int)(PvpExecution.GuardEstimate(hit.Action, hp, max, [], zone) * scale);
            if (estimate <= 0) continue;
            var i = 0;
            while (i < count && unique[i].Source != hit.Source) ++i;
            if (i == count) ++count;
            else if (unique[i].Amount >= estimate) continue;
            unique[i] = (hit.Source, estimate, (int)remaining);
        }
        if (count == 0) return default;
        var amount = 0;
        var lastMs = 0;
        foreach (var item in unique[..count])
        {
            amount += item.Amount;
            lastMs = Math.Max(lastMs, item.Remaining);
        }
        var raw = hp + (max * (long)shield + 99) / 100;
        // #4129: three confirmed allied attacks while HP fell by 24,255 in
        // 800 ms. The earlier damage establishes a burst, never subtract it
        // from current HP again. No delay if the pressure or evidence abates.
        var focus = count >= 2 && raw * 100 <= max * 65L &&
            recentLoss >= max * (count >= 3 ? .20 : .30) &&
            amount * 100L >= raw * (count >= 3 ? 45 : 35);
        var lethal = amount * 100L >= raw * (count >= 2 ? 110 : 125);
        return new(count, amount, lastMs, focus, focus || lethal);
    }

    internal static bool PreferHoly(float remaining, int slow, int fast) =>
        float.IsFinite(remaining) && remaining >= 3.5f && slow >= 950 &&
        fast is > 0 and <= 900 && slow - fast >= 250;

    // Prefer a different eligible victim for a slow single-target attack.
    // Neither an execute nor a damage amount is inferred from these signals.
    internal bool AtRisk(long now, uint victim, uint hp, uint max, int shield, int delay,
        out int sources, out bool execution)
    {
        sources = 0;
        execution = false;
        if (delay < 950 || hp == 0 || hp > max || max == 0 || shield is < 0 or > 100 ||
            hp * 2UL >= max) return false;
        Span<uint> seen = stackalloc uint[8];
        foreach (var hit in pending)
        {
            if (hit.Source == 0 || hit.Target != victim) continue;
            var remaining = Window(hit.Action) - (now - hit.At);
            if (now < hit.At || remaining < -160 || remaining > Math.Min(delay, 1800) + 120) continue;
            if (hit.Action is 29515 or 29516) execution = true;
            if (!seen[..sources].Contains(hit.Source)) seen[sources++] = hit.Source;
        }
        // Ninja checks raw HP strictly below 50%. Ordinary hits must still
        // contend with the observed shield. No extra weight for the same actor.
        return execution || sources >= 2 && hp * 100UL + (ulong)shield * max <= max * 40UL;
    }
}
