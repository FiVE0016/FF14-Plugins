using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

internal static class VnavNavigationTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // Recover the installed plugin's actual registered delegate types and methods without
    // executing its IPC constructor. Only the in-memory executor's two read-only getters run.
    internal static Dictionary<string, (Type Signature, MethodInfo Target)> Contracts(Assembly vnav, bool navex = false)
    {
        var cecil = Assembly.Load("Mono.Cecil").GetType("Mono.Cecil.ModuleDefinition", true)!;
        using var module = (IDisposable)cecil.GetMethod("ReadModule", [typeof(string)])!.Invoke(null, [vnav.Location])!;
        dynamic ipc = ((dynamic)module).GetType(navex ? "Navex.Integration.PluginIPC" : "vnavmesh.Internal.PluginIPC");
        var ctor = ((IEnumerable)ipc.Methods).Cast<dynamic>().Single(m => navex ? m.Name == "Start" : m.IsConstructor && !m.IsStatic);
        var result = new Dictionary<string, (Type, MethodInfo)>();
        string? name = null;
        MethodInfo? target = null;
        foreach (dynamic instruction in ctor.Body.Instructions)
        {
            switch ((string)instruction.OpCode.Name)
            {
                case "ldstr":
                    name = instruction.Operand;
                    target = null;
                    break;
                case "ldftn" when name != null:
                    target = (MethodInfo)vnav.ManifestModule.ResolveMethod((int)instruction.Operand.MetadataToken.ToInt32())!;
                    break;
                case "newobj" when name != null && target != null:
                    var type = vnav.ManifestModule.ResolveMethod((int)instruction.Operand.MetadataToken.ToInt32())!.DeclaringType!;
                    result.Add((navex ? "Navex." : "vnavmesh.") + name, (type, target));
                    name = null;
                    break;
            }
        }
        return result;
    }

    internal static void Run(Assembly vnav, Assembly toolkit, Action<bool, string> check)
    {
        var contracts = Contracts(vnav);
        var driver = toolkit.GetType("LocalToolkit.VnavNavigation", true)!;
        var ctor = driver.GetConstructors(Instance).Single();
        var executorType = vnav.GetType("vnavmesh.Movement.Execution.MovementPlanExecutor", true)!;
        var executor = RuntimeHelpers.GetUninitializedObject(executorType);
        var plan = executorType.GetField("activePlan", Instance)!;
        var indices = executorType.GetField("segmentWaypointIndices", Instance)!;
        var points = executorType.GetProperty("Waypoints")!.GetMethod!.CreateDelegate<Func<List<Vector3>>>(executor);
        var flags = new Dictionary<string, bool>
        {
            ["vnavmesh.Nav.IsReady"] = true,
            ["vnavmesh.Path.GetMovementAllowed"] = true
        };
        var channels = new Dictionary<string, VnavGate>();
        int stops = 0;
        void SetPlan(List<Vector3> positions)
        {
            var data = Activator.CreateInstance(plan.FieldType)!;
            var segments = (IList)plan.FieldType.GetProperty("Segments")!.GetValue(data)!;
            var segment = Activator.CreateInstance(segments.GetType().GetGenericArguments()[0])!;
            segment.GetType().GetProperty("Waypoints")!.SetValue(segment, positions);
            segments.Add(segment);
            indices.SetValue(executor, new[] { 0 });
            plan.SetValue(executor, data);
        }
        var pi = VnavGate.Make(ctor.GetParameters().Single().ParameterType);
        pi.Handle = (method, args) =>
        {
            if (method.Name != "GetIpcSubscriber") throw new InvalidOperationException(method.Name);
            var name = (string)args[0]!;
            var (signature, handler) = contracts[name];
            var types = method.GetGenericArguments();
            var action = types[^1] == typeof(object);
            var expected = action ? (types.Length == 1 ? typeof(Action) :
                System.Linq.Expressions.Expression.GetActionType(types[..^1])) :
                System.Linq.Expressions.Expression.GetFuncType(types);
            check(signature == expected, name + " actual IPC signature");
            var gate = VnavGate.Make(method.ReturnType);
            var owner = handler.DeclaringType == executorType ? executor :
                RuntimeHelpers.GetUninitializedObject(handler.DeclaringType!);
            var original = handler.CreateDelegate(signature, owner);
            if (action) gate.Action = original;
            else gate.Func = original;
            gate.Handle = (call, values) =>
            {
                // Never invoke a real move, stop, or path query.
                if (call.Name == "InvokeFunc") return name == "vnavmesh.Path.ListWaypoints"
                    ? points() : flags.GetValueOrDefault(name);
                if (call.Name != "InvokeAction") throw new InvalidOperationException(call.Name);
                if (name == "vnavmesh.Path.MoveTo" && values is [List<Vector3> route, false]) SetPlan(route);
                else if (name == "vnavmesh.Path.Stop") { stops++; plan.SetValue(executor, null); }
                else throw new InvalidOperationException(name);
                return null;
            };
            channels.Add(name, gate);
            return gate;
        };
        var adapter = ctor.Invoke([pi]);
        object Read() => driver.GetMethod("Read")!.Invoke(adapter, [vnav])!;
        void Expect(string expected, bool canRoute)
        {
            var status = Read();
            check(status.GetType().GetProperty("State")!.GetValue(status)?.ToString() == expected &&
                  status.GetType().GetProperty("CanRoute")!.GetValue(status) is bool route && route == canRoute,
                $"vnavmesh expected {expected}, can route={canRoute}, actual {status}");
        }
        var submitted = new List<Vector3> { new(1, 0, 1), new(2, 0, 2) };
        bool Owns(List<Vector3> route) => driver.GetMethod("Owns")!.Invoke(adapter, [vnav, route]) is true;
        void Move() => ((Task)driver.GetMethod("Move")!.Invoke(adapter, [vnav, submitted])!).GetAwaiter().GetResult();
        void Stop() => driver.GetMethod("Stop")!.Invoke(adapter, [vnav, submitted]);

        check(channels.Count == 10 && channels["vnavmesh.Path.Stop"].Action?.Target == executor, "native executor delegate");
        Expect("Idle", true);
        var ready = channels["vnavmesh.Nav.IsReady"];
        var native = ready.Func;
        ready.Func = (Func<bool>)(() => true);
        Expect("Unknown", false);
        ready.Func = native;
        flags["vnavmesh.Nav.IsReady"] = false;
        Expect("Loading", false);
        flags["vnavmesh.Nav.IsReady"] = true;
        flags["vnavmesh.Path.GetMovementAllowed"] = false;
        Expect("Paused", false);
        flags["vnavmesh.Path.GetMovementAllowed"] = true;
        flags["vnavmesh.SimpleMove.PathfindInProgress"] = true;
        Expect("Calculating", false);
        flags["vnavmesh.SimpleMove.PathfindInProgress"] = false;
        flags["vnavmesh.Nav.PathfindInProgress"] = true;
        Expect("Calculating", true);
        flags["vnavmesh.Nav.PathfindInProgress"] = false;
        Move();
        Expect("Moving", true);
        flags["vnavmesh.Nav.PathfindInProgress"] = true;
        Expect("Moving", false);
        flags["vnavmesh.Nav.PathfindInProgress"] = false;
        check(Owns(submitted) && !Owns([.. submitted]), "vnavmesh submitted route identity");
        indices.SetValue(executor, new[] { 2 });
        check(!Owns(submitted), "vnavmesh empty path is not evidence of ownership");
        indices.SetValue(executor, new[] { 1 });
        check(Owns(submitted), "vnavmesh consumed prefix");
        SetPlan([.. submitted]);
        check(!Owns(submitted), "vnavmesh same points under a different plan");
        Stop();
        check(stops == 0 && points().SequenceEqual(submitted), "foreign plan must survive stop");
        plan.SetValue(executor, null);
        Move();
        var gate = channels["vnavmesh.Path.Stop"];
        var handler = gate.Action;
        gate.Action = (Action)(() => { });
        check(!Owns(submitted), "vnavmesh replaced IPC owner");
        Stop();
        check(stops == 0, "no stop via replacement channel");
        gate.Action = handler;
        Stop();
        Stop();
        check(stops == 1 && !Owns(submitted), "vnavmesh stop exactly once");
        Expect("Idle", true);
    }
}

// Use a proxy to supply the runtime's real subscriber interfaces, isolated from the game.
public class VnavGate : DispatchProxy
{
    public object Channel => this;
    public Delegate? Action { get; set; }
    public Delegate? Func { get; set; }
    internal Func<MethodInfo, object?[], object?> Handle = null!;

    internal static VnavGate Make(Type contract) => (VnavGate)Create(contract, typeof(VnavGate));
    protected override object? Invoke(MethodInfo? method, object?[]? args) => Handle(method!, args ?? []);
}
