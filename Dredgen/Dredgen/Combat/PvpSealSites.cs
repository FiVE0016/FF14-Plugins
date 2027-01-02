using System.Numerics;
using Site = LocalToolkit.PvpWorqorSites.Site;

namespace LocalToolkit;

// Territory 431. Local log parameters are game sheet IDs, independent of
// language and the player's chat filters. No reliance on a director packet layout.
internal sealed class PvpSealSites
{
    // CN s2p1/level/planmap.lgb, LVD_gimmick_01. Each EObj 2005338..2005352
    // binds to a swic1 shared group. Use the shared group center, also used
    // by the occupation visual. The displayed labels are not in numeric order.
    private static readonly Vector2[] Positions =
    [
        new(18.13f, 267.27f), new(8.12f, 167.44f), new(96.40f, 107.90f), new(200.18f, 67.93f), // A1..A4
        new(157.79f, -49.40f), new(51.30f, -82.94f), new(74.83f, -16.70f), new(-47.15f, -92.48f), // B1,B3,B2,B4
        new(-163.82f, 1.17f), new(-32.93f, 18.82f), new(-62.15f, 48.55f), new(-148.52f, 161.16f), // C2,D2,D3,C4
        new(-167.00f, 70.80f), new(-120.08f, -47.14f), new(15.82f, 101.29f) // C3,C1,D1
    ];

    private readonly Site?[] sites = new Site?[Positions.Length];
    private Site[]? snapshot = [];

    // Read-only world anchors, independent of the lifetime of this duty.
    internal static ReadOnlySpan<Vector2> Anchors => Positions;

    // 4429 starts, 4432 depletes, 4434 neutralizes. Only 4433 supplies
    // GrandCompany first, then EObj and rank. Both rank and company are one-based.
    internal bool Message(uint id, uint p1, uint p2, uint p3)
    {
        var capture = id == 4433;
        if (capture ? p1 is < 1 or > 3 : id is not (4429 or 4432 or 4434) || p3 != 0) return false;
        var key = capture ? p2 : p1;
        var grade = capture ? p3 : p2;
        if (key is < 2005338 or > 2005352 || grade is < 1 or > 3) return false;

        var slot = (int)(key - 2005338);
        var rank = "BAS"[(int)grade - 1];
        Site? next = id == 4432 ? null :
            new Site(slot + 1, Positions[slot], capture ? (int)p1 - 1 : -1, false, rank);
        lock (sites)
        {
            if (next is { } active)
                next = active.Seal(sites[slot], id == 4429, Environment.TickCount64);
            if (sites[slot] == next || id == 4432 && sites[slot]?.Rank != rank) return false;
            sites[slot] = next;
            snapshot = null;
            return true;
        }
    }

    internal Site[] Snapshot()
    {
        lock (sites)
            return snapshot ??= sites.OfType<Site>().ToArray();
    }

    internal void Clear()
    {
        lock (sites)
        {
            Array.Clear(sites);
            snapshot = [];
        }
    }
}
