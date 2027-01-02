using System.Numerics;
using System.Reflection;
using Dalamud.Plugin;
using Wayfinder;
using static LocalToolkit.SparrowNavigation;

namespace LocalToolkit;

// Travel owns only the walk. If a crystal is needed, AG submits it once
// after checking the live quote and character, then observes the actual landing.
internal sealed class SparrowTravel(IDalamudPluginInterface api, NavigationManager navigation)
{
    private readonly NavigationChannel ready = new(api.GetIpcSubscriber<bool>("Sparrow.Ready"));
    private readonly NavigationChannel surfaceReady = new(api.GetIpcSubscriber<bool>("Sparrow.SurfaceReady"));
    private readonly NavigationChannel travel = new(api.GetIpcSubscriber<uint, Vector3, float, bool, ulong>("Sparrow.Travel"));
    private readonly NavigationChannel flyFlag = new(api.GetIpcSubscriber<Vector2, ulong>("Sparrow.FlyFlag"));
    private readonly NavigationChannel diveFlag = new(api.GetIpcSubscriber<Vector2, ulong>("Sparrow.DiveFlag"));
    private readonly NavigationChannel hops = new(api.GetIpcSubscriber<uint, uint, int>("Sparrow.Hops"));
    private readonly NavigationChannel state = new(api.GetIpcSubscriber<ulong, int>("Sparrow.State"));
    private readonly NavigationChannel stop = new(api.GetIpcSubscriber<ulong, bool>("Sparrow.Stop"));

    internal Journey? Plan(AetheryteTravel crystals, uint origin, uint zone, Vector3 destination, float tolerance,
        int fare, string label, bool flag = false, uint hub = 0, bool canTeleport = true,
        FlagMode mode = FlagMode.Auto)
    {
        if (origin == 0 || zone == 0 || !float.IsFinite(destination.LengthSquared()) ||
            navigation.Poll(true).Yield || navigation.SparrowProvider is not { } provider ||
            Handler<Func<bool>>(ready, provider)?.Invoke() != true ||
            Handler<Func<ulong, bool>>(stop, provider) == null ||
            Handler<Func<ulong, int>>(state, provider) is not { } read) return null;
        if (mode != FlagMode.Auto)
        {
            if (!flag || origin != zone || Handler<Func<Vector2, ulong>>(mode == FlagMode.Dive ? diveFlag : flyFlag, provider) == null)
                return null;
        }
        else if (Handler<Func<uint, Vector3, float, bool, ulong>>(travel, provider) == null ||
            Handler<Func<uint, uint, int>>(hops, provider) == null) return null;
        var plan = new Journey(this, provider, read, crystals, origin, zone, destination, tolerance, fare, label,
            flag, hub, canTeleport, mode);
        return plan.Resolve() ? plan : null;
    }

    internal enum Result { Pending, Teleported, Arrived, Stopped, Unavailable, SafeStop }

    // A local Telepo leg may shorten a walk, or connect otherwise
    // disconnected zones. SPARROW starts walking at the actual landing.
    internal static bool CanRelay(bool canTeleport, int walk, int fare) =>
        canTeleport && (walk == -1 || walk > 0 && fare == FlagRoute.Fastest);

