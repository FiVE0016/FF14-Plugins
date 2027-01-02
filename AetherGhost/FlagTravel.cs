using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

internal enum FlagMode { Auto, Fly, Dive }

internal sealed partial class NavigationManager
{
    internal FlagTravel? Flag { get; set; }
}

internal sealed partial class FlagTravel : IDisposable
{
    private const string Command = "/agflag";
    private readonly IDalamudPluginInterface pi;
    private readonly NavigationManager navigation;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPlayerState player;
    private readonly IObjectTable objects;
    private readonly ICondition flags;
    private readonly IChatGui chat;
    private readonly ICommandManager commands;
    private readonly IPluginLog log;
    private readonly ToolboxPreferences prefs;
    private readonly IDataManager data;
    private readonly ICallGateSubscriber<uint, Vector3, float, bool, Dictionary<string, object>, Task> path;
    private readonly ICallGateSubscriber<Task> stop;
    private readonly ICallGateSubscriber<bool> mine;
    private readonly NavigationChannel pathGate, mineGate, stopGate;
    private Assembly? provider;
    private WeakReference<Delegate>? submittedEndpoint;
    private Task? route, stopping;
    private GroundLeg? ground;
    private SparrowTravel.Journey? sparrow;
    private readonly PathfinderTravel pathfinder;
    private long retryPathfinder;
    private bool sparrowFailed;
    private int failedTickets;
    private Ride? flagRide;
    private FlagMode mode;
    private VisitInputStamp visitInputs;
    private NativeTeleportReceipt nativeTeleport;
    // Retain the accepted request across deferred retries, even if the
    // subsequent walk fails or the party changes after landing.
    private bool TeleportIssued => nativeTeleport.Origin != 0;
    private readonly Wayfinder.AetheryteTravel crystals;
    private Wayfinder.AetheryteQuote? transfer;
    private ulong character;
    private uint world, territory, map;
    private Vector2 target;
    private int fare;
    private long deadline, next;
    private bool disposed, cancel;
    private readonly TravelRecovery recovery = new();
    private DepartureSweep? departure;
    private bool reached;
    private float dismountRadius;
    private uint landing;
    internal bool Busy { get; private set; }
    internal bool Registered { get; }
    internal string Status { get; private set; } = "插旗后点击前往，再次点击停止。手动移动只会暂时让出控制。";

    internal FlagTravel(IDalamudPluginInterface pi, NavigationManager navigation, IFramework framework,
        IClientState client, IPlayerState player, IObjectTable objects, ICondition flags, IChatGui chat,
        ICommandManager commands, IPluginLog log, ToolboxPreferences prefs, IDataManager data, IGameGui gui)
    {
        this.pi = pi;
        pathfinder = new(pi);
        this.navigation = navigation;
        this.framework = framework;
        this.client = client;
        this.player = player;
        this.objects = objects;
        this.flags = flags;
        this.chat = chat;
        this.commands = commands;
        this.log = log;
        this.prefs = prefs;
        this.data = data;
        this.gui = gui;
        housing = new(gui, objects, player, client, flags, data);
        crystals = new(data, objects, client, flags, gui);
        path = pi.GetIpcSubscriber<uint, Vector3, float, bool, Dictionary<string, object>, Task>("MappingTheRealm.PathToArea");
        mine = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsPathingForCaller");
        stop = pi.GetIpcSubscriber<Task>("MappingTheRealm.StopAsync");
        pathGate = new(path);
        mineGate = new(mine);
        stopGate = new(stop);
        Registered = commands.AddHandler(Command, new CommandInfo(Handle)
        {
            AllowedInMacros = true,
            HelpMessage = "切换旗标导航，潜水中仅前往同区旗标。可飞时自动起飞。再次使用可停止，/agflag stop 只停止。"
        });
        framework.Update += Tick;
        var config = prefs.Current;
        var method = pathGate.Handler?.Method;
        log.Information("[前往旗标] /agflag 已注册 {Registered}，费用 {Fare}，坐骑 {Mount}，MTR 选项接口 {Compatible}。",
            Registered, FlagRoute.FareName(config.FlagFare), config.FlagMount,
            method != null && FlagRoute.Accepts(method.Module.Assembly, method));
    }

    private void Handle(string _, string args)
    {
        if (disposed) return;
        var text = args.Trim();
        if (text.Length == 0) Toggle();
        else if (text.Equals("fly", StringComparison.OrdinalIgnoreCase)) ToggleFlag(false, fly: true);
        else if (text.Equals("stop", StringComparison.OrdinalIgnoreCase)) Stop();
        else chat.Print("[AETHER GHOST] /agflag 切换旗标导航，可飞时自动起飞，/agflag stop 只停止。");
    }

#if JOURNAL
    private bool journalStarted;
    private string journalOrigin = "", journalDelay = "", journalBlock = "";
    private void TrackFlag()
    {
        // A flag can be queued while another trip still owns the recorder.
        if (journalStarted || navigation.WorldVisit?.Active == true) return;
        JourneyJournal.Begin("前往旗标");
        JourneyJournal.Note("收到旗标启动请求", source: journalOrigin);
        journalDelay = journalBlock = "";
        journalStarted = true;
    }

