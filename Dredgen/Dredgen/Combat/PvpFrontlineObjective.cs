using System.Numerics;
using Site = LocalToolkit.PvpWorqorSites.Site;

namespace LocalToolkit;

internal static class PvpFrontlineObjective
{
    // CN planmap.lgb. Height is indexed in the same order as each director.
    // e3p1 LVD_gimmick_02 has thirteen cylinders, scale (7.5, 2, 7.5).
    private static ReadOnlySpan<float> OnsalY => [1.4f, -11.8f, 12.099f, 9.25f, 3.648f, -7.899f,
        -3.273f, 2.684f, -6.989f, .257f, -11.909f, -6.884f, -6.839f];
    // y6p1 LVD_gimmick_A1..C3, heights of the actual pad objects (2007457).
    private static ReadOnlySpan<float> WorqorY => [-16.9f, -16.9f, -16.9f, 2.842f, 4.148f,
        .619f, 5.97f, 7.66f, 1.123f, 15.1f, 4.267f, 25.1f];
    // s2p1 LVD_gimmick_01, shared switch group centers, in EObj 2005338..52 order.
    private static ReadOnlySpan<float> SealY => [15, 17.471f, 30.246f, 28, .127f, 30.849f,
        9.732f, 27.364f, 43.376f, 14.932f, 36.971f, 39.353f, 23.039f, 24.818f, 16.166f];

    // CN Frontline03.OvooData lists the icon groups in B/A/S order, each
    // neutral, Maelstrom, Adder, Flames. The same families are published at
    // active tomeliths in 431. A marker alone must never create a new location.
    internal static bool TryPublished(uint zone, uint icon, Vector2 world, out Site site)
    {
        site = default;
        if (icon is < 60585 or > 60596 || !float.IsFinite(world.LengthSquared())) return false;
        var group = (int)(icon - 60585);
        var team = group % 4 - 1;
        var rank = "BAS"[group / 4];
        switch (zone)
        {
            case 431:
                var seal = PvpSealSites.Anchors;
                for (var i = 0; i < seal.Length; ++i)
                {
                    if (Vector2.DistanceSquared(world, seal[i]) > 4) continue;
                    site = new(i + 1, seal[i], team, false, rank);
                    return true;
                }
                break;
            case 888:
                var onsal = PvpOnsalSites.Anchors;
                for (var i = 0; i < onsal.Length; ++i)
                {
                    var at = onsal[i].Position;
                    if (Vector2.DistanceSquared(world, at) > 4) continue;
                    site = new(i + 1, at, team, false, rank);
                    return true;
                }
                break;
            case 1313:
                var index = PvpWorqorSites.IndexAt(world);
                if (index == 0) return false;
                site = new(index, PvpWorqorSites.Anchors[index - 1], team, false, rank);
                return true;
        }
        return false;
    }

    internal static uint NearSeal(Vector3 player)
    {
        if (!float.IsFinite(player.LengthSquared())) return 0;
        var at = new Vector2(player.X, player.Z);
        var anchors = PvpSealSites.Anchors;
        for (var i = 0; i < anchors.Length; ++i)
            if (MathF.Abs(player.Y - SealY[i]) <= 3 && Vector2.DistanceSquared(at, anchors[i]) <= 4.3f * 4.3f)
                return 2005338u + (uint)i;
        return 0;
    }

    internal static bool Contains(uint zone, Vector3 player, Site[] sites)
    {
        if (!float.IsFinite(player.LengthSquared())) return false;
        var at = new Vector2(player.X, player.Z);
        foreach (var site in sites)
        {
            if (site.Pending || site.Index < 1) continue;
            var i = site.Index - 1;
            if (zone == 1273)
            {
                // Captured and neutral rings remain contestable. Exclude drones.
                var pad = PvpCapturePads.For(zone, site);
                if (pad.Length == 1 && MathF.Abs(player.Y - (i < 3 ? -18 : -3)) <= 5 &&
                    Vector2.DistanceSquared(at, pad[0]) <= 8 * 8) return true;
                continue;
            }
            if (site.Rank is not ('A' or 'B' or 'S')) continue;
            if (zone == 888 && site.Team == -1 && i < OnsalY.Length &&
                MathF.Abs(player.Y - OnsalY[i]) <= 2 &&
                Vector2.DistanceSquared(at, site.Position) <= 7.5f * 7.5f) return true;
            // Seal Rock tomeliths can change hands. The scene supplies no
            // occupation cylinder. In the 23:57 replay, 38 observed Action 58
            // interactions lasting 1..5.2 s ended within 4.284 m of a switch.
            // The rounded protection margin is not a server interaction radius.
            if (zone == 431 && i < SealY.Length && MathF.Abs(player.Y - SealY[i]) <= 3 &&
                Vector2.DistanceSquared(at, site.Position) <= 4.3f * 4.3f) return true;
            if (zone == 1313 && site.Team == -1 && i < WorqorY.Length &&
                MathF.Abs(player.Y - WorqorY[i]) <= 3 &&
                Vector2.DistanceSquared(at, site.Position) <= 14 * 14 &&
                InsidePolygon(at, PvpCapturePads.For(zone, site))) return true;
        }
        return false;
    }

    // Convex pad layout in native vertex order. Include edges and pad centers.
    private static bool InsidePolygon(Vector2 at, ReadOnlySpan<Vector2> vertices)
    {
        if (vertices.Length < 3) return false;
        var previous = vertices[^1];
        var sign = 0;
        foreach (var vertex in vertices)
        {
            var side = vertex - previous;
            var delta = at - previous;
            var cross = side.X * delta.Y - side.Y * delta.X;
            if (MathF.Abs(cross) > .001f)
            {
                if (sign != 0 && sign != MathF.Sign(cross)) return false;
                sign = MathF.Sign(cross);
            }
            previous = vertex;
        }
        return sign != 0;
    }
}
