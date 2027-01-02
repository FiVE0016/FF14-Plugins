namespace LocalToolkit;

// Values are relative to this observation. A field timer (3118) is not a
// protection timer (3119), and a forecast must never grant a blocked shot.
internal static class PvpImpactProtection
{
    internal enum Reason { None, Invulnerable, Sage, PainExpires }

    // Only remove a temporary damage bonus. Never assume that Guard,
    // immunity or damage reduction will disappear to make a shot lethal.
    internal static bool DropSpiteBonus(uint id, float seconds, int delayMs) =>
        delayMs > 0 && PvpMitigation.Vulnerability(id) > 1 &&
        (!float.IsFinite(seconds) || seconds * 1000 <= delayMs);

    internal static bool Attack(uint action, uint basic) =>
        action != 0 && (action == basic || PvpExecution.HasDirectHit(action) ||
            PvpGuardImpact.Valuable(action) || PvpOffensePolicy.Reserve(action));

    internal static int Delay(uint action, int measured, int castMs)
    {
        // Duration of Wildfire and time to the first turret pulse are not
        // direct damage times. Do not infer an entire field refresh cycle.
        if (action is 29409 or 29549 or 29412) return 0;
        var projected = PvpOffensePolicy.Delay(action, measured, castMs);
        return action switch
        {
            29415 => Math.Max(PvpFinisherPolicy.ImpactMs, projected),
            41469 => Math.Max(1100, projected),
            _ => Math.Clamp(projected, 0, 4000)
        };
    }

    internal static Reason Current(ReadOnlySpan<uint> target, bool pain)
    {
        if (PvpMitigation.IsInvulnerable(target) || target.Contains(3180u)) return Reason.Invulnerable;
        return target.Contains(3119u) && !pain ? Reason.Sage : Reason.None;
    }

    internal static Reason Forecast(float painSeconds, float shieldSeconds, int impactMs)
    {
        if (impactMs <= 0 || !float.IsFinite(painSeconds) || !float.IsFinite(shieldSeconds) ||
            painSeconds <= 0 || shieldSeconds <= 0) return Reason.None;
        // Ignore ordering noise between two statuses refreshed in the same
        // frame. Only veto an observed gap spanning the predicted impact.
        return painSeconds * 1000 < impactMs && shieldSeconds * 1000 > impactMs &&
            shieldSeconds - painSeconds > .08f ? Reason.PainExpires : Reason.None;
    }

    // Planning estimates from CN replays, not a damage formula. The caller
    // already accounts for victim mitigation, barriers and recent recovery.
    internal static int SpiteLimit(uint zone, uint job, ReadOnlySpan<uint> self)
    {
        var field = zone is 376 or 431 or 554 or 888 or 1273 or 1313;
        var large = field || zone is 729 or 791;
        var ranged = job is 23 or 24 or 25 or 27 or 28 or 31 or 33 or 35 or 38 or 40 or 42;
        var amount = large ? ranged ? 26000 : 18000 : 40000;
        var high = 0;
        if (field)
            foreach (var id in self)
                if (id is >= 2131 and <= 2135) high = Math.Max(high, (int)id - 2130);
        amount = amount * (10 + high) / 10;
        return PvpExecution.ApplyWeakness(amount, self);
    }
}