    // Reasons can include key names, menu text or provider messages. Emit only
    // fixed categories. Keep the initiating cause across an async stop receipt.
    private void TrackDelay(string reason)
    {
        if (!journalStarted || cancel || reached || disposed || character == 0 || world == 0 || journalDelay != "") return;
        var input = reason.StartsWith("已让出操作", StringComparison.Ordinal) || reason.StartsWith("检测到新的手动", StringComparison.Ordinal);
        journalDelay = input ? QuickWorldVisit.InputCategory(reason) :
            reason.Contains("其他导航") || reason.Contains("接管") ? "导航占用或归属变化" :
            reason.Contains("传送落点") ? "传送落点不符" :
            reason.Contains("探路者") ? "探路者行程未完成或不可用" :
            reason.Contains("SPARROW") ? "快雀路段未完成或不可用" :
            reason.Contains("MTR") ? "MTR 路段未完成或不可用" :
            reason.Contains("超时") ? "等待超时" :
            reason.Contains("受限") ? "战斗、副本或其他限制" :
            reason.Contains("旗标范围") ? "距离或图层不符" :
            reason.Contains("插旗") ? "缺少有效旗标" :
            reason.Contains("住宅") ? "尚未进入目标小区" :
            reason.Contains("旗标") ? "目标、图层或角色状态变化" :
            reason.Contains("传送") || reason.Contains("费用") ? "传送条件未满足" :
            reason.Contains("登录") || reason.Contains("角色") || reason.Contains("服务器") ? "角色或区域变化" :
            reason.Contains("交互") || departure != null ? "出发条件未满足" : "路线状态待核实";
        JourneyJournal.Note("旗标行程暂缓", journalDelay, !input, source: !input ? "LocalToolkit" :
            reason.Contains("移动或取消") ? QuickWorldVisit.MovementSource() : "来源未明");
    }

    private void TrackWait(string reason, bool input)
    {
        if (!journalStarted || journalBlock == reason) return;
        journalBlock = reason;
        JourneyJournal.Note("旗标等待恢复", reason, source: !input ? "LocalToolkit" :
            reason == "游戏收到移动或取消输入" ? QuickWorldVisit.MovementSource() : "来源未明");
    }
#endif

    internal void Stop() => StopFlag(false);

    private void StopFlag(bool panel)
    {
        if (!Busy || cancel) return;
        cancel = true;
#if JOURNAL
        if (journalStarted) JourneyJournal.Note("收到旗标停止指令", source: panel ? "玩家输入" : "来源未明");
#endif
        bool sent = connection?.Sent == true || pathfinder.Active || recovery.Landing != 0 || transfer != null || sparrow?.Transferring == true;
        recovery.Clear();
        End(sent ? "已停止前往旗标。已提交的传送仍可能完成，落地后不会续行。" : "已停止前往旗标。");
    }

    internal void Toggle() => ToggleFlag(false);

    private void ToggleFlag(bool panel, bool fly = false)
    {
        if (disposed) return;
        // The trip owns both the active ticket and its deferred retries.
        if (Busy) { StopFlag(panel); return; }
        if (saveIssue != null) { chat.Print($"[机灵] {saveIssue}"); return; }
        // Keep the requested mode through manual pauses. Surfacing or dismounting
        // must not turn a local route into an automatic transfer.
        mode = fly ? FlagMode.Fly : flags[ConditionFlag.Diving] ? FlagMode.Dive : FlagMode.Auto;
        Busy = true;
        reached = false;
        retryPathfinder = 0;
        failedTickets = 0;
        sparrowFailed = false;
        nativeTeleport = default;
        networkTried = false;
        destinationMap = 0;
        landing = territory = map = 0;
        character = player.ContentId;
        world = player.CurrentWorld.RowId;
        recovery.Clear();
        Status = "准备核对旗标和导航状态。";
#if JOURNAL
        journalOrigin = panel ? "玩家输入" : "来源未明";
        TrackFlag();
#endif
        departure = new(Environment.TickCount64);
        deadline = Environment.TickCount64 + 30_000;
    }

    internal static string? ModeIssue(FlagMode mode, bool sameMap, bool diving, bool mounted, bool flight)
    {
        if (mode == FlagMode.Auto) return diving ? "已进入潜水，请重新选择旗标路线。" : null;
        if (!sameMap) return "飞行和潜水仅支持当前区域、当前地图层的旗标。";
        if (mode == FlagMode.Dive) return diving ? null : "已离开潜水状态，停止潜水路线。";
        if (!flight) return "请先在旗标设置中开启「SPARROW 允许飞行」。";
        return mounted && !diving ? null : "请先在可飞行区域骑上坐骑，再飞往同区旗标。";
    }

    internal static bool Valid(uint territory, uint map, float x, float z) =>
        territory is > 0 and < ushort.MaxValue && map is > 0 and < ushort.MaxValue &&
        MathF.Abs(x) < 10_000 && MathF.Abs(z) < 10_000;

    internal static bool Arrived(uint expected, uint actual, Vector2 target, Vector3 position) =>
        expected != 0 && expected == actual && FlagRoute.Within(target, position, FlagRoute.Radius);

    internal static bool SafeStop(bool sameLayer, bool grounded, uint expected, uint actual,
        Vector2 target, Vector3 position) => sameLayer && grounded && expected != 0 && expected == actual &&
        FlagRoute.Within(target, position, FlagRoute.SafeStopRadius);

    internal static bool CanCancel(bool pending, bool sameProvider, bool mine) => pending && sameProvider && mine;

