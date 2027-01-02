namespace LocalToolkit;

// Automatic full rotation only. Do not reserve charges against a hypothetical
// transformation, or use a different party member's status as our resource.
internal static class PvpJobTiming
{
    internal static bool Shadowbringer(int hp, ReadOnlySpan<uint> self) =>
        self.Contains(3034u) || !self.Contains(3033u) && (hp >= 45 || self.Contains(3039u));

    internal static bool MonkReady(uint id, int hp, ReadOnlySpan<uint> self, float earth) => id switch
    {
        29481 => !self.Contains(3170u),
        29483 => hp <= 65 || earth is > 0 and <= 2,
        _ => true,
    };

    internal static bool SaveDragon(float remaining, float gcd, int hp, bool focused, bool resolved) =>
        resolved && !focused && hp > 60 && float.IsFinite(remaining) && remaining <= 10.1f &&
        float.IsFinite(gcd) && gcd >= 0 && remaining > gcd + .9f;

    internal static bool CanSpread(bool friendly, uint owner, uint source, uint status, float left) =>
        owner is not (0 or 0xE0000000) && owner == source && float.IsFinite(left) && left > 0 &&
        (friendly ? status is 3087 or 3088 : status is 3089 or 3090);

    internal static bool Nightfall(ReadOnlySpan<uint> self, ReadOnlySpan<uint> enemy,
        bool interrupt, bool burst, bool pitchReady) =>
        !enemy.Contains(1347u) && !enemy.Contains(3248u) &&
        (interrupt || burst || !pitchReady || !self.Contains(3137u));

    internal static bool SpendNecrotize(bool ready, bool resolved, bool burst, bool interrupt, bool lethal) =>
        !ready || !resolved || burst || interrupt || lethal;

    internal static bool MarkFirst(uint id, int hp, bool focused, uint enemyHp,
        bool marked, bool executing, bool drinking) => id is 29545 or 29546 &&
        hp > 65 && !focused && enemyHp > 24000 && !marked && !executing && !drinking;
}
