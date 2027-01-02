using System.Numerics;

namespace LocalToolkit;

// Duty routes follow an approved path. A direct outdoor duel also checks actual travel.
internal static class PvpPursuitRoute
{
    internal static bool WithinReach(Vector3 start, Vector3 goal) =>
        Vector3.Distance(start, goal) is > .8f and <= 44f && MathF.Abs(start.Y - goal.Y) <= 4;

    internal static bool WithinBudget(Vector3 start, Vector3 goal, Vector3 current, float travelled) =>
        WithinReach(start, goal) && travelled >= 0 && MathF.Abs(current.Y - start.Y) <= 4 &&
        travelled + Vector3.Distance(current, goal) <= Math.Min(48f, Vector3.Distance(start, goal) * 1.4f + 2);

    internal static bool Valid(Vector3 start, Vector3 goal, IReadOnlyList<Vector3>? points)
    {
        if (!WithinReach(start, goal) || points is not { Count: > 0 and <= 256 } ||
            Vector3.DistanceSquared(points[^1], goal) > 4) return false;
        var limit = Math.Min(48f, Vector3.Distance(start, goal) * 1.4f + 2);
        var previous = start;
        var length = 0f;
        foreach (var point in points)
        {
            var step = point - previous;
            length += step.Length();
            if (!float.IsFinite(length) || length > limit || MathF.Abs(point.Y - start.Y) > 4 ||
                MathF.Abs(step.Y) > .7f + .65f * new Vector2(step.X, step.Z).Length()) return false;
            previous = point;
        }
        return length > .5f;
    }
}
