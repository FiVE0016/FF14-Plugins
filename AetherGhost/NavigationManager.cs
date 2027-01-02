using System.Reflection;
using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

internal readonly record struct NavigationBinding(NavigationEngine Engine, Assembly Provider, INavigationDriver Driver)
{
    internal string Name => Engine switch
    {
        NavigationEngine.Sparrow => "SPARROW",
        NavigationEngine.Navex => "Navex",
        NavigationEngine.Vnav => "vnavmesh",
        _ => "MappingTheRealm",
    };
}

// All external state reads happen on the framework thread. The UI only sees published snapshots.
internal sealed partial class NavigationManager : IDisposable
{
    private sealed record View(NavigationSnapshot Engines);
    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly ToolboxPreferences preferences;
    private readonly RealmNavigation realm;
    private readonly VnavNavigation vnav;
    private readonly NavexNavigation navex;
    private readonly SparrowNavigation sparrow;
    private readonly PathfinderMonitor pathfinder;
    private Assembly? realmPlugin, vnavPlugin, navexPlugin, sparrowPlugin;
    private bool realmConflict, vnavConflict, navexConflict, sparrowConflict;
    private int dirty = 1;
    private long nextScan, nextPoll, nextWarning, nextBlockCheck;
    private DateTime sampled;
    private volatile View current = new(default);
    private volatile string? lastEvent;
    private volatile string? approachBlock;
    private long panelUntil;
    private NavigationSnapshot? reported;
    private long nextReport;
    private bool disposed;

    internal NavigationManager(IDalamudPluginInterface pi, IFramework framework, IClientState client,
        ToolboxPreferences preferences, IPluginLog log)
    {
        this.pi = pi;
        this.framework = framework;
        this.log = log;
        this.preferences = preferences;
        realm = new(pi) { Territory = () => client.TerritoryType };
        vnav = new(pi);
        navex = new(pi);
        sparrow = new(pi);
        pathfinder = new(pi);
        Travel = new(pi, this);
        pi.ActivePluginsChanged += PluginsChanged;
        framework.Update += Update;
    }

    internal NavigationMode Mode => (NavigationMode)preferences.Current.ApproachNavigationMode;
    internal NavigationSnapshot Snapshot => current.Engines;
    internal SparrowTravel Travel { get; }
    internal Assembly? SparrowProvider => sparrowConflict || sparrowPlugin == null ||
        pi.GetPlugin(sparrowPlugin) is not { IsLoaded: true, InternalName: "Sparrow" } ? null : sparrowPlugin;
    internal void Report(string message) => lastEvent = message;

    internal bool NeedsBlockReason()
    {
        var now = Environment.TickCount64;
        if (now < nextBlockCheck || now >= Volatile.Read(ref panelUntil)) return false;
        nextBlockCheck = now + 250;
        return true;
    }

    internal void UpdateBlockReason(string? reason) => approachBlock = reason;

    private void PluginsChanged(IActivePluginsChangedEventArgs _) => Interlocked.Exchange(ref dirty, 1);

    private readonly TravelActivity travelActivity = new("LocalToolkit");
    private void Update(IFramework _)
    {
        travelActivity.Set(Flag?.Busy == true || WorldVisit?.Active == true || Snapshot.Pathfinder.Active);
        var now = Environment.TickCount64;
        if (now < nextPoll && Volatile.Read(ref dirty) == 0) return;
        nextPoll = now + 200;
        var status = Poll();
        if (status != reported && now >= nextReport)
        {
            nextReport = now + 15_000;
            reported = status;
            log.Information("[统一寻路] 探路者 {Pathfinder}，SPARROW {Sparrow}，MTR {Mtr}，vnavmesh {Vnav}，Navex {Navex}。短途引擎 {Provider}。",
                Describe(status.Pathfinder), Describe(status.Sparrow), Describe(status.Realm), Describe(status.Vnav), Describe(status.Navex), status.Select(Mode));
        }
    }

    private void Scan()
    {
        realmPlugin = vnavPlugin = navexPlugin = sparrowPlugin = null;
        realmConflict = vnavConflict = navexConflict = sparrowConflict = false;
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (a.IsDynamic) continue;
            var name = a.GetName().Name;
            if (name is not ("MappingTheRealm" or "vnavmesh" or "Navex" or "Sparrow") ||
                pi.GetPlugin(a) is not { IsLoaded: true } plugin || plugin.InternalName != name) continue;
            switch (name)
            {
                case "MappingTheRealm": realmConflict |= realmPlugin != null; realmPlugin = a; break;
                case "vnavmesh": vnavConflict |= vnavPlugin != null; vnavPlugin = a; break;
                case "Navex": navexConflict |= navexPlugin != null; navexPlugin = a; break;
                case "Sparrow": sparrowConflict |= sparrowPlugin != null; sparrowPlugin = a; break;
            }
        }