    private void Tick(IFramework f)
    {
        if (!Busy || disposed || f.IsFrameworkUnloading) return;
        try
        {
            var now = Environment.TickCount64;
#if JOURNAL
            if (!journalStarted) TrackFlag();
#endif
            if (recovery.Waiting)
            {
                // Keep the original short-circuit order. No second input or flag read for logging.
                var block = !client.IsLoggedIn ? "尚未登录" : player.CurrentWorld.RowId != world ? "原服务器未恢复" :
                    objects.LocalPlayer is not { IsDead: false } ? "角色不可行动" : flags[ConditionFlag.LoggingOut] ? "退出登录中" :
                    flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51] ? "换区中" :
                    flags[ConditionFlag.InCombat] ? "战斗中" : recovery.Landing != 0 && crystals.ConfirmPending ? "传送确认未结束" :
                    map != 0 && !OriginalFlag() ? "原旗标不匹配" : null;
                var current = player.ContentId;
                var area = client.TerritoryType;
                var manual = block == null ? QuickWorldVisit.Manual(false) : null;
                var held = block == null && (manual != null || prefs.ManualActions?.Holding == true);
                if (!recovery.Resume(now, character, current, area, block == null, held))
                {
#if JOURNAL
                    var waiting = current != character ? "原角色未恢复" : area == 0 ? "区域未就绪" : block;
                    TrackWait(waiting ?? (manual != null ? QuickWorldVisit.InputCategory(manual) : held ? "动作保护期" :
                        recovery.Landing != 0 && area != recovery.Landing ? "等待原传送落点" : "等待稳定或重试间隔"),
                        waiting == null && held);
#endif
                    return;
                }
                deadline = now + 900_000;
                departure = new(now);
                visitInputs = prefs.ManualActions?.VisitInputs ?? default;
                Status = "已恢复，重新核对旗标路线。";
#if JOURNAL
                journalDelay = journalBlock = "";
                if (journalStarted) JourneyJournal.Note("旗标行程恢复", "重新核对原目标");
#endif
            }
            Update(now);
        }
        catch (Exception ex)
        {
            log.Warning("[前往旗标] {Reason}", DiagnosticPrivacy.Error(ex));
            End("无法核实旗标或导航状态，未重复提交。");
        }
    }

    private void Update(long now)
    {
        if (stopping != null)
        {
            if (stopping.IsCompleted && route is { IsCompleted: true })
                Finish(stopping.IsCompletedSuccessfully ? "已停止前往旗标。" : "行程已结束，停止请求未能确认。");
            else if (now >= deadline) Finish("未收到停止回执，请检查 MTR 行程。");
            return;
        }
        if (cancel) { End("手动停止前往旗标。"); return; }
        if (navigation.WorldVisit?.Active == true) { End("请先停止跨服行程。"); return; }
        if (now >= deadline)
        {
            if (pathfinder.Active) retryPathfinder = now + 30_000;
            if (sparrow?.Moving == true) sparrowFailed = true;
            End("本次前往旗标超时，等待重新选路。");
            return;
        }
        var local = objects.LocalPlayer;
        var loading = flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51] ||
            client.TerritoryType == 0 || local == null;
        if (mode != FlagMode.Auto && (loading || map != 0 && !OriginalFlag()))
        { EndRoute("区域或旗标已变化，已停止同区路线。"); return; }
        // 探路者驱动方向和跳跃。其行程内只认停止入口和归属回执，不能把合成输入当作手动打断。
        var confirming = connection is { Opened: true, Sent: false };
        if (!pathfinder.Active && QuickWorldVisit.Manual(loading, confirming) is { } reason)
        {
            if (confirming) cancel = true;
            End($"已让出操作，{reason}。");
            return;
        }
        if ((sparrow != null || transfer != null || connection != null) && prefs.ManualActions is { } input && input.VisitInputs != visitInputs)
        {
            var decision = nativeTeleport.Review(input.VisitInputs, now, client.TerritoryType,
                sparrow?.Transferring == true || transfer != null);
#if JOURNAL
            JourneyJournal.Note("旗标传送输入复核", $"{decision} · 最近动作类型 {input.VisitInputs.LastKind} #{input.VisitInputs.LastId}",
                source: decision == TransferInput.Own ? "LocalToolkit" : "来源未明");
#endif
            if (decision == TransferInput.Interrupt)
            {
                if (confirming) cancel = true;
                End("检测到新的手动操作，已停止前往旗标。");
                return;
            }
            if (decision == TransferInput.Observe)
                Status = "传送回报延迟或重复，等待核实原定落点。";
            visitInputs = input.VisitInputs;
        }
        if (flags[ConditionFlag.LoggingOut] || !loading && !client.IsLoggedIn ||
            (route != null || ground != null || transfer != null || sparrow != null || pathfinder.Active) && player.ContentId != 0 && player.ContentId != character)
        { End("角色状态已变化。"); return; }
        if (now < next) return;
        next = now + 200;
        if (loading || local == null || player.ContentId == 0 || player.CurrentWorld.RowId == 0)
        {
            if (connection is { Sent: true }) { Status = "等待旗标中转完成。"; return; }
            if (!pathfinder.Active && route == null && transfer == null && sparrow is not { Moving: true } and not { Transferring: true })
                End("请等待登录或换区完成。");
            else Status = "正在换区，等待原行程继续。";
            return;
        }
        if (character != player.ContentId || world != player.CurrentWorld.RowId)
        { End("服务器已变化。"); return; }
        if (client.IsPvP || flags[ConditionFlag.InCombat] || flags[ConditionFlag.Unconscious] ||
            flags[ConditionFlag.BoundByDuty] || flags[ConditionFlag.BoundByDuty56] || flags[ConditionFlag.BoundByDuty95] ||
            flags[ConditionFlag.Crafting] || flags[ConditionFlag.Gathering] || flags[ConditionFlag.TradeOpen] && departure == null)
        { End("处于战斗、副本或其他受限状态。"); return; }
        // During a loading screen the marker can be temporarily unavailable. Recheck
        // once the player and world have settled, before touching any departure UI.
        if (map != 0 && !OriginalFlag())
        { cancel = true; End("原旗标已变更，已停止前往。"); return; }
        if (connection is { } relay)
        {
            PollConnection(relay, local.Position, now);
            return;
        }
        if (dismount != null)
        {
            if (!OriginalFlag() || CurrentMap() != TargetMap ||
                territory != client.TerritoryType || !FlagRoute.Within(target, local.Position, dismountRadius))
            { End("已离开旗标，不执行下马。"); return; }
            var state = dismount.Dismount(now);
            if (state == Wayfinder.TravelState.Waiting && now < dismountUntil)
            { Status = dismount.Status; return; }
            reached = true;
            End(state == Wayfinder.TravelState.Arrived ? "已抵达旗标并下马。" : "已抵达旗标，未确认下马。");
            return;
        }
        if (pathfinder.Active)
        {
            if (!OriginalFlag()) { End("旗标已变化。"); return; }
            if (prefs.Current.FlagFare == FlagRoute.FreeOnly)
            {
                End("费用设置变化，等待核对落点。");
                return;
            }
            var result = pathfinder.Poll();
            if (result == PathfinderResult.Running) return;
            if (result == PathfinderResult.Interrupted) { End("其他导航接管，等待重新核对。"); return; }
            if (TargetMap == CurrentMap() && Arrived(territory, client.TerritoryType, target, local.Position))
            { Arrive(); return; }
            // A late transfer may still have been accepted. Recheck after zoning,
            // casting and the UI have settled, never inside the Finished callback.
            retryPathfinder = now + 30_000;
#if JOURNAL
            JourneyJournal.Note("探路者旗标行程未抵达", "复核落点后切换快雀", true, source: "TanLuZhe");
#endif
            End("探路者未抵达，改用快雀。");
            return;
        }
        if (departure != null && pathfinder.Busy) { Status = "等待探路者释放移动控制。"; return; }
        if (departure is { } sweep && navigation.WorldVisit is { } travel)
        {
            var result = travel.PrepareFlag(sweep, now);
            if (result == DepartureStep.Waiting) { Status = sweep.Status; return; }
            if (result != DepartureStep.Ready) { End(sweep.Status); return; }
#if JOURNAL
            JourneyJournal.Note("旗标出发菜单复核通过");
#endif
            departure = null;
        }
        if (sparrow != null)
        {
            if (ModeIssue(mode, client.TerritoryType == territory && CurrentMap() == TargetMap, flags[ConditionFlag.Diving],
                flags[ConditionFlag.Mounted], prefs.Current.FlagFlight) is { } issue)
            { EndRoute(issue); return; }
            if (!OriginalFlag() || client.TerritoryType == territory && CurrentMap() != TargetMap ||
                flags[ConditionFlag.RidingPillion] || flags[ConditionFlag.OperatingSiegeMachine] ||
                flags[ConditionFlag.WatchingCutscene] || flags[ConditionFlag.WatchingCutscene78] ||
                flags[ConditionFlag.OccupiedInQuestEvent] || flags[ConditionFlag.OccupiedInEvent])
            { EndRoute("旗标、地图层级或角色状态已变化。"); return; }
            // A cross-zone path may already be driving its last walking leg. Release
            // only our own ticket, then select the local network or flight on the new map.
            if (mode == FlagMode.Auto && sparrow.EnteredDestination(client.TerritoryType) &&
                !flags[ConditionFlag.Casting] && !flags[ConditionFlag.Occupied] && !crystals.ConfirmPending)
            {
                sparrow.Release();
                sparrow = null;
                flagRide = null;
                ContinueFlag("已到达目标区域，重新核对本区路线。");
                return;
            }
            var result = sparrow.Poll(now, client.TerritoryType, flags[ConditionFlag.Casting] ||
                flags[ConditionFlag.Casting87] || flags[ConditionFlag.Occupied], prefs.Current.FlagFare,
                flags[ConditionFlag.Swimming], flagRide);
            Status = sparrow.Status;
            if (result == SparrowTravel.Result.Unavailable)
            {
                if (mode != FlagMode.Auto) { EndRoute(Status); return; }
                sparrow = null;
                sparrowFailed = true;
#if JOURNAL
                JourneyJournal.Note("SPARROW 暂无合适的旗标路线", "核对备用路线");
#endif
                flagRide = null;
                Launch(local.Position);
                return;
            }
            if (result == SparrowTravel.Result.Teleported)
            {
                nativeTeleport = new(now, client.TerritoryType, visitInputs);
                chat.Print($"[机灵] {Status}");
            }
            if (result == SparrowTravel.Result.Stopped)
            {
                if (flags[ConditionFlag.InFlight] || flagRide?.Flying == true)
                {
                    cancel = true;
                    End("未核实安全落点，已停止导航，请手动着陆。");
                    return;
                }
                sparrowFailed = sparrow.RouteFailed;
                EndRoute(Status);
            }
            else if (result == SparrowTravel.Result.SafeStop)
            {
                // An alternate landing is terminal but never an exact arrival. Do not
                // retry, switch engines or auto-dismount on behalf of an imprecise stop.
                cancel = true;
                var grounded = !flags[ConditionFlag.InFlight] && !flags[ConditionFlag.Jumping] &&
                    !flags[ConditionFlag.Diving] && !flags[ConditionFlag.Swimming] && flagRide?.Flying != true;
                if (!SafeStop(CurrentMap() == TargetMap, grounded, territory, client.TerritoryType, target, local.Position))
                { End("未核实旗标附近的安全落点，已停止。"); return; }
                var distance = Vector2.Distance(target, new(local.Position.X, local.Position.Z));
                End($"未能抵达旗标，已停在附近安全点，距旗标 {distance:F2} 米。");
            }
            else if (result == SparrowTravel.Result.Arrived)
            {
                var radius = sparrow.ArrivalRadius;
                if (CurrentMap() == TargetMap && territory == client.TerritoryType &&
                    FlagRoute.Within(target, local.Position, radius)) Arrive(radius);
                else
                {
                    sparrowFailed = true;
                    EndRoute("未在旗标范围或目标图层内。");
                }
            }
            return;
        }
        if (transfer is { } waiting)
        {
            if (client.TerritoryType == waiting.Origin) return;
            if (client.TerritoryType != territory || CurrentMap() != TargetMap || !OriginalFlag())
            { End("换区后旗标或地图层级已变化，未继续。"); return; }
            if (flags[ConditionFlag.Casting] || flags[ConditionFlag.Occupied] || crystals.ConfirmPending) return;
#if JOURNAL
            JourneyJournal.Note("旗标传送落点已核实", "继续地面路线");
#endif
            transfer = null;
            deadline = now + 900_000;
            ground = new(navigation, null, target);
        }
        if (ground != null)
        {
            if (territory != client.TerritoryType || TargetMap != CurrentMap() ||
                flags[ConditionFlag.InFlight] || flags[ConditionFlag.Diving] || flags[ConditionFlag.Casting] || flags[ConditionFlag.OccupiedInEvent] ||
                flags[ConditionFlag.WatchingCutscene] || !OriginalFlag())
            { End("旗标、区域或角色状态已变化。"); return; }
            if (Arrived(territory, client.TerritoryType, target, local.Position) && ground.OnFlagFloor(local.Position))
            { Arrive(); return; }
            var result = ground.Poll(now, local.Position);
            if (result == GroundState.Stopped) End(ground.Status);
            else if (result == GroundState.UseRealm)
            {
                ground.Release();
                ground = null;
                Launch(local.Position, groundChecked: true);
            }
            else Status = ground.Status;
            return;
        }
        if (route == null) { Launch(local.Position); return; }
        if (!route.IsCompleted)
        {
            var state = navigation.Poll();
            if (!SameProvider() || !mine.InvokeFunc())
            {
                if (!route.IsCompleted) Finish("导航已切换或原行程已结束，未请求停止。");
                return;
            }
            if (state.Pathfinder.Yield || state.Navex.Yield || state.Vnav.Yield || state.Sparrow.Yield) { End("其他导航接管。"); return; }
            var stage = territory == client.TerritoryType ? "正在前往旗标" : "正在跨区前往旗标";
            Status = $"{stage} · {FlagRoute.FareName(fare)}";
            return;
        }
