using System.Numerics;

namespace LocalToolkit;

internal enum PvpPursuitProvider { None, Pathfinder, Sparrow }

// Duty routes follow an approved path. Outdoor travel checks the distance
// actually walked, including any movement before the target shifted.
internal static class PvpPursuitRoute
{
    internal static PvpPursuitProvider Select(NavigationSnapshot state, bool inDuty, bool pathfinderFailed, bool sparrowCooling)
    {
        if (state.Yield) return PvpPursuitProvider.None;
        if (!sparrowCooling && state.CanSubmit(NavigationEngine.Sparrow)) return PvpPursuitProvider.Sparrow;
        return !inDuty && !pathfinderFailed && state.Pathfinder is { State: NavigationState.Idle, CanRoute: true }
            ? PvpPursuitProvider.Pathfinder : PvpPursuitProvider.None;
    }

    internal static bool RetargetDue(Vector3 goal, Vector3 destination, long now, long next) =>
        now >= next && Vector3.DistanceSquared(goal, destination) > 1;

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
