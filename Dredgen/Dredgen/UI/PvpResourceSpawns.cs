using System.Numerics;

namespace LocalToolkit;

// Map hints only. Never publish a spawn as a live site, a target or a mount veto.
internal static class PvpResourceSpawns
{
    // CN l1p3 LVD_gimmick_04: six drone installations AF44BA..BF and the
    // central system B1153F. They are not the nine occupation pads.
    private static readonly Vector2[] Border =
    [
        new(.015f, -19.608f), new(16.861f, -9.751f), new(16.983f, 9.689f),
        new(-.015f, 19.364f), new(-16.861f, 9.720f), new(-16.800f, -9.781f), Vector2.Zero
    ];

    internal static bool Matches(uint zone, uint icon, Vector2 world)
    {
        if (icon is 0 or 60403 or 60422 or 60424 or 60444 or 60909 or 60916 or 60917 ||
            PvpMapDots.IsDot(icon) || !float.IsFinite(world.LengthSquared())) return false;

        // The CN Shatter marker families identify ice locations even beyond
        // actor range. The observed NPC always owns the HP ring once loaded.
        if (zone == 554) return icon is >= 60901 and <= 60904 or 60989 or 60990;
        if (zone == 888)
        {
            foreach (var point in PvpOnsalSites.Anchors)
                if (Vector2.DistanceSquared(point.Position, world) <= 4) return true;
            return false;
        }
        ReadOnlySpan<Vector2> anchors = zone switch
        {
            431 => PvpSealSites.Anchors,
            1313 => PvpWorqorSites.Anchors,
            1273 or 376 => Border,
            _ => []
        };
        foreach (var point in anchors)
            if (Vector2.DistanceSquared(point, world) <= 4) return true;
        return false;
    }
}
