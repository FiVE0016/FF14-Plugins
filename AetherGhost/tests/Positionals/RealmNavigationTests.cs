using System.Numerics;
using System.Reflection;

internal static class RealmNavigationTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static void Run(Assembly realm, Assembly toolkit, Action<bool, string> check)
    {
        // Compare actual provider registrations with the closed GetIpcSubscriber<T...>
        // signatures requested by the driver. No plugin or route is started.
        var contracts = new Dictionary<string, Type[]>();
        var host = realm.GetType("MappingTheRealm.TravelHost", true)!;
        foreach (var method in new[] { "BindEndpoints", "BindNavigationEndpoints" })
        {
            var body = host.GetMethod(method, Instance)!.GetMethodBody()!.GetILAsByteArray()!;
            for (var i = 0; i + 10 <= body.Length; ++i)
            {
                // ldstr "MappingTheRealm.XXX"; callvirt GetIpcProvider<...>
                if (body[i] != 0x72 || body[i + 4] != 0x70 || body[i + 5] != 0x6f) continue;
                var key = host.Module.ResolveString(BitConverter.ToInt32(body, i + 1));
                if (!key.StartsWith("MappingTheRealm.", StringComparison.Ordinal)) continue;
                var call = host.Module.ResolveMethod(BitConverter.ToInt32(body, i + 6));
                if (call?.Name == "GetIpcProvider") contracts.Add(key, call.GetGenericArguments());
            }
        }

        FlagRouteTests.Run(realm, toolkit, contracts, check);
        var driver = toolkit.GetType("LocalToolkit.RealmNavigation", true)!;
        var piType = driver.GetConstructors(Instance).Single().GetParameters()[0].ParameterType;
        var provider = typeof(RealmNavigationTests).Assembly;
        var owner = RealmIpcDouble.Create(piType.Assembly.GetType("Dalamud.Plugin.IExposedPlugin", true)!);
        bool loaded = true;
        owner.Call = (method, _) => method.Name switch
        {
            "get_InternalName" => "MappingTheRealm",
            "get_IsLoaded" => loaded,
            _ => throw new MissingMethodException(method.Name)
        };
        var gates = new Dictionary<string, RealmIpcDouble>();
        var pi = RealmIpcDouble.Create(piType);
        pi.Call = (method, args) =>
        {
            if (method.Name == "GetPlugin") return ReferenceEquals(args[0], provider) ? owner : null;
            if (method.Name != "GetIpcSubscriber") throw new MissingMethodException(method.Name);
            var name = (string)args[0]!;
            check(contracts.TryGetValue(name, out var parameters) && parameters.SequenceEqual(method.GetGenericArguments()),
                "MTR contract " + name);
            var gate = RealmIpcDouble.Create(method.ReturnType);
            gates.Add(name["MappingTheRealm.".Length..], gate);
            return gate;
        };
        var instance = Activator.CreateInstance(driver, Instance, null, [pi], null)!;
        var flight = false;
        bool walking = false, path = false, finding = false, mine = false, ground = false;
        int calls = 0, stops = 0;
        var pending = new TaskCompletionSource();
        Vector3[]? received = null;
        var sample = new Vector3(1, 0, 3);
        using var cancel = new CancellationTokenSource();
        gates["IsReady"].Func = () => true;
        gates["IsMoving"].Func = () => walking;
        gates["IsPathing"].Func = () => path;
        gates["IsPathfinding"].Func = () => finding;
        gates["IsPathingForCaller"].Func = () => mine;
        gates["GetMeshStatus"].Func = () => (130u, ground, false, false, !ground, 0.25f);
        int probes = 0;
        Func<Vector3, Vector3?> floor = point => point;
        gates["GetNearestPointOnMesh"].Func = (Vector3 point, float xz, float y) =>
        {
            ++probes;
            return floor(point);
        };
        gates["CalculatePath"].Func = (Vector3 from, Vector3 to, bool fly, CancellationToken token) =>
        {
            check(!fly && from == Vector3.Zero && to == sample && token == cancel.Token, "MTR cancellable ground query");
            return Task.FromResult(new[] { to });
        };
        gates["MoveAlongPath"].Func = (Vector3[] points, bool fly) =>
        {
            ++calls;
            received = points;
            flight = fly;
            mine = path = true;
            return pending.Task;
        };
        gates["StopAsync"].Func = () =>
        {
            ++stops;
            return Task.CompletedTask;
        };
        object? Call(string name, params object?[] args) => driver.GetMethod(name, Instance)!.Invoke(instance, args);
        void Status(string name, bool writable = false, bool own = false)
        {
            var status = Call("Read", provider)!;
            object Read(string key) => status.GetType().GetProperty(key, Instance)!.GetValue(status)!;
            check(Read("State").ToString() == name && Read("CanRoute").Equals(writable) && Read("Own").Equals(own),
                $"MTR {name}, writable {writable}, owned {own}");
        }
        Status("Loading");
        path = true;
        Status("Moving");
        ground = true;
        path = false;
        Status("Idle", true);
        uint territory = 0;
        driver.GetProperty("Territory", Instance)!.SetValue(instance, (Func<uint>)(() => territory));
        Status("Loading");
        territory = 131;
        Status("Loading");
        territory = 130;
        Status("Idle", true);
        finding = true;
        Status("Calculating", true);
        finding = false;
        var query = (Task<IReadOnlyList<Vector3>>)Call("Calculate", provider, Vector3.Zero, sample, cancel.Token)!;
        check(query.IsCompletedSuccessfully && query.Result.SequenceEqual([sample]), "MTR query result");
        List<Vector3> route = [sample];
        bool Refuses(List<Vector3> points)
        {
            try { Call("Move", provider, points); }
            catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { return calls == 0; }
            return false;
        }
        path = true;
        check(Refuses(route), "MTR an external route started during the query");
        path = false;
        floor = point => point.Z is > 1 and < 2 ? null : point;
        check(Refuses(route), "MTR rejects gaps between waypoints");
        Call("Calculate", provider, Vector3.Zero, sample, cancel.Token);
        floor = point => point.Z < 1 ? point : point with { Y = 0.75f };
        check(Refuses(route), "MTR rejects an abrupt ledge");
        Call("Calculate", provider, Vector3.Zero, sample, cancel.Token);
        floor = point => point;
        probes = 0;
        check(Refuses([new(5000, 0, 0)]) && probes <= 1, "MTR never scans a long route");
        Call("Calculate", provider, Vector3.Zero, sample, cancel.Token);
        floor = point => point with { Y = MathF.Floor(point.Z) * 0.2f };
        probes = 0;
        var task = Call("Move", provider, route);
        check(probes is >= 7 and <= 9, "MTR samples a short staircase once before moving");
        check(task == pending.Task && !flight && received!.SequenceEqual(route) && calls == 1, "MTR submit exact walking points");
        Status("Moving", true, true);
        walking = true;
        check(Call("Owns", provider, route) is true, "MTR active caller");
        Call("Stop", provider, new List<Vector3>(route));
        loaded = false;
        Call("Stop", provider, route);
        loaded = true;
        mine = false;
        Call("Stop", provider, route);
        check(stops == 0, "MTR never stops a stale provider, a different request or another caller");
        mine = true;
        var actual = gates["IsPathingForCaller"].Func;
        gates["IsPathingForCaller"].Func = new Func<bool>(string.Empty.GetEnumerator().MoveNext);
        Status("Moving");
        Call("Stop", provider, route);
        check(stops == 0, "MTR different IPC owner rejected");
        gates["IsPathingForCaller"].Func = actual;
        Call("Stop", provider, route);
        pending.SetResult();
        Call("Stop", provider, route);
        check(stops == 1 && Call("Owns", provider, route) is false, "MTR completion releases ownership");
        walking = path = mine = false;
        gates["IsMoving"].Func = null;
        Status("Unknown");
    }
}

public class RealmIpcDouble : DispatchProxy
{
    public RealmIpcDouble Channel => this;
    public Delegate? Func { get; set; }
    public Func<MethodInfo, object?[], object?>? Call { get; set; }
    internal static RealmIpcDouble Create(Type api) => (RealmIpcDouble)Create(api, typeof(RealmIpcDouble));
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        "InvokeFunc" => Func!.DynamicInvoke(args),
        "get_HasFunction" => Func != null,
        _ => Call!(method, args ?? [])
    };
}
