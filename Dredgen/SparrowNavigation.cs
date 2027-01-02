using System.Numerics;
using System.Reflection;
using Dalamud.Plugin;

namespace LocalToolkit;

// The mesh query does not move or reserve the player. Follow accepts the
// returned path (or a bounded prefix) and grants an individual movement ID.
internal sealed class SparrowNavigation(IDalamudPluginInterface api, bool pvp = false) : INavigationDriver
{
    private readonly NavigationChannel busy = new(api.GetIpcSubscriber<bool>("Sparrow.Busy"));
    private readonly NavigationChannel ready = new(api.GetIpcSubscriber<bool, bool>("Sparrow.GroundReady"));
    private readonly NavigationChannel path = new(api.GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken,
        Task<IReadOnlyList<Vector3>>>("Sparrow.GroundPath"));
    private readonly NavigationChannel nearest = new(api.GetIpcSubscriber<Vector3, float, float, Vector3?>("Sparrow.Nearest"));
    private readonly NavigationChannel follow = new(api.GetIpcSubscriber<List<Vector3>, bool, ulong>("Sparrow.Follow"));
    private readonly NavigationChannel state = new(api.GetIpcSubscriber<ulong, int>("Sparrow.State"));
    private readonly NavigationChannel stop = new(api.GetIpcSubscriber<ulong, bool>("Sparrow.Stop"));
    private WeakReference<Delegate>? endpoint;
    private List<Vector3>? submitted;
    private ulong ticket;
    private CancellationToken cancellation;
    private Task<IReadOnlyList<Vector3>>? pending;

    internal static T? Handler<T>(NavigationChannel channel, Assembly provider) where T : Delegate =>
        channel.Handler is T callback && callback.Method.Module.Assembly == provider ? callback : null;

    private bool Current(Assembly provider) =>
        endpoint?.TryGetTarget(out var original) == true && ReferenceEquals(original, state.Handler) && state.Matches(provider);

    public NavigationStatus Read(Assembly? provider)
    {
        if (provider == null) return new(NavigationState.Missing);
        try
        {
            if (Handler<Func<bool>>(busy, provider) is not { } occupied)
                return new(NavigationState.Unknown, "等待 SPARROW 接口");
            if (occupied())
            {
                var own = submitted != null && Owns(provider, submitted);
                return new(NavigationState.Moving, CanRoute: own, Own: own);
            }
            if (Handler<Func<bool, bool>>(ready, provider) is not { } available ||
                Handler<Func<Vector3, Vector3, bool, CancellationToken, Task<IReadOnlyList<Vector3>>>>(path, provider) == null ||
                Handler<Func<List<Vector3>, bool, ulong>>(follow, provider) == null ||
                Handler<Func<ulong, int>>(state, provider) == null || Handler<Func<ulong, bool>>(stop, provider) == null)
                return new(NavigationState.Idle, "地面接口未就绪，仅观察");
            if (!available(pvp)) return new(NavigationState.Idle, "暂不可接收地面路线");
            if (pending is { IsCompleted: false } && !cancellation.IsCancellationRequested && Current(provider))
                return new(NavigationState.Calculating, CanRoute: true);
            pending = null;
            return new(NavigationState.Idle, CanRoute: true);
        }
        catch (Exception) { return new(NavigationState.Unknown, "无法读取 SPARROW 状态"); }
    }

    internal Vector3? Nearest(Assembly provider, Vector3 point, float horizontal, float vertical) =>
        Handler<Func<Vector3, float, float, Vector3?>>(nearest, provider)?.Invoke(point, horizontal, vertical);

    public Task<IReadOnlyList<Vector3>> Calculate(Assembly provider, Vector3 start, Vector3 destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!float.IsFinite(Vector3.DistanceSquared(start, destination)) ||
            Read(provider) is not { State: NavigationState.Idle, CanRoute: true } ||
            Handler<Func<Vector3, Vector3, bool, CancellationToken, Task<IReadOnlyList<Vector3>>>>(path, provider) is not { } query)
            throw new NavigationDeclined("SPARROW 无法开始地面寻路。");
        ticket = 0;
        submitted = null;
        endpoint = new(state.Handler!);
        cancellation = token;
        return pending = query(start, destination, pvp, token);
    }

    public Task Move(Assembly provider, List<Vector3> route)
    {
        cancellation.ThrowIfCancellationRequested();
        if (route is not { Count: > 0 and <= 4096 } || !route.All(static p => float.IsFinite(p.LengthSquared())) ||
            ticket != 0 || !Current(provider) || Read(provider) is not { State: NavigationState.Idle, CanRoute: true } ||
            Handler<Func<List<Vector3>, bool, ulong>>(follow, provider) is not { } send ||
            (ticket = send(route, pvp)) == 0)
            throw new NavigationDeclined("SPARROW 未接收本次地面路线。");
        submitted = route;
#if JOURNAL
        JourneyJournal.Link(ticket,pvp?"战场短程移动":"指定路段");
#endif
        return Task.CompletedTask;
    }

    private int State(Assembly provider, List<Vector3> route) =>
        ticket != 0 && ReferenceEquals(route, submitted) && Current(provider) &&
        state.Handler is Func<ulong, int> read ? read(ticket) : 0;

    public bool Owns(Assembly provider, List<Vector3> route) => State(provider, route) == 1;
    internal bool Arrived(Assembly provider, List<Vector3> route) => State(provider, route) == 2;
    internal bool Failed(Assembly provider, List<Vector3> route) => State(provider, route) == 3;

    public void Stop(Assembly provider, List<Vector3> route)
    {
        if (Owns(provider, route) && Handler<Func<ulong, bool>>(stop, provider)?.Invoke(ticket) == true)
        {
            ticket = 0;
            submitted = null;
        }
    }
}
