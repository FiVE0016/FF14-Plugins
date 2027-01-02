using System.Numerics;
using LocalToolkit;
using Provider = LocalToolkit.PvpPursuitProvider;

internal static class PursuitNavigationTests
{
    internal static void Run(Action<bool, string> check)
    {
        var ready = new NavigationStatus(NavigationState.Idle, CanRoute: true);
        var solo = new NavigationSnapshot(default, default, default, ready);
        var all = new NavigationSnapshot(ready, ready, ready, ready, ready);
        const NavigationEngine sp = NavigationEngine.Sparrow;
        static Provider Pick(NavigationSnapshot s, bool duty = false, bool pathfinderFailed = false, bool cooling = false) =>
            PvpPursuitRoute.Select(s, duty, pathfinderFailed, cooling);
        var noSparrow = all with { Sparrow = default };
        check(Pick(solo) == Provider.Sparrow && Pick(all) == Provider.Sparrow &&
            Pick(all, duty: true) == Provider.Sparrow && Pick(all, pathfinderFailed: true) == Provider.Sparrow,
            "Sparrow has priority in outdoor and duty pursuit");
        check(Pick(noSparrow) == Provider.Pathfinder &&
            Pick(all with { Sparrow = new(NavigationState.Idle) }) == Provider.Pathfinder &&
            Pick(all, cooling: true) == Provider.Pathfinder,
            "outdoor pursuit falls back when Sparrow is absent, unavailable or recovering from failure");
        check(Pick(noSparrow, duty: true) == Provider.None && Pick(all, duty: true, cooling: true) == Provider.None &&
            Pick(all with { Sparrow = new(NavigationState.Idle) }, duty: true) == Provider.None,
            "duty pursuit never uses destination-only fallback");
        check(Pick(default) == Provider.None && Pick(new(ready, ready, ready)) == Provider.None &&
            Pick(noSparrow, pathfinderFailed: true) == Provider.None &&
            Pick(all, pathfinderFailed: true, cooling: true) == Provider.None &&
            Pick(all with { Pathfinder = new(NavigationState.Idle) }, cooling: true) == Provider.None,
            "no fallback to an unready or failed provider");
        foreach (var state in new[] { NavigationState.Moving, NavigationState.Calculating, NavigationState.Paused,
                     NavigationState.Unknown })
        {
            var busy = new NavigationStatus(state);
            check(Pick(all with { Pathfinder = busy }) == Provider.None &&
                Pick(all with { Pathfinder = busy }, pathfinderFailed: true) == Provider.None &&
                Pick(all with { Sparrow = busy }) == Provider.None &&
                Pick(all with { Sparrow = busy }, cooling: true) == Provider.None &&
                Pick(all with { Realm = busy }) == Provider.None &&
                Pick(all with { Navex = busy }) == Provider.None &&
                Pick(all with { Vnav = busy }) == Provider.None &&
                !(all with { Vnav = busy }).CanContinue(sp, true, false) &&
                !(all with { Navex = busy }).CanContinue(sp, true, false), "respect every provider while " + state);
        }
        var own = solo with { Sparrow = new(NavigationState.Moving, CanRoute: true, Own: true) };
        check(Pick(own with { Pathfinder = ready }, cooling: true) == Provider.None,
            "even a previously submitted Sparrow ticket must release before switching engines");
        check(solo.CanContinue(sp, true, false) && own.CanContinue(sp, false, true) &&
            !own.CanContinue(sp, false, false) && !(own with { Realm = new(NavigationState.Moving) }).CanContinue(sp, false, true),
            "only a matching active route may continue, and only while other engines are free");

        var goal = new Vector3(10, 0, 0);
        check(!PvpPursuitRoute.RetargetDue(goal, new(11, 0, 0), 200, 200) &&
            !PvpPursuitRoute.RetargetDue(goal, new(12, 0, 0), 199, 200) &&
            PvpPursuitRoute.RetargetDue(goal, new(12, 0, 0), 200, 200) &&
            !PvpPursuitRoute.RetargetDue(new(12, 0, 0), new(12, 0, 0), 400, 400),
            "retarget only a changed destination after the update interval");
        check(PvpPursuitRoute.WithinBudget(default, goal, new(7, 0, 0), 7) &&
            !PvpPursuitRoute.WithinBudget(default, goal, new(7, 0, 0), 14),
            "retargeting carries forward actual travel instead of restarting the budget");
        check(PvpPursuitRoute.WithinReach(default, new(44, 0, 0)) &&
            !PvpPursuitRoute.WithinReach(default, new(44.01f, 0, 0)) &&
            !PvpPursuitRoute.WithinReach(default, new(.8f, 0, 0)) &&
            !PvpPursuitRoute.WithinReach(default, new(2, 4.01f, 0)) &&
            !PvpPursuitRoute.WithinReach(default, new(float.NaN)), "only finite, nearby ground goals qualify");
        check(PvpPursuitRoute.Valid(default, goal, [new(5, .5f, 0), goal]) &&
            !PvpPursuitRoute.Valid(default, goal, [new(5, 0, 10), goal]) &&
            !PvpPursuitRoute.Valid(default, new(44, 0, 0), [new(22, 0, 10), new(44, 0, 0)]) &&
            !PvpPursuitRoute.Valid(default, goal, [new(0, 1, 0), goal]) &&
            !PvpPursuitRoute.Valid(default, goal, [new(5, 4.01f, 0), goal]), "reject excessive detours, length, steps and height");
        check(!PvpPursuitRoute.Valid(default, goal, null) && !PvpPursuitRoute.Valid(default, goal, []) &&
            !PvpPursuitRoute.Valid(default, goal, [new(7, 0, 0)]) &&
            !PvpPursuitRoute.Valid(default, goal, [new(float.NaN), goal]) &&
            !PvpPursuitRoute.Valid(default, goal, Enumerable.Repeat(goal, 257).ToArray()),
            "reject missing, partial, malformed and oversized paths");

        var floor = new Vector3(1, 2, 3);
        Vector3? Near(Vector3 p, float xz, float y) => xz == .6f && y == .7f ? p : null;
        check(PvpAwareness.MeshPoint(floor, true, null, null, null, null, Near) == floor &&
            PvpAwareness.MeshPoint(floor, false, _ => throw new Exception(), null, null, null, Near) == floor,
            "Sparrow alone can confirm a stacked floor and precedes flat queries");
        check(PvpAwareness.MeshPoint(floor, true, _ => throw new Exception(), null, Near, null,
                (_, _, _) => floor + 3 * Vector3.UnitY) == floor &&
            PvpAwareness.MeshPoint(floor, true, null, null, null, null, (_, _, _) => floor + Vector3.UnitX) == null &&
            PvpAwareness.MeshPoint(floor, true, null, null, null, null, (_, _, _) => new(float.NaN)) == null,
            "reject the wrong deck or an invalid Sparrow sample, then try the next same-floor engine");
    }
}
