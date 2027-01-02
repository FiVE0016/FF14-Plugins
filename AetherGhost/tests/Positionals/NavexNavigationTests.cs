using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

// Inert fixtures from the actual Navex DLL. Never initialize the plugin, submit paths or call a movement IPC.
internal static class NavexNavigationTests
{
    private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    internal static void Run(Assembly navex, Assembly toolkit, Action<bool, string> check)
    {
        var adapter = toolkit.GetType("LocalToolkit.NavexNavigation", true)!;
        var observe = adapter.GetMethod("Observe", BindingFlags.Static | BindingFlags.NonPublic)!;
        object Blank(string name) => RuntimeHelpers.GetUninitializedObject(navex.GetType("Navex." + name, true)!);
        static FieldInfo Field(object holder, string name) => holder.GetType().GetField(name, Members)!;
        static void Set(object holder, string name, object? value) => Field(holder, name).SetValue(holder, value);
        static void Link(object holder, object obj) => holder.GetType().GetFields(Members)
            .Single(f => f.FieldType == obj.GetType()).SetValue(holder, obj);

        void Expect(object status, string expected, string why)
        {
            object? Read(string member) => status.GetType().GetProperty(member, Members)!.GetValue(status);
            check(Read("State")?.ToString() == expected && Read("Own") is false && Read("CanRoute") is false,
                $"Navex {why}: expected {expected}, got {status}");
        }

        var adapterShell = RuntimeHelpers.GetUninitializedObject(adapter);
        Expect(adapter.GetMethod("Read", Members)!.Invoke(adapterShell, [null])!, "Missing", "not loaded");
        Expect(observe.Invoke(null, [navex, null])!, "Unknown", "unregistered channel");
        Expect(observe.Invoke(null, [navex, (Func<ulong>)(() => 1UL)])!, "Unknown", "foreign provider");

        var executor = Blank("Runtime.NavigationMoveExecutor");
        var loader = Blank("Runtime.NavDataLoader");
        var store = Blank("Runtime.NavDataStore");
        var service = Blank("Runtime.NavigationService");
        Link(loader, store);
        Link(executor, store);
        var queries = (IDictionary)Activator.CreateInstance(Field(service, "activeQueries").FieldType)!;
        Set(service, "sessionLock", Activator.CreateInstance(Field(service, "sessionLock").FieldType));
        Set(service, "activeQueries", queries);
        Set(loader, "groundProgress", -1f);
        Set(loader, "flightProgress", -1f);

        Func<ulong> Owner(object move)
        {
            var ipc = Blank("Integration.PluginIPC");
            Link(ipc, move);
            Link(ipc, service);
            Link(ipc, loader);
            return ipc.GetType().GetMethods(Members).First(m => m.ReturnType == typeof(ulong) &&
                m.GetParameters().Length == 0 && m.Name.StartsWith("<Start>", StringComparison.Ordinal))
                .CreateDelegate<Func<ulong>>(ipc);
        }
        var source = Owner(executor);
        Expect(observe.Invoke(null, [toolkit, source])!, "Unknown", "stale provider");
        void Test(string expected, string why) => Expect(observe.Invoke(null, [navex, source])!, expected, why);
        Test("Loading", "missing ground mesh");
        Set(loader, "groundProgress", 0.5f);
        Test("Loading", "building mesh");
        Set(loader, "groundProgress", -1f);
        var data = RuntimeHelpers.GetUninitializedObject(Field(store, "current").FieldType);
        var ground = data.GetType().GetProperty("Ground")!.PropertyType;
        Link(data, RuntimeHelpers.GetUninitializedObject(ground));
        Set(store, "current", data);
        Test("Idle", "ground ready");
        Set(loader, "isFlightSupported", true);
        Test("Idle", "flight pending but ground ready");
        queries.Add(1L, null);
        Test("Calculating", "another plugin planning before execution");
        queries.Clear();
        var path = RuntimeHelpers.GetUninitializedObject(Field(executor, "activePath").FieldType);
        var pending = typeof(Task).GetMethod("FromResult")!.MakeGenericMethod(path.GetType()).Invoke(null, [path]);
        Set(executor, "pendingPlanTask", pending);
        Test("Calculating", "pending managed move");
        Set(executor, "pendingPlanTask", null);
        Set(executor, "activePath", path);
        Test("Moving", "direct path without a plan ID");
        Set(executor, "isPaused", true);
        Test("Paused", "paused direct path");
        var second = Blank("Runtime.NavigationMoveExecutor");
        Link(second, store);
        source = Owner(second);
        Test("Idle", "new provider must not reuse old movement state");

        var contracts = VnavNavigationTests.Contracts(navex, navex: true);
        var ctor = adapter.GetConstructors(Members).Single();
        var pi = VnavGate.Make(ctor.GetParameters().Single().ParameterType);
        var registrations = new HashSet<string>();
        pi.Handle = (method, args) =>
        {
            if (method.Name != "GetIpcSubscriber") throw new InvalidOperationException(method.Name);
            var name = (string)args[0]!;
            var (signature, handler) = contracts[name];
            var types = method.GetGenericArguments();
            var action = types[^1] == typeof(object);
            var expected = action ? System.Linq.Expressions.Expression.GetActionType(types[..^1]) :
                System.Linq.Expressions.Expression.GetFuncType(types);
            check(signature == expected && registrations.Add(name), name + " actual IPC signature");
            var gate = VnavGate.Make(method.ReturnType);
            var original = handler.CreateDelegate(signature, source.Target);
            if (action) gate.Action = original;
            else gate.Func = original;
            return gate;
        };
        var driver = ctor.Invoke([pi]);
        var state = adapter.GetMethod("Read", Members)!.Invoke(driver, [navex])!;
        check(state.GetType().GetProperty("CanRoute", Members)!.GetValue(state) is true &&
            registrations.SetEquals(["Navex.Move.CurrentPlanID", "Navex.Move.Execute", "Navex.Plan.Create",
                "Navex.Plan.Release", "Navex.Plan.GetInfo", "Navex.Query.ResolveWorldXZ"]),
            "Navex ground-ready adapter, only owned plans and no global stop");
        var full = adapter.GetMethod("Complete", BindingFlags.NonPublic | BindingFlags.Static)!;
        bool Complete(int phase, int pathStatus, Vector3 end) =>
            (bool)full.Invoke(null, [(phase, pathStatus, 0, 1, 0, (Vector3?)end, new List<Vector3> { end }), Vector3.One])!;
        check(Complete(2, 1, Vector3.One) && Complete(2, 2, Vector3.One) &&
              !Complete(2, 3, Vector3.One) && !Complete(1, 1, Vector3.One) &&
              !Complete(2, 1, new(float.NaN)) && !Complete(2, 1, new(100)), "completed ground plans only");
        var validator = toolkit.GetType("LocalToolkit.GroundLeg", true)!.GetMethod("Valid",
            BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<Func<IReadOnlyList<Vector3>, Vector3, bool>>();
        check(validator([Vector3.One], Vector3.One) && !validator([], Vector3.Zero) &&
              !validator([new(float.NaN), Vector3.One], Vector3.One) && !validator([Vector3.One], new(100)),
              "same-zone walking validates all points and endpoint before movement");
    }
}
