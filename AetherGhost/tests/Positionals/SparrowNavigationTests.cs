using System.Numerics;
using System.Reflection;

internal static class SparrowNavigationTests
{
    internal static void Run(Assembly toolkit, Action<bool, string> check)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var adapter = toolkit.GetType("LocalToolkit.SparrowNavigation", true)!;
        var ctor = adapter.GetConstructors(instance).Single();
        var provider = typeof(SparrowNavigationTests).Assembly;
        foreach (var pvp in new[] { false, true })
        {
            var pi = RealmIpcDouble.Create(ctor.GetParameters()[0].ParameterType);
            var gates = new Dictionary<string, RealmIpcDouble>();
            pi.Call = (method, args) =>
            {
                if (method.Name != "GetIpcSubscriber") throw new MissingMethodException(method.Name);
                var gate = RealmIpcDouble.Create(method.ReturnType);
                gates.Add((string)args[0]!, gate);
                return gate;
            };
            var driver = ctor.Invoke([pi, pvp]);
            object? Call(string name, params object[] args) => adapter.GetMethod(name, instance)!.Invoke(driver, args);
            void Read(string state, bool canRoute, bool own)
            {
                var result = Call("Read", provider)!;
                object Member(string key) => result.GetType().GetProperty(key, instance)!.GetValue(result)!;
                check(Member("State").ToString() == state && Member("CanRoute").Equals(canRoute) &&
                    Member("Own").Equals(own), $"SPARROW {state}, can route {canRoute}, owns {own}, PvP {pvp}");
            }
            Read("Unknown", false, false);
            bool busy = false;
            int phase = 0, stops = 0, moves = 0;
            gates["Sparrow.Busy"].Func = () => busy;
            Read("Idle", false, false);
            gates["Sparrow.GroundReady"].Func = (bool combat) => pvp == combat;
            gates["Sparrow.Nearest"].Func = (Vector3 point, float h, float v) => (Vector3?)point;
            var pending = new TaskCompletionSource<IReadOnlyList<Vector3>>();
            using var cancel = new CancellationTokenSource();
            var end = new Vector3(6, 0, 0);
            gates["Sparrow.GroundPath"].Func = (Vector3 from, Vector3 to, bool combat, CancellationToken token) =>
            {
                check(from == Vector3.Zero && to == end && combat == pvp && token == cancel.Token,
                    "SPARROW ground query preserves origin, destination, PvP and cancellation");
                return pending.Task;
            };
            var route = new List<Vector3> { end / 2 };
            gates["Sparrow.Follow"].Func = (List<Vector3> points, bool combat) =>
            {
                check(points.SequenceEqual(route) && pvp == combat, "SPARROW submits only the bounded prefix");
                ++moves;
                busy = true;
                phase = 1;
                return 71UL;
            };
            gates["Sparrow.State"].Func = (ulong id) => id == 71 ? phase : 0;
            gates["Sparrow.Stop"].Func = (ulong id) =>
            {
                check(id == 71 && phase == 1, "SPARROW stops only the submitted active ticket");
                ++stops;
                phase = 4;
                busy = false;
                return true;
            };
            Read("Idle", true, false);
            busy = true;
            Read("Moving", false, false);
            busy = false;
            void Begin() => Call("Calculate", provider, Vector3.Zero, end, cancel.Token);
            Begin();
            Read("Calculating", true, false);
            pending.SetResult([end]);
            Read("Idle", true, false);
            Call("Move", provider, route);
            Read("Moving", true, true);
            Call("Stop", provider, new List<Vector3>(route));
            check(moves == 1 && stops == 0 && Call("Owns", provider, route) is true,
                "SPARROW a different list with equal points cannot release the route");
            busy = false;
            phase = 2;
            check(Call("Arrived", provider, route) is true && Call("Owns", provider, route) is false,
                "SPARROW arrival is distinct from movement");
            Call("Stop", provider, route);
            Begin();
            Call("Move", provider, route);
            Call("Stop", provider, route);
            check(stops == 1 && Call("Arrived", provider, route) is false, "SPARROW cancellation is not arrival");
            Begin();
            Call("Move", provider, route);
            gates["Sparrow.State"].Func = (ulong id) => id == 71 ? 1 : 0;
            Call("Stop", provider, route);
            Read("Moving", false, false);
            check(stops == 1, "SPARROW reloaded provider cannot inherit the original ticket");
        }
    }
}
