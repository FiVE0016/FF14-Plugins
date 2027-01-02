using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Sparrow;

internal static class FlightApproachChecks
{
    internal static void Run(IDalamudPluginInterface api, IFramework frame, ICondition flags, IObjectTable objects,
        Action<Vector3> reset, Action<bool, string> check)
    {
        var start = api.Get<Func<Vector3, float, int, ulong>>("Start");
        var refine = api.Get<Func<ulong, Vector3, float, bool>>("RefineFlight");
        var state = api.Get<Func<ulong, int>>("State");
        var driving = api.Get<Func<ulong, bool>>("Driving");
        reset(Vector3.Zero);
        var me = objects.LocalPlayer!;
        flags[ConditionFlag.Mounted] = flags[ConditionFlag.InFlight] = true;
        me.Position = new(0, 9, 0);
        var coarse = new Vector3(45, 9, 0);
        var hover = new Vector3(43.35f, 10.55f, 0);
        var id = start(coarse, 2.85f, (int)TravelMode.Flight);
        for (int i = 0; i < 200 && !driving(id); ++i) frame.Run();
        check(id != 0 && driving(id), "initial flight is steering");
        check(!refine(id + 1, hover, .55f) && !refine(0, hover, .55f) &&
            !refine(id, hover + Vector3.UnitZ * 40, .55f) && !refine(id, hover, 4) &&
            !refine(id, hover, float.NaN), "refinement owns only the current nearby endpoint");
        Drive.ManualInput = true;
        check(!refine(id, hover, .55f), "manual movement blocks refinement");
        Drive.ManualInput = false;
        Scene.Current = SceneState.Streaming;
        check(!refine(id, hover, .55f), "no refinement when scene is unavailable");
        Scene.Current = SceneState.Ready;
        Scene.Blocked = true;
        check(!refine(id, hover, .55f), "cannot carry a prefix across a new wall");
        Scene.Blocked = false;
        check(driving(id) && refine(id, hover, .55f) && driving(id) && state(id) == 1,
            "retain steering and ownership during verified refinement");
        var before = me.Position;
        frame.Run();
        check(driving(id) && me.Position.X > before.X, "no idle frame after a safe endpoint handoff");
        for (int i = 0; i < 1000 && state(id) == 1; ++i) frame.Run();
        check(state(id) == 2 && Vector3.Distance(me.Position, hover) <= .55f &&
            !refine(id, coarse, .5f), "finish within the new radius and reject the expired ticket");
        reset(Vector3.Zero);
        id = start(20 * Vector3.UnitX, 2.85f, (int)TravelMode.Ground);
        for (int i = 0; i < 200 && !driving(id); ++i) frame.Run();
        check(id != 0 && driving(id) && !refine(id, 19 * Vector3.UnitX, .55f),
            "no flight refinement on a ground ticket");
        reset(Vector3.Zero);
    }
}
