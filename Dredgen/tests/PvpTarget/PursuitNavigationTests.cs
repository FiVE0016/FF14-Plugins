using System.Numerics;
using LocalToolkit;

internal static class PursuitNavigationTests
{
    internal static void Run(Action<bool, string> check)
    {
        var ready = new NavigationStatus(NavigationState.Idle, CanRoute: true);
        var solo = new NavigationSnapshot(default, default, default, ready);
        var all = new NavigationSnapshot(ready, ready, ready, ready);
        const NavigationScene combat = NavigationScene.Combat;
        const NavigationEngine sp = NavigationEngine.Sparrow;
        check(default(NavigationSnapshot).SelectFor(combat) == NavigationEngine.None &&
            solo.SelectFor(combat) == sp && all.SelectFor(combat) == sp, "no navigation required, Sparrow first for pursuit");
        check(all.SelectFor(combat, excludeSparrow: true) == NavigationEngine.Navex &&
            all.SelectFor(combat, excludeSparrow: true, excludeNavex: true) == NavigationEngine.Vnav &&
            all.SelectFor(combat, excludeSparrow: true, excludeNavex: true, excludeVnav: true) == NavigationEngine.Realm &&
            solo.SelectFor(combat, excludeSparrow: true) == NavigationEngine.None, "declined calculation cools down before fallback");
        foreach (var state in new[] { NavigationState.Moving, NavigationState.Calculating, NavigationState.Paused,
                     NavigationState.Unknown })
        {
            var busy = new NavigationStatus(state);
            check((all with { Sparrow = busy }).SelectFor(combat) == NavigationEngine.None &&
                (all with { Realm = busy }).SelectFor(combat) == NavigationEngine.None &&
                !(all with { Vnav = busy }).CanContinue(sp, true, false) &&
                !(all with { Navex = busy }).CanContinue(sp, true, false), "respect every provider while " + state);
        }
        var own = solo with { Sparrow = new(NavigationState.Moving, CanRoute: true, Own: true) };
        check(solo.CanContinue(sp, true, false) && own.CanContinue(sp, false, true) &&
            !own.CanContinue(sp, false, false) && !(own with { Realm = new(NavigationState.Moving) }).CanContinue(sp, false, true),
            "only a matching active route may continue, and only while other engines are free");

        var goal = new Vector3(10, 0, 0);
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