#if JOURNAL
        JourneyJournal.Note("MTR 旗标回执", route.IsCompletedSuccessfully ? "核对落点" :
            route.IsCanceled ? "已取消" : "未完成", !route.IsCompletedSuccessfully);
#endif
        if (!route.IsCompletedSuccessfully)
        {
            if (route.Exception is { } fault)
            {
                var code = fault.GetBaseException().Data["MappingTheRealm.Code"] as string;
                log.Warning("[前往旗标] MTR 行程失败 {Code} {Reason}", code ?? "未知", DiagnosticPrivacy.Error(fault));
            }
            End(route.IsCanceled ? "MTR 行程已取消。" :
                fare == FlagRoute.FreeOnly ? "未能按「不许付款」抵达旗标，未改用付费路线。" :
                "MTR 未能完成行程，请核对路线和交通条件。未重试。");
            return;
        }
        var pos = local.Position;
        log.Information("[前往旗标] 路线完成，实际区域 {Territory}，平面距离 {Distance:F1} 米。",
            client.TerritoryType, Vector2.Distance(target, new(pos.X, pos.Z)));
        if (Arrived(territory, client.TerritoryType, target, pos) && CurrentMap() == TargetMap) Arrive();
        else End("未抵达旗标范围或目标图层。");
    }

    private static unsafe uint CurrentMap()
    {
        var agent = AgentMap.Instance();
        return agent == null ? 0u : agent->CurrentMapId;
    }

    // Take the current setting, not a saved (possibly stale) profile. A user
    // selecting a particular mount still gets MTR's mount-aware travel.
    private static bool PreferWalking(Assembly provider, int mount, float distance)
    {
        if (distance <= 35f) return true;
        try
        {
            var kind = provider.GetType("MappingTheRealm.Navigation.Settings.WorldTravelSettings");
            var model = provider.GetType("MappingTheRealm.Navigation.Settings.WorldTravelConfig")
                ?.GetProperty("Settings")?.GetValue(null);
            if (model == null || kind == null || model.GetType() != kind) return false;
            return mount == FlagRoute.Inherit && kind.GetField("UseMount")?.GetValue(model) is false ||
                kind.GetField("MinMountDistance")?.GetValue(model) is uint minimum && distance < minimum;
        }
        catch (Exception) { return false; }
    }

    private unsafe bool OriginalFlag()
    {
        var agent = AgentMap.Instance();
        if (agent == null || agent->FlagMarkerCount == 0) return false;
        var pin = agent->FlagMapMarkers[0];
        return pin.TerritoryId == territory && pin.MapId == map && target == new Vector2(pin.XFloat, pin.YFloat);
    }

    private unsafe void Launch(Vector3 position, bool groundChecked = false)
    {
        if (flags[ConditionFlag.Occupied] || flags[ConditionFlag.OccupiedInEvent] ||
            flags[ConditionFlag.OccupiedInQuestEvent] || flags[ConditionFlag.OccupiedInCutSceneEvent] ||
            flags[ConditionFlag.WatchingCutscene] || flags[ConditionFlag.WatchingCutscene78] ||
            flags[ConditionFlag.Casting] || flags[ConditionFlag.Casting87] || flags[ConditionFlag.Mounting] ||
            flags[ConditionFlag.Mounting71] || flags[ConditionFlag.MountOrOrnamentTransition] ||
            flags[ConditionFlag.RidingPillion] || flags[ConditionFlag.OperatingSiegeMachine])
        { End("请先结束当前读条、过场或交互。"); return; }
        var agent = AgentMap.Instance();
        if (agent == null || agent->FlagMarkerCount == 0) { EndRoute("请先在地图上插旗。"); return; }
        var pin = agent->FlagMapMarkers[0];
        if (!Valid(pin.TerritoryId, pin.MapId, pin.XFloat, pin.YFloat)) { EndRoute("旗标无效，请重新插旗。"); return; }
        territory = pin.TerritoryId;
        map = pin.MapId;
        target = new(pin.XFloat, pin.YFloat);
        var sameZone = territory == client.TerritoryType;
        var sameMap = sameZone && TargetMap == CurrentMap();
        var mounted = flags[ConditionFlag.Mounted];
        if (ModeIssue(mode, sameMap, flags[ConditionFlag.Diving], mounted, prefs.Current.FlagFlight) is { } issue)
        { EndRoute(issue); return; }
        if (data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory) is not { } zone)
        { EndRoute("无法核对旗标所在区域，请重新插旗。"); return; }
        if (FlagRoute.NeedsWard(sameZone, zone.TerritoryIntendedUse.RowId))
        { End("住宅区旗标没有小区编号，请先进入目标小区。"); return; }
        // Direct tickets resolve altitude or water depth even at the same X/Z.
        if (mode == FlagMode.Auto && sameMap && !flags[ConditionFlag.InFlight] && Arrived(territory, client.TerritoryType, target, position))
        { Arrive(); return; }
        var snapshot = navigation.Poll(true);
        if (snapshot.Yield) { End("其他导航正在工作或状态不明，未接管。"); return; }
        var realm = navigation.VisitProvider;
        var compatible = realm != null && pathGate.Handler is { } gate && FlagRoute.Accepts(realm, gate.Method) &&
            pathGate.Matches(realm) && mineGate.Matches(realm) && stopGate.Matches(realm) &&
            mineGate.Handler is Func<bool> && stopGate.Handler is Func<Task>;
        var distance = Vector2.Distance(target, new(position.X, position.Z));
