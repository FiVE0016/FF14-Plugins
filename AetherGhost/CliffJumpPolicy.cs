using System.Numerics;

namespace LocalToolkit;

// The runway is a band of feasible landing positions, not an assertion of one
// exact jump length. It must be supported on both sides for its entire length.
internal readonly record struct CliffJumpRoute(Vector2 Start, Vector2 Heading, float Y, int Tile)
{
    internal Vector2 At(float distance) => Start + distance * Heading;
    internal bool Grid => Tile >= 0;
}

internal static class CliffJumpPolicy
{
    internal const float Near = 2.1f, Far = 6.75f, Width = .38f;
    private const int Center = 4;

    private static int Tile(Vector2 p)
    {
        var a = Vector2.Abs(p);
        if (!(a.X < 30 && a.Y < 30) || a.X == 10 || a.Y == 10) return -1;
        return (p.X < -10 ? 0 : p.X > 10 ? 2 : 1) + (p.Y < -10 ? 0 : p.Y > 10 ? 6 : 3);
    }

    // Only centre <-> diagonally adjacent surviving tile. An exact diagonal
    // only touches two broken tiles at one point, so segment intersection alone
    // cannot detect it. Never open a corridor across an entire missing tile.
    internal static bool Corner(CliffArena arena, Vector2 start, Vector2 unit, out int tile)
    {
        tile = -1;
        if (arena.BrokenTiles == 0 || arena.Size != 30 || arena.SizeZ != 30 || arena.Circle) return false;
        start -= new Vector2(arena.X, arena.Z);
        var from = Tile(start);
        if (from is not (0 or 2 or 4 or 6 or 8) || (arena.BrokenTiles & (1 << from)) != 0) return false;
        var to = Tile(start + unit * Near);
        if (to is not (0 or 2 or 4 or 6 or 8) || (from == Center) == (to == Center) ||
            (arena.BrokenTiles & (1 << to)) != 0) return false;
        int corner = from == Center ? to : from;
        int xNeighbor = corner % 3 + 3, zNeighbor = corner / 3 * 3 + 1;
        if ((arena.BrokenTiles & ((1 << xNeighbor) | (1 << zNeighbor))) == 0) return false;
        var cornerPoint = new Vector2(corner % 3 == 0 ? -10 : 10, corner < 3 ? -10 : 10);
        var delta = Vector2.Abs(start - cornerPoint);
        if (Math.Min(delta.X, delta.Y) > .7f || Math.Max(delta.X, delta.Y) > 1.4f) return false;
        tile = to;
        return true;
    }

    internal static bool Create(CliffArena arena, bool grid, int seen, Vector3 origin, Vector2 step,
        bool detectedDrop, Func<Vector3, GroundSample>? sample, out CliffJumpRoute route)
    {
        route = default;
        if (sample == null || arena.IsOzma || !float.IsFinite(origin.Y) ||
            !(step.LengthSquared() is >= .81f and <= 2.1f)) return false;
        var start = new Vector2(origin.X, origin.Z);
        if (!float.IsFinite(start.LengthSquared())) return false;
        var unit = Vector2.Normalize(step);
        var tile = -1;
        if (grid)
        {
            if (seen != 9 || !ShinryuFloor.IsLower(origin.Y) || !Corner(arena, start, unit, out tile)) return false;
        }
        else if (!detectedDrop || arena.BrokenTiles != 0 || !Inside(arena, start, 0)) return false;
        if (sample(origin) != GroundSample.Underfoot) return false;
        // On unlabelled geometry an ordinary wall, height difference or failed
        // probe is not a gap. Demand a real short discontinuity, not a seam.
        if (!grid)
        {
            var misses = 0;
            for (var i = 1; i <= 8; ++i)
            {
                var at = start + unit * (i * .24f);
                var g = sample(new(at.X, origin.Y, at.Y));
                if (g is GroundSample.Unknown or GroundSample.Surface) return false;
                if (g == GroundSample.Empty) ++misses;
                else if (misses > 0) break;
            }
            if (misses < 2) return false;
        }
        var candidate = new CliffJumpRoute(start, unit, origin.Y, tile);
        if (!Supported(arena, candidate, sample)) return false;
        route = candidate;
        return true;
    }

    private static bool Inside(CliffArena arena, Vector2 at, float margin)
    {
        if (arena.Size == 0) return true; // probe-only arena, positive floor checks still mandatory
        var d = Vector2.Abs(at - new Vector2(arena.X, arena.Z));
        return arena.Circle ? d.Length() < arena.Size - margin :
            d.X < arena.Size - margin && d.Y < arena.SizeZ - margin;
    }

    internal static bool Supported(CliffArena arena, CliffJumpRoute route, Func<Vector3, GroundSample> sample)
    {
        if (route.Grid && (arena.BrokenTiles & (1 << route.Tile)) != 0) return false;
        var side = new Vector2(-route.Heading.Y, route.Heading.X) * Width;
        for (var i = 0; i <= 14; i++)
        {
            var at = route.At(Near + (Far - Near) * i / 14f);
            for (var j = -1; j <= 1; ++j)
            {
                var test = at + side * j;
                if (!Inside(arena, test, .15f) ||
                    route.Grid && Tile(test - new Vector2(arena.X, arena.Z)) != route.Tile ||
                    sample(new(test.X, route.Y, test.Y)) != GroundSample.Underfoot) return false;
            }
        }
        return true;
    }

    // Never generate movement. Permit existing input to carry the player over
    // the gap only while it still leads into the confirmed landing band.
    internal static bool InCorridor(CliffJumpRoute route, Vector2 at, Vector2 step)
    {
        if (!(step.LengthSquared() is >= .64f and <= 2.1f)) return false;
        var offset = at - route.Start;
        var progress = Vector2.Dot(offset, route.Heading);
        if (!(progress is >= -.1f and < Far)) return false;
        var side = new Vector2(-route.Heading.Y, route.Heading.X);
        var cross = Vector2.Dot(offset, side);
        if (!(MathF.Abs(cross) <= Width)) return false;
        var unit = Vector2.Normalize(step);
        if (Vector2.Dot(unit, route.Heading) < .965f) return false;
        return MathF.Abs(cross + Vector2.Dot(unit, side) * Math.Max(Near - progress, .45f)) <= Width;
    }

    // Constrain existing forward movement while above a confirmed gap.
    internal static bool Correct(CliffJumpRoute route, Vector2 at, Vector2 step, out Vector2 corrected)
    {
        corrected = default;
        var length = step.Length();
        if (!(length is >= .8f and <= 1.45f) || Vector2.Dot(step, route.Heading) < length * .55f) return false;
        var candidate = route.Heading * length;
        if (!InCorridor(route, at, candidate)) return false;
        corrected = candidate;
        return true;
    }
}
