using System.Numerics;

namespace Sparrow;

internal sealed partial class AtlasMesh
{
    // A handoff between walking and flying, never a replacement destination.
    internal readonly record struct Landing(Vector3 Point, float GroundCost, float Score);

    private int LandingCell(Vector3 goal, float tolerance)
    {
        int x = (int)MathF.Round(goal.X / size), z = (int)MathF.Round(goal.Z / size);
        int anchor = Find(x, z, goal.Y, Math.Min(tolerance, .7f));
        return anchor >= 0 && links[anchor] != 0 ? anchor : -1;
    }

    internal bool HasLandingCell(Vector3 goal) => LandingCell(goal, .7f) >= 0;

    // A single nearest cell may be outside a wall. Offer a small shortlist
    // on the requested floor for the live, bidirectional approach check.
    internal IEnumerable<Vector3> WalkInCells(Vector3 goal)
    {
        int x = (int)MathF.Round(goal.X / size), z = (int)MathF.Round(goal.Z / size);
        int span = (int)MathF.Ceiling(2.75f / size);
        List<Vector3> candidates = [];
        for (int i = x - span; i <= x + span; ++i)
        for (int j = z - span; j <= z + span; ++j)
        {
            int cell = Find(i, j, goal.Y, .7f);
            if (cell >= 0 && links[cell] != 0 && Vector3.DistanceSquared(goal, At(cell)) <= 2.75f * 2.75f)
                candidates.Add(At(cell));
        }
        return candidates.OrderBy(p => Vector3.DistanceSquared(p, goal)).Take(3);
    }

    // Reverse search from the requested floor, not from the nearest visible
    // rooftop. For takeoff, goal is the ground origin and from the far end.
    // The atlas contains walkable spans only. Live collision still has to
    // confirm the vertical corridor, including non-walkable eaves.
    internal Landing[] LandingOptions(Vector3 from, Vector3 goal, float tolerance, bool groundGoal,
        CancellationToken cancel = default, Vector3? walkInTarget = null)
    {
        cancel.ThrowIfCancellationRequested();
        if (!groundGoal || !(tolerance > 0 && tolerance <= 100) ||
            !(goal.LengthSquared() <= 1e8f && from.LengthSquared() <= 1e8f)) return [];

        // A wide interaction radius can straddle a railing or a floor gap.
        // Require support in the actual target cell, within the original radius.
        int anchor = LandingCell(goal, tolerance);
        if (anchor < 0) return [];
        float initial = Vector3.Distance(At(anchor), goal);
        if (initial > tolerance) return [];

        // One bounded Dijkstra walk supplies all approaches. Move enforces the
        // same reciprocal links, height limits and corner checks as AtlasPath.
        const int visitLimit = 2048;
        float maxWalk = walkInTarget.HasValue ? 32 : 18;
        var costs = new Dictionary<int, float>(512) { [anchor] = initial };
        var queue = new PriorityQueue<int, (float Cost, int Id)>();
        queue.Enqueue(anchor, (initial, anchor));
        List<Landing> options = [];
        int visits = 0;
        while (visits < visitLimit && queue.TryDequeue(out var i, out var entry))
        {
            if (entry.Cost > costs[i]) continue;
            if ((visits++ & 31) == 0) cancel.ThrowIfCancellationRequested();
            var p = At(i);
            bool pad = links[i] == 15 && OpenColumn(i, goal.Y);
            // Indoor objectives can be several rooms from an open entrance.
            // Filter before spacing the shortlist so a roof or a lower yard
            // cannot displace the only usable pad on the target floor.
            if (pad && walkInTarget is { } target)
            {
                var delta = p - target;
                pad = Math.Abs(delta.Y) <= 1.25f &&
                    delta.X * delta.X + delta.Z * delta.Z is >= 12.25f and <= 400;
            }
            float tilt = 0;
            for (int d = 0; d < 8; ++d)
            {
                int j = Move(i, d);
                if (j < 0) { pad = false; continue; }
                var q = At(j);
                if (pad)
                {
                    tilt = Math.Max(tilt, Math.Abs(q.Y - p.Y));
                    pad = tilt <= Math.Min(.42f, size * .55f) && OpenColumn(j, goal.Y);
                }
                float walk = entry.Cost + Vector3.Distance(p, q);
                if (walk > maxWalk || costs.TryGetValue(j, out var old) && walk >= old) continue;
                costs[j] = walk;
                queue.Enqueue(j, (walk, j));
            }
            if (pad)
            {
                // Price flight in walking metres. A pad just across a wall
                // has to pay the entire walk to a real opening.
                float score = entry.Cost + .35f * Vector3.Distance(from, p) + tilt * 2;
                options.Add(new(p, entry.Cost, score));
            }
        }
        cancel.ThrowIfCancellationRequested();
        return SpreadLandings(options);
    }

    private bool OpenColumn(int i, float floor)
    {
        var p = points[i];
        if (Same(i + 1, p.X, p.Z)) return false;
        // A ramp can connect an upper deck to the requested ground. Do not
        // target that deck when a nearer floor is directly underneath it.
        return !Same(i - 1, p.X, p.Z) ||
            Math.Abs(points[i - 1].Height - floor) > Math.Abs(p.Height - floor);
    }

    private static Landing[] SpreadLandings(List<Landing> options)
    {
        if (options.Count == 0) return [];
        static int Compare(Landing a, Landing b) => (a.Score, a.GroundCost, a.Point.X, a.Point.Z)
            .CompareTo((b.Score, b.GroundCost, b.Point.X, b.Point.Z));
        options.Sort(Compare);
        // Keep distant alternatives even on an apparently open plaza. The
        // nearby cluster can all be below one roof missing from the atlas.
        List<Landing> chosen = new(8) { options[0] };
        foreach (float spacing in new float[] { 12, 8, 5, 3, 1.5f })
        {
            foreach (var option in options)
            {
                bool distinct = true;
                foreach (var other in chosen)
                {
                    var delta = option.Point - other.Point;
                    if (delta.X * delta.X + delta.Z * delta.Z >= spacing * spacing) continue;
                    distinct = false;
                    break;
                }
                if (!distinct) continue;
                chosen.Add(option);
                if (chosen.Count == 8 || spacing >= 8) break;
            }
            if (chosen.Count == 8) break;
        }
        chosen.Sort(Compare);
        return chosen.ToArray();
    }
}
