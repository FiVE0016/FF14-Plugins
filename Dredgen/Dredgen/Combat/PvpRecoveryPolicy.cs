namespace LocalToolkit;

internal enum PvpPressure { Normal, Quiet, Focused }

internal static class PvpRecoveryPolicy
{
    // Never infer safety from a disabled or stale scan. A single burst or
    // several attackers is enough to stop conserving MP.
    internal static PvpPressure Assess(bool enabled, long now, PvpAwareness view, bool burst)
    {
        if (!enabled) return PvpPressure.Normal;
        if (burst) return PvpPressure.Focused;
        if (!view.Active || now - view.SampleTime is < 0 or > 300) return PvpPressure.Normal;
        if (view.Attackers >= 2 || view.Targeting >= 3 || view.Attackers > 0 && view.Targeting >= 2)
            return PvpPressure.Focused;
        if (!view.Danger && view.Targeting <= 1 && float.IsFinite(view.NearestEnemySquared) &&
            view.NearestEnemySquared > 8 * 8)
            return PvpPressure.Quiet;
        return PvpPressure.Normal;
    }

    // Apply only after CanHeal has checked the user's threshold and actual MP.
    // CN Recuperate restores 16,000. Reevaluate each pass instead of using a timer.
    internal static bool SaveMp(PvpPressure pressure, uint hp, uint max, uint mp) =>
        pressure == PvpPressure.Quiet && hp < max && hp * 100UL > max * 80UL &&
        max - hp < 9600 && mp < 8000;

    internal static bool HealDueSoon(float remaining) => remaining is > 0 and <= .25f;

    // Only regular GCDs which can heal the caster. Check the actual replacement
    // before use; never force a stance, spend a finisher or assume HP was gained.
    internal static uint RecoveryButton(uint job, int hp, ReadOnlySpan<uint> self) =>
        hp is <= 0 or > 40 ? 0u : job switch
        {
            19 => 29062,  // 圣灵
            22 => 29490,  // 樱花缭乱
            32 when !self.Contains(3039u) => 41438, // 刺穿
            39 when !self.Contains(2863u) => 29545, // 收获月
            41 when !self.Contains(4094u) => 39166, // 血宴灵蛇 / 血宴盘蛇
            42 => 39198,  // 神圣之白
            _ => 0u,
        };

    internal static bool RecoveryAction(uint button, uint adjusted) =>
        button != 0 && (button == adjusted || button == 39166 && adjusted == 39167);
}