#if JOURNAL
        JourneyJournal.Note("旗标已核实", sameZone ? $"本区水平距离 {distance:F0} 米" : "跨区");
#endif
        var now = Environment.TickCount64;
        if (!groundChecked && !sparrowFailed && navigation.SparrowProvider != null &&
            TryConnection(position, zone.TerritoryIntendedUse.RowId == 13, zone.Map.RowId == map, now)) return;
        if (sameZone && !sameMap && zone.TerritoryIntendedUse.RowId == 13)
        { cancel = true; End("无法核实前往目标分区的小水晶，未尝试直接穿越分区。"); return; }
        // Pathfinder cannot enforce a per-trip fare or a walk-only continuation.
        var allowPathfinder = mode == FlagMode.Auto && !TeleportIssued && now >= retryPathfinder &&
            prefs.Current.FlagFare != FlagRoute.FreeOnly;
        // Offer one fallback after a failed ticket. A busy engine is handled by
        // the snapshot above, before consuming this attempt.
        var fallback = sparrowFailed;
        sparrowFailed = false;
        if (fallback && ++failedTickets > 2)
        { cancel = true; End("连续未能完成旗标路线，已停止重试。"); return; }
        var surface = !flags[ConditionFlag.InFlight] && !flags[ConditionFlag.Diving];
        if (!groundChecked && !fallback && (sameMap || !sameZone && surface && zone.Map.RowId == map) &&
            navigation.Travel.Plan(crystals, client.TerritoryType, territory, FlagRoute.Center(target),
                FlagRoute.Radius, prefs.Current.FlagFare, "旗标", flag: true,
                canTeleport: mode == FlagMode.Auto && !mounted && !TeleportIssued, mode: mode) is { } plan)
        {
            sparrow = plan;
#if JOURNAL
            JourneyJournal.Note("旗标选路", mode switch
            {
                FlagMode.Dive => "SPARROW 同区潜水",
                FlagMode.Fly => "SPARROW 同区飞行",
                _ => sameZone ? "SPARROW 同区" : "SPARROW 跨区",
            });
#endif
            flagRide = mode == FlagMode.Dive ? null : new(this);
            visitInputs = prefs.ManualActions?.VisitInputs ?? default;
            character = player.ContentId;
            world = player.CurrentWorld.RowId;
            deadline = Environment.TickCount64 + 900_000;
            Status = plan.Status;
            return;
        }
        if (mode != FlagMode.Auto)
        { EndRoute("SPARROW 同区路线不可用，请检查快雀版本和外部控制设置。"); return; }
        if (!groundChecked && allowPathfinder)
        {
            var result = sameZone && zone.TerritoryIntendedUse.RowId == 13
                ? pathfinder.GoToPoint(territory, target) : pathfinder.GoToFlag();
            if (result == PathfinderResult.Running)
            {
                deadline = now + 900_000;
                Status = "探路者正在前往旗标，再按一次可停止。";
#if JOURNAL
                JourneyJournal.Note("旗标选路", fallback ? "SPARROW 未抵达，改用探路者" : "SPARROW 不可用，改用探路者", source: "TanLuZhe");
#endif
                return;
            }
            if (result is PathfinderResult.Busy or PathfinderResult.Interrupted)
            { End("其他导航接管，等待重新核对。"); return; }
            if (result == PathfinderResult.Failed)
            {
                retryPathfinder = now + 30_000;
                Status = "探路者未接收旗标，准备重新选路。";
#if JOURNAL
                JourneyJournal.Note("旗标选路", "探路者未接收，重新选路", source: "TanLuZhe");
#endif
                return;
            }
        }
        var ride = zone.Mount && compatible && !PreferWalking(realm!, prefs.Current.FlagMount, distance);
        if (!groundChecked && sameZone && TargetMap == CurrentMap() && surface && (!mounted || !compatible) &&
            snapshot.LocalTravel(distance, compatible, ride) != NavigationEngine.Realm &&
            (snapshot.CanSubmit(NavigationEngine.Navex) || snapshot.CanSubmit(NavigationEngine.Vnav) ||
             snapshot.WaitForGround(false, false)))
        {
            character = player.ContentId;
            world = player.CurrentWorld.RowId;
            deadline = Environment.TickCount64 + 900_000;
            ground = new(navigation, null, target);
            Status = "核对旗标地面位置。";
#if JOURNAL
            JourneyJournal.Note("旗标选路", "本地地面导航");
#endif
            return;
        }
        if (!sameZone && !TeleportIssued && realm == null && surface && !mounted && zone.Map.RowId == map &&
            snapshot.Select(NavigationMode.PreferRealm) is NavigationEngine.Navex or NavigationEngine.Vnav)
        {
            fare = prefs.Current.FlagFare;
            var direct = FlagRoute.Direct(crystals.Read(), territory, target, fare);
            if (direct == null) { End("没有符合费用设置的直达大水晶或可用的跨区步行路线。"); return; }
            character = player.ContentId;
            world = player.CurrentWorld.RowId;
#if JOURNAL
            JourneyJournal.Note("请求旗标直达水晶", $"报价 {direct.Cost} 金币");
#endif
            visitInputs = prefs.ManualActions?.VisitInputs ?? default;
            if (!crystals.TryTeleport(direct, fare == FlagRoute.FreeOnly ? 0 : direct.Cost, out var reason))
            { End(reason); return; }
            transfer = direct;
            nativeTeleport = new(now, direct.Origin, visitInputs);
#if JOURNAL
            JourneyJournal.Note("旗标传送已受理", "等待游戏落点");
#endif
            deadline = Environment.TickCount64 + 90_000;
            Status = reason;
            chat.Print($"[机灵] {reason}");
            return;
        }
        if (realm == null && navigation.SparrowProvider != null)
        { if (fallback) cancel = true; End("SPARROW 未找到可用路线，请检查旗标地图层级、跨区出口和传送设置。跨区传送前请先下马。"); return; }
        if (PluginNotice.Missing(pi, PluginNeed.Travel) is { } notice) { End(notice); return; }
        provider = navigation.VisitProvider;
        if (provider == null || pathGate.Handler is not { } endpoint || !FlagRoute.Accepts(provider, endpoint.Method))
        { End("MappingTheRealm 的坐骑和费用接口未就绪，请检查版本及加载状态。未发起行程。"); return; }
        submittedEndpoint = new(endpoint);
        var config = prefs.Current;
        fare = config.FlagFare;
        var preferred = config.FlagMount;
        var mount = FlagRoute.ResolveMount(preferred, preferred > 0 && Unlocked((uint)preferred) &&
            data.GetExcelSheet<Lumina.Excel.Sheets.Mount>().GetRowOrDefault((uint)preferred) != null);
        var options = FlagRoute.Options(fare, mount, sameZone);
        if (!SameProvider()) { End("前往旗标需要兼容的 MappingTheRealm。"); return; }
        var mayTeleport = FlagRoute.ConfigureTeleport(options, TeleportIssued);
        character = player.ContentId;
        world = player.CurrentWorld.RowId;
