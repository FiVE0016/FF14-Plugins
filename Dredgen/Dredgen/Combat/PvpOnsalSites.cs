using System.Numerics;
using Site = LocalToolkit.PvpWorqorSites.Site;

namespace LocalToolkit;

// CN 888, Onsal Hakair. The 13 Ovoos are independent of Worqor's packed
// objective records. The map and HUD share only the final display model.
internal sealed class PvpOnsalSites
{
    internal const uint DirectorId = 0x8003A02E;
    internal const uint SiteUpdate = 0x1A;

    // Index 1..13 in PlaceName 3412..3424 order. Param2 is the layout ID of
    // sgvf_e3p1_b1725.sgb in e3p1/level/bg.lgb, layer e3p1_gmc_pos.
    private static readonly (uint Layout, Vector2 Position)[] Locations =
    [
        (0x7BB45D, new(0, 0)),
        (0x7BB515, new(8.2641f, -72.2917f)),
        (0x7BB472, new(101.7000f, -34.4000f)),
        (0x7BB45F, new(63.5607f, 67.8941f)),
        (0x7BB475, new(-29.3393f, 60.7941f)),
        (0x7BB47E, new(-65.5392f, 7.0941f)),
        (0x7BB478, new(-61.4652f, -92.9217f)),
        (0x7BB471, new(75.3862f, -108.4639f)),
        (0x7BB45C, new(35.3209f, 116.6103f)),
        (0x7BB476, new(-126.4833f, -35.7059f)),
        (0x7BB479, new(-27.9393f, -158.1058f)),
        (0x7BB47D, new(142.4107f, 38.1941f)),
        (0x7BB473, new(-94.0000f, 88.0000f))
    ];

    internal static ReadOnlySpan<(uint Layout, Vector2 Position)> Anchors => Locations;
    private readonly Site?[] sites = new Site?[Locations.Length];
    private Site[]? snapshot = [];

    internal bool Apply(uint director, uint update, uint p1, uint p2, uint p3, uint p4)
    {
        if (director != DirectorId) return false;
        if (update is 0x40000001 or 0x40000002) return Reset();
        if (update != SiteUpdate || (p1 & 0xFF) != 0) return false;

        var index = (int)(p1 >> 24);
        var grade = (int)((p1 >> 16) & 0xFF);
        var phase = (p1 >> 8) & 0xFF;
        if (index < 1 || index > Locations.Length || grade > 2 ||
            p2 != Locations[index - 1].Layout || p4 != ((3411u + (uint)index) << 16))
            return false;

        // LOG 7591..7594: preview (remaining ms), open, contracted, expired.
        // A join in progress can start in any state, including partial previews.
        if (!(phase switch
        {
            2 => p3 <= 30000,
            3 => p3 == 3,
            4 => p3 <= 2,
            5 => p3 == 0,
            _ => false
        })) return false;

        return Store(index, grade, phase, phase == 4 ? (int)p3 : -1);
    }

    // The CN log supplies one-based ranks and companies. It has no initial
    // snapshot on reconnect, so accept each transition without a predecessor.
    internal bool Message(uint id, uint p1, uint p2, uint p3) => id switch
    {
        7591 when p1 is >= 1 and <= 3 && p2 <= 30 && ValidPlace(p3) =>
            Store((int)p3 - 3411, (int)p1 - 1, 2),
        7592 when p1 is >= 1 and <= 3 && ValidPlace(p2) && p3 == 0 =>
            Store((int)p2 - 3411, (int)p1 - 1, 3),
        7593 when p1 is >= 1 and <= 3 && p2 is >= 1 and <= 3 && ValidPlace(p3) =>
            Store((int)p3 - 3411, (int)p2 - 1, 4, (int)p1 - 1),
        7594 when ValidPlace(p1) && p2 == 0 && p3 == 0 => Store((int)p1 - 3411, 0, 5),
        _ => false
    };

    private static bool ValidPlace(uint place) => place is >= 3412 and <= 3424;

    private bool Store(int index, int grade, uint phase, int team = -1)
    {
        Site? next = phase == 5 ? null : new Site(index, Locations[index - 1].Position,
            team, phase == 2, "BAS"[grade]);
        lock (sites)
        {
            if (next is { Owned: true } owned)
                next = owned.Contract(sites[index - 1], Environment.TickCount64);
            if (sites[index - 1] == next) return false;
            sites[index - 1] = next;
            snapshot = null;
            return true;
        }
    }

    internal Site[] Snapshot()
    {
        lock (sites)
            return snapshot ??= sites.OfType<Site>().ToArray();
    }

    internal void Clear() => Reset();

    private bool Reset()
    {
        lock (sites)
        {
            if (!sites.Any(site => site.HasValue)) return false;
            Array.Clear(sites);
            snapshot = [];
            return true;
        }
    }
}