    internal sealed class Journey(SparrowTravel owner, Assembly provider, Delegate read, AetheryteTravel crystals,
        uint origin, uint zone, Vector3 destination, float tolerance, int fare, string label, bool flag,
        uint hub, bool canTeleport, FlagMode mode)
    {
        private readonly WeakReference<Delegate> endpoint = new(read);
        private readonly long started = Environment.TickCount64;
        private bool waiting, flight, airborne;
        private ulong ticket;
        private AetheryteQuote? quote;
        private long sent;
        private long uncertainSince;
        internal bool Transferring => sent != 0 && quote != null;
        internal uint PendingTerritory => Transferring ? quote!.Territory : 0u;
        internal bool Moving => ticket != 0;
        internal float ArrivalRadius => flight || mode == FlagMode.Dive ? FlagRoute.SpatialRadius : tolerance;
        internal bool EnteredDestination(uint area) => flag && origin != zone && area == zone &&
            (ticket != 0 || Transferring && quote?.Territory == zone);
        internal bool LocalWalkFailed { get; private set; }
        internal bool RouteFailed { get; private set; }
        internal (uint Area, Vector3 Point) Target => (zone, destination);
        internal string Status { get; private set; } = $"SPARROW 正在核对前往{label}的路线。";

        internal bool Resolve()
        {
            if (origin == zone) return true;
            var count = Handler<Func<uint, uint, int>>(owner.hops, provider)!;
            var walk = count(origin, zone);
            waiting = walk == -2;
            if (waiting || walk == 0) return true;
            if (CanRelay(canTeleport, walk, fare))
                quote = FlagRoute.Relay(crystals.Read(), origin, zone, new(destination.X, destination.Z),
                    fare, hub, walk, count);
            return walk > 0 || quote != null;
        }

        private bool Current => owner.Manager.SparrowProvider == provider &&
            endpoint.TryGetTarget(out var original) && ReferenceEquals(original, owner.state.Handler);

        private Result End(string text, bool routeFailed = false)
        {
            // Cancellations, manual input and pending transfers are not routing failures.
            RouteFailed = routeFailed;
            Status = text;
#if JOURNAL
            JourneyJournal.Note("SPARROW 路段中断", ticket != 0 ? "未核实抵达" :
                Transferring ? "传送回执待查" : "未能继续提交导航", true);
#endif
            return Result.Stopped;
        }

        // GroundReady only covers fixed ground paths. A regular Travel ticket
        // can start on the surface, subject to the same exclusive ownership.
        private bool CanTravel(NavigationSnapshot engines, bool swimming) => swimming
            ? !engines.Yield && engines.Sparrow.State == NavigationState.Idle &&
                Handler<Func<bool>>(owner.surfaceReady, provider)?.Invoke() == true
            : engines.CanSubmit(NavigationEngine.Sparrow);

        internal Result Poll(long now, uint area, bool blocked, int currentFare, bool swimming, FlagTravel.Ride? ride = null)
        {
            var engines = owner.Manager.Poll(true);
            if (engines.Pathfinder.Yield) return End("探路者占用移动，已让出本段。");
            if (Current && Transferring && ticket == 0 && !engines.Realm.Yield && !engines.Vnav.Yield &&
                !engines.Navex.Yield && engines.Sparrow is { State: NavigationState.Unknown, Own: false })
            {
                if (uncertainSince == 0) uncertainSince = now;
                if (now - uncertainSince >= 2500) return End("换区后未恢复 SPARROW 状态，已停止，未重复传送。");
                Status = "正在等待换区后 SPARROW 恢复。";
                return Result.Pending;
            }
            uncertainSince = 0;
            if (!Current || engines.Realm.Yield || engines.Vnav.Yield || engines.Navex.Yield ||
                engines.Sparrow.State == NavigationState.Unknown || ticket == 0 && engines.Sparrow.Yield)
                return End("导航已更换或其他路线接管，已停止。");
            if (ticket != 0)
            {
                airborne |= flight && ride?.Flying == true;
                var phase = Handler<Func<ulong, int>>(owner.state, provider)?.Invoke(ticket);
                if (phase == 1) return Result.Pending;
#if JOURNAL
                JourneyJournal.Note("SPARROW 路线回执", phase switch
                {
                    2 when area == zone => "返回抵达，复核终点",
                    2 => "返回抵达，区域不符",
                    3 => "路线失败",
                    4 => "路线取消",
                    5 when flag => "返回就近安全点，复核落点",
                    _ => "状态未知",
                }, phase != 2 || area != zone);
#endif
                if (phase == 2 && area == zone) return Result.Arrived;
                if (phase == 5 && flag && mode != FlagMode.Dive && tolerance <= FlagRoute.Radius)
                    return Result.SafeStop;
                if (phase == 3 && mode == FlagMode.Auto && flight && !airborne && !swimming && area == zone &&
                    !blocked && !crystals.ConfirmPending &&
                    ride?.GroundSafe == true && engines.CanSubmit(NavigationEngine.Sparrow))
                {
                    // Only an unsuccessful takeoff on the original ground may
                    // fall back. Never resubmit a cancellation or a paid leg.
#if JOURNAL
                    JourneyJournal.Note("旗标起飞未成功", "地面安全，切换步行");
#endif
                    ticket = 0;
                    flight = false;
                    return Ground();
                }
                LocalWalkFailed = phase == 3 && !flag && !flight && area == origin && area == zone &&
                    !blocked && !crystals.ConfirmPending && CanTravel(engines, swimming);
                return End($"SPARROW 未抵达{label}，未重复提交。", routeFailed: phase is 2 or 3);
            }
            if (Handler<Func<bool>>(owner.ready, provider)?.Invoke() != true)
                return End("SPARROW 已关闭外部控制或暂不可用。");
            // Direct flags use their own 3D endpoint. GroundReady and SurfaceReady
            // may both be false while flying or underwater.
            if (mode != FlagMode.Auto)
            {
                if (area != zone || blocked || crystals.ConfirmPending || engines.Sparrow.State != NavigationState.Idle)
                    return End("同区旗标路线的出发条件已变化，已停止。");
                if (mode == FlagMode.Fly && (swimming || ride?.Prepare(now) != FlagTravel.RideStep.Fly))
                    return End("请核对当前坐骑和区域飞行权限，未能飞往旗标。");
                if (TryFlag(ride)) return Result.Pending;
                return End(mode == FlagMode.Dive ? "SPARROW 未接收潜水路线。" : "SPARROW 未接收飞行路线。");
            }
            // Mounted surface movement can reach the swim plane before the
            // condition flag updates. Only the active provider can verify it.
            if (!swimming && engines.Sparrow is { State: NavigationState.Idle, CanRoute:false } &&
                Handler<Func<bool>>(owner.surfaceReady, provider)?.Invoke() == true)
                swimming = true;
            if (swimming && ride?.Pending == true)
                return End("骑乘未确认时进入水面，重新核对角色状态。");
            if (Transferring)
            {
                if (now - sent > 90_000) return End("未确认传送完成，未重复提交。");
                if (area == origin || blocked && ride?.Pending != true || crystals.ConfirmPending) return Result.Pending;
                if (area != quote!.Territory) return End("传送落点与预计区域不符，已停止。");
            }
            else
            {
                if (area != origin || blocked && ride?.Pending != true || crystals.ConfirmPending)
                    return End("区域或角色状态已变化，已停止。");
                if (waiting && now - started > 30_000) return End("等待 SPARROW 出口数据超时。", routeFailed: true);
                // No dispatch has taken place. Let the original travel policy
                // handle unsupported itineraries just as it does with warm maps.
                if (waiting && !Resolve()) return Result.Unavailable;
                if (waiting) return Result.Pending;
                if (quote != null)
                {
                    if (fare != currentFare) return End("费用设置已变化，未提交传送。");
                    if (quote.Territory != zone && (Handler<Func<uint, uint, int>>(owner.hops, provider)
                        ?.Invoke(quote.Territory, zone) is not > 0))
                        return End("步行出口已变化，未提交传送。");
#if JOURNAL
                    JourneyJournal.Note("SPARROW 路线中转", $"水晶报价 {quote.Cost} 金币");
#endif
                    if (!crystals.TryTeleport(quote, fare == FlagRoute.FreeOnly ? 0 : quote.Cost, out var reason))
                        return End(reason);
                    sent = now;
#if JOURNAL
                    JourneyJournal.Note("中转传送已受理", "等待游戏落点");
#endif
                    Status = reason;
                    return Result.Teleported;
                }
            }
            // A new territory can already be visible while the collision
            // scene is still streaming. Keep the landing receipt until ready.
            if (!CanTravel(engines, swimming) && (swimming || ride?.Flying != true))
            {
                if (sent == 0 && now - started > 30_000) return End("等待 SPARROW 路线就绪超时。", routeFailed: true);
                Status = swimming ? "等待 SPARROW 水面路线就绪。" : "等待 SPARROW 核实目的地地面。";
                return Result.Pending;
            }
            if (!swimming && flag && area == zone && ride != null)
            {
                switch (ride.Prepare(now))
                {
                    case FlagTravel.RideStep.Wait:
                        Status = ride.Status;
                        return Result.Pending;
                    case FlagTravel.RideStep.Stop:
                        return End(ride.Status);
                    case FlagTravel.RideStep.Fly:
                        if (TryFlag(ride)) return Result.Pending;
#if JOURNAL
                        JourneyJournal.Note("SPARROW 飞行未受理", "核对地面状态", true);
#endif
                        if (!ride.GroundSafe || !owner.Manager.Poll(true).CanSubmit(NavigationEngine.Sparrow))
                            return End("未确认可用的飞行或地面路线，已停止。", routeFailed: true);
                        break;
                }
            }
            return Ground(swimming);
        }

        private bool TryFlag(FlagTravel.Ride? ride)
        {
            var dive = mode == FlagMode.Dive;
#if JOURNAL
            JourneyJournal.Note(dive ? "请求 SPARROW 潜水" : "请求 SPARROW 飞行", "本区旗标");
#endif
            if (Handler<Func<Vector2, ulong>>(dive ? owner.diveFlag : owner.flyFlag, provider) is not { } send ||
                (ticket = send(new(destination.X, destination.Z))) == 0) return false;
            quote = null;
            flight = !dive;
            airborne = flight && ride?.Flying == true;
#if JOURNAL
            JourneyJournal.Link(ticket, dive ? "SPARROW 旗标潜水" : "SPARROW 旗标飞行");
#endif
            Status = dive ? "SPARROW 正在潜水前往旗标。" : "SPARROW 正在飞往旗标。";
            return true;
        }

        private Result Ground(bool swimming=false)
        {
            quote = null;
#if JOURNAL
            JourneyJournal.Note(swimming ? "请求 SPARROW 水面路线" : "请求 SPARROW 地面路线",
                sent != 0 ? "传送落点已核实" : origin == zone ? "本区步行" : "跨区步行");
#endif
            if (Handler<Func<uint, Vector3, float, bool, ulong>>(owner.travel, provider) is not { } send ||
                (ticket = send(zone, destination, tolerance, flag)) == 0)
                return End($"SPARROW 未接收前往{label}的路线，已停止。", routeFailed: true);
#if JOURNAL
            JourneyJournal.Link(ticket, swimming ? "SPARROW 水面续行" : flag ? "SPARROW 旗标步行" : "SPARROW 目的地步行");
#endif
            Status = swimming ? $"SPARROW 正从水面前往{label}。" : $"SPARROW 正在前往{label}。";
            return Result.Pending;
        }

        internal void Release()
        {
            if (Current && ticket != 0 && Handler<Func<ulong, int>>(owner.state, provider)?.Invoke(ticket) == 1)
            {
                Handler<Func<ulong, bool>>(owner.stop, provider)?.Invoke(ticket);
#if JOURNAL
                JourneyJournal.Note("请求释放 SPARROW 路线", "仅当前活动路段");
#endif
            }
            ticket = 0;
        }
    }

    private NavigationManager Manager => navigation;
}
