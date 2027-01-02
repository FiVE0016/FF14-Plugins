using System.Numerics;

namespace Sparrow;

public sealed partial class Plugin
{
    // A caller which found the precise hover point can narrow an existing
    // flight's arrival radius. Never replace a pad or a different token.
    private bool RefineFlight(ulong id, Vector3 point, float radius)
    {
        if (!CanRetarget(id, point, out var here) || !drive.Driving || refresh || waitingForScene ||
            padSearch != null || transfer is { LandAtFlag: true } or { Stage: not AirTransfer.Step.Direct } ||
            route is not { Mode: TravelMode.Flight, Airborne: true } leg) return false;
        var current = Capture();
        if (!leg.RefineFlight(here, point, radius, current, Environment.TickCount64)) return false;
        risk = current;
        DropTransfer();
        return true;
    }
}

internal sealed partial class RouteSession
{
    // Retain at most three freshly verified edges towards the revised goal.
    // The existing steering command stays armed. The normal look-ahead planner
    // fills in the new approach while these edges are in motion.
    internal bool RefineFlight(Vector3 here, Vector3 target, float radius, IRisk risk, long now)
    {
        if (State != Phase.Active || Mode != TravelMode.Flight || !Airborne || fixedPath || preview ||
            JumpActive || entry != null || planner != null || terrain is not Terrain scene ||
            Aim is not { } next || index >= Path.Count || checkedIndex != index ||
            !float.IsFinite(here.LengthSquared()) || !(target.LengthSquared() < 10000f * 10000f) ||
            !(radius >= .1f && radius <= tolerance) || Vector3.DistanceSquared(target, Goal) > 12 * 12)
            return false;
        if (target == Goal && radius == tolerance) return true;
        if (changedAt != 0 && now - changedAt < 350) return false;

        var prefix = new List<Vector3>(3);
        var from = here;
        var currentCost = Cost(risk, now);
        for (var i = index; i < Path.Count && prefix.Count < 3; i++)
        {
            var to = i == index ? next : Path[i];
            var remaining = Vector3.DistanceSquared(to, target);
            if (!(remaining >= 6 * 6 && remaining < Vector3.DistanceSquared(from, target)) ||
                Vector3.DistanceSquared(from, to) > 8 * 8 || !scene.Clear(from, to, Mode) ||
                !(scene.FlightTurnCost(from, to, target, radius) <= .001f) ||
                !(risk.Cost(from, to) <= plannedRisk.Cost(from, to) + .001f) ||
                !float.IsFinite(currentCost.Cost(from, to)) ||
                !(currentCost.Cost(from, to) <= planningCost.Cost(from, to) + .001f)) break;
            prefix.Add(to);
            from = to;
        }
        if (prefix.Count == 0 || Vector3.DistanceSquared(here, from) < 3 * 3) return false;

        // Clear all work based on the old destination, including terrain
        // hints and speculative continuations, before installing the prefix.
        tolerance = radius;
        UpdateGoal(here, target, risk, now);
        planner = null;
        Path = prefix;
        Aim = next;
        checkedIndex = 0;
        checkedFrom = here;
        lastCheck = now;
        Exposed = Exposure(here, risk, 24f) > .001f;
        Observe("沿已复核航段接续精确落点");
        return true;
    }
}
