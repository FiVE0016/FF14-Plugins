namespace LocalToolkit;

internal static class PvpDancerPolicy
{
    internal const uint Job = 38, Charm = 3024, Limit = 29432, Blade = 29422,
        Fan = 29428, Star = 29421, Saber = 29420, Dawn = 41472;

    // Count actual contacts around the caster. One distant runner and a
    // second player behind a wall are not a group two seconds from now.
    internal static bool LimitReady(int hp, int contacts, float closest) =>
        hp is > 0 and <= 100 && contacts > 0 && float.IsFinite(closest) && closest is >= 0 and <= 15 &&
        (hp <= 50 || closest <= 5 || contacts >= 2 && closest <= 12);

    internal static bool Window(long confirmed, long now) => confirmed > 0 && now - confirmed is >= 1500 and < 4100;

    // Observed CN confirmation -> Seduced ~2130ms. The status, its *source*
    // and the remaining first application all have to agree. The clock can
    // narrow a live window but can never open one on its own.
    internal static int Budget(long confirmed, long now, uint owner, uint source, float seconds)
    {
        if (!Window(confirmed, now) || owner is 0 or 0xE0000000 || owner != source ||
            !float.IsFinite(seconds) || seconds is <= 0 or > 2.1f) return 0;
        return Math.Min((int)(seconds * 1000), (int)(4100 - (now - confirmed)));
    }

    // Time to first damage, not time to the numbered acceptance packet.
    // For Blade the first 29558 followed the 29422 confirmation by 34–45ms.
    internal static bool CanLand(uint id, int budget, int measured)
    {
        var delay = id switch
        {
            Blade => 260, Saber => 450, Fan => 650, Star => 930, Dawn => 1120,
            29416 => 890, 29417 => 1130, 29418 => 770, 29419 => 990, _ => 0
        };
        return delay != 0 && budget > Math.Max(delay, measured) + 40L;
    }

    internal static bool CanFollow(int hp, int escapeHp, bool urgent, bool retreat) =>
        hp > Math.Max(65, escapeHp) && !urgent && !retreat;

    internal static bool PartnerNeedsWaltz(uint owner, uint source, int hp) =>
        owner is not (0 or 0xE0000000) && owner == source && hp is > 0 and <= 50;
}