        // A plugin can be announced before its entry assembly becomes visible.
        foreach (var plugin in pi.InstalledPlugins)
        {
            if (!plugin.IsLoaded) continue;
            switch (plugin.InternalName)
            {
                case "MappingTheRealm": realmConflict |= realmPlugin == null; break;
                case "vnavmesh": vnavConflict |= vnavPlugin == null; break;
                case "Navex": navexConflict |= navexPlugin == null; break;
                case "Sparrow": sparrowConflict |= sparrowPlugin == null; break;
            }
        }
    }

    internal NavigationSnapshot Poll(bool force = false)
    {
        if (disposed || !framework.IsInFrameworkUpdateThread) return Snapshot;
        var frame = framework.LastUpdateUTC;
        if (!force && frame != default && sampled == frame && Volatile.Read(ref dirty) == 0) return Snapshot;
        sampled = frame;
        var now = Environment.TickCount64;
        NavigationSnapshot state;
        var unknown = new NavigationStatus(NavigationState.Unknown, "等待插件实例");
        try
        {
            if (Interlocked.Exchange(ref dirty, 0) != 0 || now >= nextScan)
            {
                Scan();
                nextScan = now + (realmConflict || vnavConflict || navexConflict || sparrowConflict ? 1_000 : 15_000);
            }
            state = new(realmConflict ? unknown : realm.Read(realmPlugin),
                vnavConflict ? unknown : vnav.Read(vnavPlugin),
                navexConflict ? unknown : navex.Read(navexPlugin),
                sparrowConflict ? unknown : sparrow.Read(sparrowPlugin), pathfinder.Read());
        }
        catch (Exception ex)
        {
            state = new(unknown, unknown, unknown, unknown, unknown);
            if (now >= nextWarning)
            {
                nextWarning = now + 10_000;
                log.Warning("[统一寻路] 暂时让出移动控制。{Error}", DiagnosticPrivacy.Error(ex));
            }
        }
        if (state != Snapshot) current = new(state);
        return state;
    }

    internal bool IsCurrent(NavigationBinding binding) =>
        pi.GetPlugin(binding.Provider) is { IsLoaded: true } plugin &&
        (binding.Engine == NavigationEngine.Realm && plugin.InternalName == "MappingTheRealm" && realmPlugin == binding.Provider ||
         binding.Engine == NavigationEngine.Sparrow && SparrowProvider == binding.Provider ||
         binding.Engine == NavigationEngine.Vnav && plugin.InternalName == "vnavmesh" && vnavPlugin == binding.Provider ||
         binding.Engine == NavigationEngine.Navex && plugin.InternalName == "Navex" && navexPlugin == binding.Provider);

    internal NavigationBinding? Acquire(bool excludeNavex = false, bool excludeVnav = false, bool automatic = false,
        bool excludeSparrow = false)
    {
        if (disposed || !framework.IsInFrameworkUpdateThread) return null;
        var engine = Poll(force: true).SelectFor(automatic ? NavigationScene.Local : NavigationScene.Combat,
            automatic ? NavigationMode.PreferRealm : Mode, excludeNavex, excludeVnav, excludeSparrow: excludeSparrow);
        NavigationBinding? binding = engine switch
        {
            NavigationEngine.Realm when realmPlugin != null => new(engine, realmPlugin, realm),
            NavigationEngine.Vnav when vnavPlugin != null => new(engine, vnavPlugin, vnav),
            NavigationEngine.Navex when navexPlugin != null => new(engine, navexPlugin, navex),
            NavigationEngine.Sparrow when sparrowPlugin != null => new(engine, sparrowPlugin, sparrow),
            _ => null,
        };
        return binding is { } value && IsCurrent(value) ? value : null;
    }

    internal (int Running, int Waypoints) Sample()
    {
        var state = Poll();
        if (state.Realm.State == NavigationState.Moving || state.Navex.State == NavigationState.Moving ||
            state.Sparrow.State == NavigationState.Moving || state.Pathfinder.State == NavigationState.Moving) return (1, -1);
        if (state.Vnav.State == NavigationState.Moving && vnavPlugin != null)
            return (1, vnav.Count(vnavPlugin));
        if (state.Realm.State == NavigationState.Unknown || state.Vnav.State == NavigationState.Unknown ||
            state.Navex.State == NavigationState.Unknown || state.Sparrow.State == NavigationState.Unknown ||
            state.Pathfinder.State == NavigationState.Unknown ||
            state is { Realm.State: NavigationState.Missing, Vnav.State: NavigationState.Missing,
                Navex.State: NavigationState.Missing, Sparrow.State: NavigationState.Missing, Pathfinder.State: NavigationState.Missing }) return (-1, -1);
        return (0, 0);
    }

    public void Dispose()
    {
        disposed = true;
        framework.Update -= Update;
        travelActivity.Dispose();
        pi.ActivePluginsChanged -= PluginsChanged;
    }
}

internal enum GroundState { Pending, UseRealm, Stopped }

// A single, same-map walking leg. MTR retains the caller's full travel options
// whenever a local route cannot be prepared. Never resubmit after movement starts.
internal sealed class GroundLeg(NavigationManager navigation, Vector3? crystal, Vector2? flag)
{
    private NavigationBinding? binding;
    private CancellationTokenSource? cancellation;
    private Task<IReadOnlyList<Vector3>>? query;
    private List<Vector3>? route;
    private long deadline;
    private Vector3 start, destination;
    private bool triedNavex, triedVnav;
    // Only Sparrow.Travel can validate the floor of a heightless map flag.
    private bool triedSparrow = flag.HasValue;
    private long waitUntil;
    internal string Status { get; private set; } = "准备地面寻路。";