#if JOURNAL
        JourneyJournal.Note("请求 MTR 旗标路线", $"费用策略 {fare}，允许传送 {mayTeleport}");
#endif
        route = path.InvokeFunc(territory, FlagRoute.Center(target), FlagRoute.Radius, false, options);
        Observe(route);
#if JOURNAL
        JourneyJournal.Note("已发出 MTR 旗标路线", "等待回执");
#endif
        deadline = Environment.TickCount64 + 900_000;
        var mountNotice = preferred == mount ? "" : "指定坐骑不可用，本次随机。";
        var charge = fare == FlagRoute.FreeOnly ? "" : "可能消耗金币。";
        Status = $"前往旗标 · {FlagRoute.FareName(fare)}。{mountNotice}{charge}手动移动或再次点击可停止。";
        log.Information("[前往旗标] 已提交一次 MTR 行程，区域 {From} → {To}，地图 {Map}，费用 {Fare}，坐骑 {Mount}。",
            client.TerritoryType, territory, map, FlagRoute.FareName(fare), mount);
        chat.Print($"[机灵] {Status}");
    }

    // The channel survives a reload. Only the exact binding which accepted this route may be stopped.
    private bool SameProvider() => submittedEndpoint != null && submittedEndpoint.TryGetTarget(out var endpoint) &&
        ReferenceEquals(endpoint, pathGate.Handler) && provider != null && provider == navigation.VisitProvider &&
        pi.GetPlugin(provider) is { IsLoaded: true, InternalName: "MappingTheRealm" } &&
        pathGate.Matches(provider) && mineGate.Matches(provider) && stopGate.Matches(provider) &&
        mineGate.Handler is Func<bool> && stopGate.Handler is Func<Task>;

    private static void Observe(Task task) => _ = task.ContinueWith(static t => _ = t.Exception,
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private void Arrive(float radius = FlagRoute.Radius)
    {
        if (flags[ConditionFlag.InFlight] || flagRide?.Flying == true)
        { cancel = true; End("未确认安全降落，请手动着陆。"); return; }
        if (prefs.Current.FlagDismount && flags[ConditionFlag.Mounted] &&
            !flags[ConditionFlag.InFlight] && !flags[ConditionFlag.Diving] && !flags[ConditionFlag.Swimming])
        {
            sparrow?.Release();
            sparrow = null;
            ground?.Release();
            ground = null;
            dismount = new(flags, objects, client, data);
            dismountRadius = radius;
            dismountUntil = Environment.TickCount64 + 6000;
            Status = "已抵达旗标，正在确认下马。";
            return;
        }
        reached = true;
        End("已抵达旗标附近。");
    }

    // A failed direct request must not fall back or keep retrying a refused ticket.
    // Manual pauses still use End and retain the original travel mode.
    private void EndRoute(string reason)
    {
        if (mode != FlagMode.Auto) cancel = true;
        End(reason);
    }

    private void End(string reason)
    {
#if JOURNAL
        TrackDelay(reason);
#endif
        if (connection is { Sent: true }) landing = territory;
        if (connection is { Sent: false }) networkTried = false;
        ClearConnection();
        pathfinder.Stop();
        if (sparrow is { Transferring: true }) landing = sparrow.PendingTerritory;
        else if (transfer is { } quote) landing = quote.Territory;
        if (sparrow != null)
        {
            try { sparrow.Release(); }
            catch (Exception ex) { log.Warning("[前往旗标] SPARROW 路线释放失败 {Reason}", DiagnosticPrivacy.Error(ex)); }
            sparrow = null;
        }
        if (ground != null)
        {
            try { ground.Release(); }
            catch (Exception ex) { log.Warning("[前往旗标] 地面导航释放失败 {Reason}", DiagnosticPrivacy.Error(ex)); }
            ground = null;
        }
        if (route is { IsCompleted: false } && stopping == null)
        {
            try
            {
                var same = SameProvider();
                var owned = same && mine.InvokeFunc();
                if (CanCancel(!route.IsCompleted, same, owned))
                {
                    stopping = stop.InvokeFunc();
#if JOURNAL
                    JourneyJournal.Note("已请求撤销 MTR 旗标路线", "等待回执");
#endif
                    Observe(stopping);
                    deadline = Environment.TickCount64 + 10_000;
                    Status = "正在停止前往旗标。";
                    log.Information("[前往旗标] 已请求停止所属行程，原因 {Reason}", reason);
                    if (!disposed) return;
                }
                else log.Information("[前往旗标] 原行程不再归属当前实例，未调用停止。");
            }
            catch (Exception ex)
            {
                log.Warning("[前往旗标] 停止请求失败 {Reason}", DiagnosticPrivacy.Error(ex));
                reason = "停止请求失败，请检查 MTR 行程。";
            }
        }
        Finish(reason);
    }

    private void Finish(string reason)
    {
        Busy = !cancel && !reached && !disposed && character != 0 && world != 0;
#if JOURNAL
        if (journalStarted)
        {
            if (stopping != null)
                JourneyJournal.Note("旗标外部停止回执", stopping.IsCompletedSuccessfully ? "已返回" : "未确认",
                    !stopping.IsCompletedSuccessfully);
            if (Busy) TrackDelay(reason);
            else
            {
                JourneyJournal.End(disposed ? "卸载结束旗标行程" : cancel ? "已停止旗标行程" :
                    reached ? "已抵达旗标" : "旗标行程未启动", "", !disposed && !cancel && !reached);
                journalStarted = false;
            }
        }
#endif
        departure = null;
        cancel = false;
        flagRide = null;
        route = stopping = null;
        transfer = null;
        if (!Busy) nativeTeleport = default;
        provider = null;
        submittedEndpoint = null;
        next = 0;
        if (Busy)
        {
            recovery.Defer(Environment.TickCount64, landing);
            landing = 0;
            Status = $"保留旗标目标，等待恢复（{reason.Split(['，', '。'], 2)[0]}）。";
            return;
        }
        recovery.Clear();
        Status = reason;
        log.Information("[前往旗标] {Reason}", reason);
        if (!disposed) chat.Print($"[机灵] {reason}");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        framework.Update -= Tick;
        if (Registered) commands.RemoveHandler(Command);
        if (Busy) End("插件卸载，结束前往旗标。");
        pathfinder.Dispose();
    }
}