    internal bool OnFlagFloor(Vector3 position) => flag.HasValue && route != null && binding is { } active &&
        navigation.IsCurrent(active) && MathF.Abs(position.Y - destination.Y) <= 1.5f;

    internal GroundState Poll(long now, Vector3 position)
    {
        if (binding is not { } active)
        {
            var ready = navigation.Poll(true);
            if (ready.Yield) return Stop("其他导航正在工作，未接管。");
            if (ready.WaitForGround(triedNavex, triedVnav, triedSparrow))
            {
                if (waitUntil == 0) waitUntil = now + 45000;
                if (now >= waitUntil) return Stop("等待地面网格超时，请检查本区寻路数据。");
                Status = "正在生成本区地面网格，就绪后继续。";
                return GroundState.Pending;
            }
            if (navigation.Acquire(triedNavex, triedVnav, automatic: true, excludeSparrow: triedSparrow) is not { } selected ||
                selected.Engine == NavigationEngine.Realm) return GroundState.UseRealm;
            triedSparrow |= selected.Engine == NavigationEngine.Sparrow;
            triedNavex |= selected.Engine == NavigationEngine.Navex;
            triedVnav |= selected.Engine == NavigationEngine.Vnav;
            var target = crystal;
            if (flag is { } xz)
            {
                target = selected.Driver switch
                {
                    NavexNavigation first => first.FlagPoint(selected.Provider, xz),
                    VnavNavigation second => second.FlagPoint(selected.Provider),
                    _ => null,
                };
                if (target is not { } point || !FlagRoute.Within(xz, point, FlagRoute.Radius))
                    return GroundState.Pending;
            }
            if (target == null || !float.IsFinite(Vector3.DistanceSquared(position, target.Value)))
                return GroundState.Pending;
            binding = selected;
            cancellation = new();
            start = position;
            destination = target.Value;
            deadline = now + 6000;
            try { query = selected.Driver.Calculate(selected.Provider, position, destination, cancellation.Token); }
            catch (NavigationDeclined) { return Next(); }
            Status = $"{selected.Name} 正在计算地面路径。";
            return GroundState.Pending;
        }

        var state = navigation.Poll(true);
        if (!navigation.IsCurrent(active)) return Stop("地面寻路插件已更换。");
        if (route != null)
        {
            if (!state.CanContinue(active.Engine, false, active.Driver.Owns(active.Provider, route)))
                return Stop("地面路线已结束或其他导航接管，未再次提交。");
            return GroundState.Pending;
        }
        if (query == null || now >= deadline || Vector3.DistanceSquared(position, start) > 1 ||
            !state.CanContinue(active.Engine, true, false))
            return Stop("算路超时、当前位置或导航状态已变化。");
        if (!query.IsCompleted) return GroundState.Pending;
        if (query.IsCanceled || !state.CanSubmit(active.Engine)) return Stop("算路已取消或其他导航正在工作。");
        if (query.IsFaulted || !Valid(query.Result, destination) ||
            flag is { } pin && (!FlagRoute.Within(pin, query.Result[^1], FlagRoute.Radius) ||
                MathF.Abs(query.Result[^1].Y - destination.Y) > 1.5f)) return Next();
        var points = query.Result.ToList();
        if (!navigation.Poll(true).CanSubmit(active.Engine) || !navigation.IsCurrent(active))
            return Stop("提交前导航状态已变化。");
        route = points;
        var movement = active.Driver.Move(active.Provider, points);
        if (!movement.IsCompletedSuccessfully || !active.Driver.Owns(active.Provider, points))
            return Stop("地面移动未获确认，已停止。");
#if JOURNAL
        JourneyJournal.Note("地面移动已确认", active.Name, source:"LocalToolkit");
#endif
        Status = $"{active.Name} 正在沿地面路径前进。";
        return GroundState.Pending;
    }

    internal static bool Valid(IReadOnlyList<Vector3> points, Vector3 destination) =>
        points is { Count: > 0 and <= 4096 } && points.All(static p => float.IsFinite(p.LengthSquared())) &&
        Vector3.DistanceSquared(points[^1], destination) <= 9;

    private GroundState Next()
    {
        Release();
        return GroundState.Pending;
    }

    private GroundState Stop(string reason)
    {
        Status = reason;
        return GroundState.Stopped;
    }

    internal void Release()
    {
        var old = binding;
        binding = null;
        try
        {
            cancellation?.Cancel();
            if (query != null)
                _ = query.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            if (old is not { } active) return;
            var current = navigation.IsCurrent(active);
            if (active.Driver is NavexNavigation navex) navex.Abandon(current ? active.Provider : null);
            else if (current && route != null && active.Driver.Owns(active.Provider, route))
                active.Driver.Stop(active.Provider, route);
        }
        finally
        {
            cancellation?.Dispose();
            cancellation = null;
            route = null;
            query = null;
        }
    }
}
