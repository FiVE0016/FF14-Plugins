using System.Reflection;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;

namespace LocalToolkit;

internal sealed partial class NavigationManager
{
    internal QuickWorldVisit? WorldVisit { get; set; }
    internal Assembly? VisitProvider => realmConflict ? null : realmPlugin;
    internal string? VisitNotice(bool panel = false) => panel
        ? PluginNotice.PanelMissing(pi, PluginNeed.Travel) : PluginNotice.Missing(pi, PluginNeed.Travel);
}

internal sealed partial class QuickWorldVisit : IDisposable
{
    private const string Command = "/agworld";
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPlayerState player;
    private readonly IObjectTable objects;
    private readonly ICondition flags;
    private readonly IChatGui chat;
    private readonly ICommandManager commands;
    private readonly IPluginLog log;
    private readonly ToolboxPreferences prefs;
    private readonly NavigationManager navigation;
    private readonly IGameGui gui;
    private readonly WorldVisitMenu menu;
    private readonly VisitWorld[] worlds;
    private readonly ICallGateSubscriber<uint, uint, float, Dictionary<string,object>, Task> path;
    private readonly ICallGateSubscriber<bool> mine;
    private readonly ICallGateSubscriber<Task> stop;
    private readonly ICallGateSubscriber<string> routeStatus;
    private readonly NavigationChannel pathGate, mineGate, stopGate, statusGate;
    private readonly bool registered;
    private bool disposed, atHub, started, submitted;
    private uint source;
    private ulong character;
    private (uint Id, uint Territory) hub;
    private VisitWorld target;
    private Task? route;
    private readonly IPartyList party;
    private GroundLeg? ground;
    private SparrowTravel.Journey? sparrow;
    private readonly Wayfinder.AetheryteTravel crystals;
    private Wayfinder.AetheryteQuote? transfer;
    private Assembly? provider;
    private long next, deadline, stable, requested;
    private VisitInputStamp visitInputs;
    private NativeTeleportReceipt nativeTeleport;
    private string lastTrace = "";
    private string status = "";
    internal bool Active => target.Id != 0 || journey != Trip.None;
    private readonly TravelRecovery recovery = new();
    internal bool Registered => registered;

    internal QuickWorldVisit(IDalamudPluginInterface pi, NavigationManager navigation, IFramework framework,
        ICommandManager commands, IChatGui chat, ToolboxPreferences prefs, ICondition flags, IClientState client,
        IPlayerState player, IObjectTable objects, IDataManager data, IGameGui gui, ISeStringEvaluator evaluator, IPluginLog log,
        IPartyList party)
    {
        this.navigation = navigation;
        this.framework = framework;
        this.commands = commands;
        this.chat = chat;
        this.prefs = prefs;
        this.flags = flags;
        this.client = client;
        this.player = player;
        this.objects = objects;
        this.gui = gui;
        this.data = data;
        toDesk = pi.GetIpcSubscriber<uint, Vector3, float, bool, Dictionary<string, object>, Task>("MappingTheRealm.PathToArea");
        deskGate = new(toDesk);
        this.party = party;
        crystals = new(data, objects, client, flags, gui);
        this.log = log;
        worlds = WorldVisitCatalog.Build(data.GetExcelSheet<World>());
        menu = new(gui, objects, player, client, flags, data, evaluator, worlds.Select(w => w.Name).ToHashSet(StringComparer.Ordinal));
        wardMenu = new(gui, objects, player, client, flags, data, evaluator);
        housingNetwork = new(gui, objects, player, client, flags, data, detail =>
        {
            if (prefs.Current.WorldVisitDiagnostics) log.Information("[住宅小水晶] {Detail}", detail);
        });
        path = pi.GetIpcSubscriber<uint, uint, float, Dictionary<string, object>, Task>("MappingTheRealm.PathToInteractableById");
        mine = pi.GetIpcSubscriber<bool>("MappingTheRealm.IsPathingForCaller");
        stop = pi.GetIpcSubscriber<Task>("MappingTheRealm.StopAsync");
        routeStatus = pi.GetIpcSubscriber<string>("MappingTheRealm.GetNavigationStatus");
        statusGate = new(routeStatus);
        pathGate = new(path);
        mineGate = new(mine);
        stopGate = new(stop);
        pathfinder = new(pi);
        registered = commands.AddHandler(Command, new CommandInfo(Handle)
        {
            AllowedInMacros = true, HelpMessage = "打开轨道转移的跨服页。输入服务器全名、home 回原服、stop 停止。"
        });
        travelRegistered = commands.AddHandler(TravelCommand, new CommandInfo(HandleTravel)
        {
            AllowedInMacros = true, HelpMessage = "轨道转移。house 服务器 主城 区号 房号，inn 回旅馆，tp 水晶名或编号，world 服务器名，home 回原服，flag 前往旗标，stop 停止。"
        });
        framework.Update += Tick;
        if (prefs.Current.WorldVisitDiagnostics)
            log.Information("[快速跨服] 国服候选 {Count}，/agworld 已注册 {Active}。仅按用户指令启动。", worlds.Length, registered);
    }

    private void Handle(string _, string text)
    {
        if (disposed) return;
        var value = text.Trim();
        if (value.Length == 0) { page = Page.World; commands.ProcessCommand("/windowfix world"); return; }
        if (value.Equals("stop", StringComparison.OrdinalIgnoreCase)) { Cancel(); return; }
        Request(value);
    }

#if JOURNAL
    private bool journalStarted, journalStopping;
    private void TrackVisit(string action)
    {
        // The housing command may first visit another world. World arrival,
        // landing checks and recovery all belong to the original request.
        if (journalStarted) return;
        JourneyJournal.Begin(action);
        journalStarted = true;
    }
#endif

    private void Request(string value)
    {
        if (disposed) return;
        if (navigation.Flag?.Busy == true) { chat.Print("[机灵] 请先停止前往旗标，再发起跨服。"); return; }
        if (Active) { chat.Print("[机灵] 已有旅行正在进行，请先停止。"); return; }
#if JOURNAL
        TrackVisit("跨服旅行");
#endif
        if (!client.IsLoggedIn || player.ContentId == 0) { End("等待角色登录。"); return; }
        var destination = WorldVisitCatalog.Resolve(worlds, value, player.HomeWorld.RowId);
        if (destination.Id == 0) { End("没有匹配的国服服务器，请输入全名。"); return; }
        source = player.CurrentWorld.RowId;
        if (source == destination.Id) { End($"已经在{destination.Name}。"); return; }
        if (source == 0 || !worlds.Any(w => w.Id == source)) { End("无法核实当前服务器。"); return; }
        character = player.ContentId;
        target = destination;
        hub = WorldVisitCatalog.Hub(prefs.Current.WorldVisitHub, client.TerritoryType);
#if JOURNAL
        JourneyJournal.Note("跨服目标已核实", "准备出发");
#endif
        visitInputs = prefs.ManualActions?.VisitInputs ?? default;
        requested = Environment.TickCount64;
        departure = new(requested);
        deadline = requested + 480_000;
        stable = next = 0;
        Stage($"准备前往{destination.Label}，正在核对路线。");
    }

    private void Stage(string text)
    {
        if (text == status) return;
        status = text;
        if (prefs.Current.WorldVisitDiagnostics)
            log.Information("[快速跨服] {Source} → {Destination}，{Detail}", source, target.Id, text);
    }

    private static readonly InputId[] movement = [InputId.MOVE_FORE, InputId.MOVE_BACK, InputId.MOVE_LEFT,
        InputId.MOVE_RIGHT, InputId.MOVE_STRIFE_L, InputId.MOVE_STRIFE_R, InputId.MOVE_AND_STEER,
        InputId.AUTORUN_KEY, InputId.AUTORUN_PAD, InputId.ESC, InputId.PAD_CANCEL, InputId.JUMP];

#if JOURNAL
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    private static long journalUiUntil;
    private static readonly ShortcutBinding journalW = new('W'), journalA = new('A'), journalS = new('S'), journalD = new('D');

    // ImGui access is restricted to Draw. Missing/stale UI observations are
    // not evidence of movement. No text, key or binding enters the journal.
    internal static void CaptureJournalUi()
    {
        Volatile.Write(ref journalUiUntil, JourneyJournal.Enabled &&
            !Dalamud.Bindings.ImGui.ImGui.GetIO().WantTextInput &&
            !Dalamud.Bindings.ImGui.ImGui.GetIO().WantCaptureKeyboard ? Environment.TickCount64 + 200 : 0);
    }

    private static unsafe UIInputData* JournalInput()
    {
        if (!JourneyJournal.Enabled || Environment.TickCount64 >= Volatile.Read(ref journalUiUntil))
            return null;
        var game = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        if (game == null || game->WindowInactive || game->GameWindow == null || game->GameWindow->WindowHandle == 0 ||
            game->GameWindow->WindowHandle != GetForegroundWindow()) return null;
        var ui = RaptureAtkModule.Instance();
        if (ui == null || FFXIVClientStructs.FFXIV.Component.GUI.AtkModule.MemberFunctionPointers.IsTextInputActive == null ||
            ui->IsTextInputActive()) return null;
        var input = UIInputData.Instance();
        return input == null || input->Keybinds == null || InputData.MemberFunctionPointers.GetKeybind == null ? null : input;
    }

    internal static unsafe JumpEvidence.Result JumpPress(IGamepadState pad, ref JumpEvidence evidence)
    {
        try { return JumpObservation.Sample(ref evidence, JournalInput(), pad); }
        catch { evidence.Block(); return JumpEvidence.Result.None; }
    }

    internal static string MovementSource() => ReadMovement().Keys!=0 ? "玩家输入" : "来源未明";

    internal static unsafe (int Game,int Keys,bool Run) ReadMovement()
    {
        try
        {
            var input = JournalInput();
            if (input == null || InputData.MemberFunctionPointers.IsInputIdDownIgnoreGamepadModifier == null)
                return (-1,0,false);
            int seen=0,keys=0;
            // Store only semantic movement directions, never text or key codes.
            foreach (var direction in movement)
            {
                int bit=direction switch
                {
                    InputId.MOVE_FORE=>1, InputId.MOVE_BACK=>2, InputId.MOVE_LEFT=>4,
                    InputId.MOVE_RIGHT=>8, InputId.MOVE_STRIFE_L=>16, InputId.MOVE_STRIFE_R=>32, _=>0
                };
                if (bit==0 || !input->IsInputIdDownIgnoreGamepadModifier(direction)) continue;
                seen|=bit;
                var binding=input->GetKeybind(direction);
                if (binding == null) continue;
                foreach (var key in binding->KeySettings)
                {
                    var physical = key.Key switch
                    {
                        SeVirtualKey.W => journalW, SeVirtualKey.A => journalA,
                        SeVirtualKey.S => journalS, SeVirtualKey.D => journalD, _ => null
                    };
                    if (physical != null && input->IsKeyDown(key.Key) && ShortcutKeys.HeldAtStartup(physical))
                        keys|=bit;
                }
            }
            const MouseButtonFlags both=MouseButtonFlags.LBUTTON|MouseButtonFlags.RBUTTON;
            if((input->CursorInputs.MouseButtonHeldFlags&both)==both) seen|=64;
            ref var pad=ref input->GamepadInputs;
            if(pad.LeftStickLeft>.15f || pad.LeftStickRight>.15f || pad.LeftStickUp>.15f || pad.LeftStickDown>.15f) seen|=128;
            return (seen,keys,FFXIVClientStructs.FFXIV.Client.Game.Control.InputManager.IsAutoRunning());
        }
        catch { return (-1,0,false); }
    }

    // Game-side movement also includes auto-run and synthetic directions.
    internal static string InputCategory(string reason) =>
        reason.Contains("未能核实输入") ? "无法核实输入状态" :
        reason.Contains("移动或取消") ? "游戏收到移动或取消输入" :
        reason.Contains("自动跑步") ? "移动信号或自动跑步" :
        reason.Contains("点击或确认") ? "游戏收到点击或确认" :
        reason.Contains("传送") ? "传送归属待核实" : "其他动作输入";
#endif

    internal static unsafe string? Manual(bool loading, bool confirming = false)
    {
        var input = UIInputData.Instance();
        if (input == null) return loading ? null : "未能核实输入状态";
        foreach (var key in movement) if (input->IsInputIdDownIgnoreGamepadModifier(key)) return $"移动或取消键 {key}";
        const MouseButtonFlags both = MouseButtonFlags.LBUTTON | MouseButtonFlags.RBUTTON;
        if (confirming &&
            ((input->CursorInputs.MouseButtonHeldFlags & both) != 0 ||
            input->IsInputIdDownIgnoreGamepadModifier(InputId.PAD_OK))) return "手动点击或确认";
        ref var pad = ref input->GamepadInputs;
        return (input->CursorInputs.MouseButtonHeldFlags & both) == both || pad.LeftStickLeft > .15f ||
            pad.LeftStickRight > .15f || pad.LeftStickUp > .15f || pad.LeftStickDown > .15f ||
            !loading && FFXIVClientStructs.FFXIV.Client.Game.Control.InputManager.IsAutoRunning() ? "手动移动或自动跑步" : null;
    }

    private void Tick(IFramework f)
    {
        if (disposed || f.IsFrameworkUnloading) return;
        try
        {
            var now = Environment.TickCount64;
            if (Active)
            {
                // Its own movement and teleport input must not cancel this request.
                if (FollowingPathfinder) PollPathfinder(now);
                else if (recovery.Waiting) ResumeTravel(now);
                else Update(now);
            }
            else if (refreshQuotes && now >= refreshAt) RefreshQuotes(now);
        }
        catch (Exception ex)
        {
            log.Warning("[快速跨服] {Reason}", DiagnosticPrivacy.Error(ex));
            if (Active) End("无法核实旅行状态，已停止，未重复提交。");
            else { refreshQuotes = false; listOwner = 0; available = homes = []; refreshAt = Environment.TickCount64 + 10000; }
        }
    }

    private void Update(long now)
    {
        var loading = flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51] ||
            client.TerritoryType == 0 || objects.LocalPlayer == null;
        if (flags[ConditionFlag.LoggingOut] || (!loading && !client.IsLoggedIn) ||
            player.ContentId != 0 && player.ContentId != character)
        { End("角色状态变化，已停止。"); return; }
        if (loading && transfer != null) sawLoading = true;
        var manual = Manual(loading, started && !submitted && !menu.Submitted || HousingDialog && !HousingSubmitted);
        var actions = prefs.ManualActions;
        if (manual == null && actions != null && actions.VisitInputs != visitInputs && !submitted && !menu.Submitted)
        {
            var current = actions.VisitInputs;
            var native = nativeTeleport.Review(current, now, client.TerritoryType,
                transfer != null || sparrow?.Transferring == true);
            var owns = current.Overrides == visitInputs.Overrides && route is { IsCompleted: false } &&
                provider != null && provider == navigation.VisitProvider && Owns();
            var stage = owns && statusGate.Matches(provider!) && statusGate.Handler is Func<string>
                ? routeStatus.InvokeFunc() : null;
#if JOURNAL
            JourneyJournal.Note("旅行传送输入复核", $"{native} · 最近动作类型 {current.LastKind} #{current.LastId}",
                source: native == TransferInput.Own ? "LocalToolkit" : "来源未明");
#endif
            if (native == TransferInput.Observe)
                Stage("传送回报延迟或重复，等待核实原定落点，未追加操作。");
            else if (native == TransferInput.Interrupt && current.Interrupts(visitInputs, owns, stage))
                manual = current.Overrides != visitInputs.Overrides ? "本次行程中收到新的手动技能输入"
                    : "未能核实传送候选属于本次行程";
            else if (prefs.Current.WorldVisitDiagnostics)
                log.Information("[快速跨服] 本次行程已提交传送，保留路线，等待实际落点。");
            visitInputs = current;
        }
        if (manual != null)
        {
            if (prefs.Current.WorldVisitDiagnostics) log.Information("[快速跨服] 让出原因 {Reason}，上一步 {Stage}", manual, status);
#if JOURNAL
            JourneyJournal.Note("旅行让出操作", InputCategory(manual),
                source: manual.Contains("移动或取消") ? MovementSource() : "来源未明");
#endif
            End(manual);
            return;
        }
        if (now >= deadline)
        {
            if (sparrow?.Moving == true) failedSparrowLeg = sparrow.Target;
            End(submitted ? "游戏仍可能在排队，请查看原生跨界窗口。" : "行程超时，重新核对路线。");
            return;
        }
        if (now < next) return;
        next = now + 150;
        if (loading || player.ContentId == 0)
        {
            if (deskVisit == null && doorInstance == 0 && route == null && transfer == null &&
                sparrow is not { Moving: true } and not { Transferring: true } && !submitted && !menu.Submitted && !HousingDialog)
            { End("正在换区，请稍后再试。"); return; }
            stable = 0;
            return;
        }
        if (navigation.Poll().Pathfinder.Yield)
        { End("探路者正在执行其他行程或暂时无法核实状态。"); return; }
        if (deskVisit != null && player.CurrentWorld.RowId == source &&
            client.TerritoryType == destinationRoom.Id)
        { Finish($"已进入{destinationRoom.Name}。"); return; }
        if (deskVisit != null && (flags[ConditionFlag.WatchingCutscene] || flags[ConditionFlag.WatchingCutscene78] ||
            flags[ConditionFlag.OccupiedInCutSceneEvent])) return;
        if (client.IsPvP || flags[ConditionFlag.InCombat] || flags[ConditionFlag.Unconscious] ||
            flags[ConditionFlag.BoundByDuty] || flags[ConditionFlag.BoundByDuty56] || flags[ConditionFlag.BoundByDuty95] ||
            flags[ConditionFlag.RidingPillion] || flags[ConditionFlag.OperatingSiegeMachine] ||
            flags[ConditionFlag.Crafting] || flags[ConditionFlag.Gathering] || flags[ConditionFlag.TradeOpen] && departure == null ||
            flags[ConditionFlag.WatchingCutscene] || flags[ConditionFlag.WatchingCutscene78])
        { End("当前处于战斗、副本、剧情或受限状态。"); return; }
        if (!submitted && !menu.Submitted && player.CurrentWorld.RowId != source)
        { End("当前服务器已变化，停止之前的请求。"); return; }
        if (departure != null && !PrepareDeparture(now)) return;
        if (residence is { Ready: false } pending && !PrepareMount(pending, now)) return;
        if (residence is { Departure: { } ride } trip)
        { PrepareHouseDeparture(trip, ride, now); return; }
        if (sparrow != null)
        {
            if (journey == Trip.House && !HouseLegValid())
            { End("住宅区、区号或分区已改变，已停止原路线。"); return; }
            if (flags[ConditionFlag.Mounted] || flags[ConditionFlag.InFlight] || flags[ConditionFlag.Diving])
            { End("角色已骑乘、飞行或潜水，停止地面行程。"); return; }
            var result = sparrow.Poll(now, client.TerritoryType, flags[ConditionFlag.Casting] ||
                flags[ConditionFlag.Casting87] || flags[ConditionFlag.Occupied] || flags[ConditionFlag.OccupiedInEvent] ||
                flags[ConditionFlag.OccupiedInQuestEvent] || gui.GameUiHidden, prefs.Current.FlagFare,
                flags[ConditionFlag.Swimming]);
            Stage(sparrow.Status);
            // Walking into a crystal pedestal or a counter can fail even when
            // interaction is already possible. Release only our own moving ticket.
            if (sparrow.Moving && (result == SparrowTravel.Result.Pending ||
                result == SparrowTravel.Result.Stopped && sparrow.LocalWalkFailed) && InInteractionRange(sparrow))
            {
                sparrow.Release();
                result = SparrowTravel.Result.Arrived;
            }
            if (result == SparrowTravel.Result.Unavailable)
            {
#if JOURNAL
                JourneyJournal.Note("SPARROW 暂无合适的旅行路线", "重新核对交通设置");
#endif
                failedSparrowLeg = sparrow.Target;
                End("SPARROW 未找到符合当前交通设置的路线。");
                return;
            }
            if (result == SparrowTravel.Result.Teleported)
                nativeTeleport = new(now, client.TerritoryType, visitInputs);
            if (result == SparrowTravel.Result.Stopped)
            {
                if (journey == Trip.House && sparrow.LocalWalkFailed && ChangeHouseLeg(now)) sparrow = null;
                else
                {
                    if (sparrow.RouteFailed) failedSparrowLeg = sparrow.Target;
                    End(sparrow.Status);
                }
                return;
            }
            if (result != SparrowTravel.Result.Arrived) return;
            sparrow = null;
            if (journey == Trip.Inn) BeginDesk(now);
            else if (journey == Trip.House)
            {
                requested = now;
                next = now + (residence?.Step == HouseStep.Street ? 1 : 450);
                Stage("步行结束，正在核实住宅行程落点。");
            }
            else
            {
                atHub = true;
                stable = now;
                Stage("已结束寻路，正在复核目的地交互范围。");
            }
            return;
        }
        if (journey != Trip.None) { ContinueTravel(now); return; }
        if (transfer is { } direct)
        {
            if (now - requested >= 90_000) { End("等待直达大水晶超时，未重复传送。"); return; }
            if (client.TerritoryType == direct.Origin) return;
            if (client.TerritoryType != hub.Territory) { End("未到达所选大水晶区域。"); return; }
            if (flags[ConditionFlag.Casting] || flags[ConditionFlag.Occupied] || crystals.ConfirmPending) return;
#if JOURNAL
            JourneyJournal.Note("大水晶传送落点已核实");
#endif
            transfer = null;
            requested = now;
        }
        if (started)
        {
            var result = menu.Poll(now, actions?.LastStateError ?? 0);
            if (prefs.Current.WorldVisitDiagnostics && lastTrace != menu.Trace)
            {
                lastTrace = menu.Trace;
                log.Information("[快速跨服] 目标 {World}，{Details}", target.Id, lastTrace);
            }
            if (result == WorldVisitMenuState.Blocked) { End(menu.Status); return; }
            if (result == WorldVisitMenuState.Complete)
            {
                if (residence != null && residence.Address.World.Id == target.Id &&
                    player.CurrentWorld.RowId == target.Id && player.ContentId == character)
                { ResumeHouse(now); return; }
                if (player.CurrentWorld.RowId == target.Id && player.ContentId == character)
                    Finish($"已确认抵达{target.Name}。");
                else End("未能核实目标服务器。");
                return;
            }
            if (!submitted && (menu.Submitted || result == WorldVisitMenuState.Submitted))
            { submitted = true; deadline = now + 1_800_000; }
            Stage(menu.Status);
            return;
        }
        if (ground != null)
        {
            if (client.TerritoryType != hub.Territory || objects.LocalPlayer is not { } local ||
                flags[ConditionFlag.Mounted] || flags[ConditionFlag.InFlight] || flags[ConditionFlag.Diving] || flags[ConditionFlag.Casting] ||
                flags[ConditionFlag.OccupiedInEvent] || flags[ConditionFlag.WatchingCutscene])
            { End("同城步行状态已变化。"); return; }
            if (menu.InRange(hub.Id))
            {
                ground.Release();
                ground = null;
                atHub = true;
                stable = now;
                Stage("已到大水晶附近，等待地面移动结束。");
                return;
            }
            var result = ground.Poll(now, local.Position);
            if (result == GroundState.Stopped) End(ground.Status);
            else if (result == GroundState.UseRealm)
            {
                ground.Release();
                ground = null;
                if (navigation.Poll(true).Yield) End("其他导航正在工作，未接管。");
                else Launch();
            }
            else Stage(ground.Status);
            return;
        }
        var snapshot = navigation.Poll(true);
        if (route != null)
        {
            if (!route.IsCompleted)
            {
                if (provider != navigation.VisitProvider || !Owns() || snapshot.Navex.Yield || snapshot.Vnav.Yield || snapshot.Sparrow.Yield)
                    End("其他导航接管或路线已停止。");
                return;
            }
#if JOURNAL
            JourneyJournal.Note("MTR 大水晶路线回执", route.IsCompletedSuccessfully ? "核对落点" :
                route.IsCanceled ? "已取消" : "未完成", !route.IsCompletedSuccessfully);
#endif
            if (!route.IsCompletedSuccessfully)
            { End(route.IsCanceled ? "MTR 行程被取消。" : "MTR 未能到达大水晶，未重复传送。"); return; }
            route = null;
            provider = null;
            atHub = true;
            stable = now;
            Stage("已结束寻路，正在核对大水晶。");
            return;
        }
        if (atHub && now - stable < 950) return;
        if (snapshot.Yield) { End("其他导航正在工作或状态不明，未接管。"); return; }
        if (!atHub && actions?.Holding == true)
        {
            if (now - requested > 5000) End("先前的手动操作仍未结束，未请求传送。");
            else Stage("等待先前的手动技能结束。");
            return;
        }
        if (flags[ConditionFlag.Occupied] || flags[ConditionFlag.OccupiedInEvent] ||
            flags[ConditionFlag.OccupiedInQuestEvent] || flags[ConditionFlag.OccupiedInCutSceneEvent] ||
            flags[ConditionFlag.Casting] || flags[ConditionFlag.Casting87] || flags[ConditionFlag.Mounting] ||
            flags[ConditionFlag.Mounting71] || flags[ConditionFlag.MountOrOrnamentTransition] || gui.GameUiHidden ||
            !gui.GetAddonByName("SelectYesno").IsNull && gui.GetAddonByName("SelectYesno").IsVisible)
        { End("请先结束当前读条、过场或交互。"); return; }
        if (client.TerritoryType == hub.Territory && menu.InRange(hub.Id) &&
            !flags[ConditionFlag.Mounted] && !flags[ConditionFlag.InFlight] && !flags[ConditionFlag.Diving])
        {
            if (!menu.Begin(hub.Id, target.Id, now)) { End(menu.Status); return; }
            started = true;
            deadline = now + 45_000;
            Stage(menu.Status);
            return;
        }
        if (atHub)
        {
            if (now - stable > 5000) End("抵达后未找到范围内可交互的大水晶，请手动靠近。");
            return;
        }
        if (now - requested > 5000) { End("跨服准备超时，请重新启动。"); return; }
        var canWalk = !flags[ConditionFlag.Mounted] && !flags[ConditionFlag.InFlight] && !flags[ConditionFlag.Diving];
        if (canWalk && (menu.TryHub(hub.Id, out var point) || menu.TryHubPoint(hub.Id, out point)))
        {
            if (TryWaypoint(now, hub.Territory, point, 5, HubLabel(hub.Id) + "大水晶", hub.Id)) return;
        }
        else if (TryPathfinder(now)) return;
        if (client.TerritoryType == hub.Territory && canWalk && objects.LocalPlayer is { } actor &&
            menu.TryHub(hub.Id, out var crystal) &&
            snapshot.LocalTravel(Vector3.Distance(actor.Position, crystal), CanTravel(navigation.VisitProvider)) != NavigationEngine.Realm &&
            (snapshot.CanSubmit(NavigationEngine.Sparrow) || snapshot.CanSubmit(NavigationEngine.Navex) || snapshot.CanSubmit(NavigationEngine.Vnav) ||
             snapshot.WaitForGround(false, false)))
        {
            ground = new(navigation, crystal, null);
#if JOURNAL
            JourneyJournal.Note("大水晶选路", "本地地面导航");
#endif
            Stage("已核实本区大水晶，准备步行。");
            return;
        }
        if (client.TerritoryType != hub.Territory && canWalk && navigation.VisitProvider == null &&
            snapshot.Select(NavigationMode.PreferRealm) is NavigationEngine.Navex or NavigationEngine.Vnav)
        {
            var fare = prefs.Current.FlagFare;
            var quote = FlagRoute.Direct(crystals.Read(), hub.Territory, default, fare, hub.Id);
            if (quote == null) { End("没有符合费用设置的直达大水晶或可用的跨区步行路线。"); return; }
#if JOURNAL
            JourneyJournal.Note("请求大水晶传送", $"报价 {quote.Cost} 金币");
#endif
            if (!crystals.TryTeleport(quote, fare == FlagRoute.FreeOnly ? 0 : quote.Cost, out var reason))
            { End(reason); return; }
            transfer = quote;
#if JOURNAL
            JourneyJournal.Note("大水晶传送已受理", "等待游戏落点");
#endif
            nativeTeleport = new(now, client.TerritoryType, visitInputs);
            Stage(reason);
            return;
        }
        Launch();
    }

    private bool CanTravel(Assembly? p) =>
        p != null && pathGate.Matches(p) && mineGate.Matches(p) && stopGate.Matches(p) &&
        mineGate.Handler is Func<bool> && stopGate.Handler is Func<Task> &&
        pathGate.Handler?.Method.GetParameters() is { Length: 4 } args &&
        args[3].ParameterType.FullName == "MappingTheRealm.Ipc.MovementOptions" &&
        FlagRoute.Compatible(p, args[3].ParameterType);

    private void Launch()
    {
        var p = navigation.VisitProvider;
        if (!CanTravel(p))
        {
            var reason = navigation.VisitNotice() ?? "当前没有可用的地面或跨区路线，请检查出口和传送设置。";
            End($"{reason}也可自行走到所选大水晶旁，下马后重试。");
            return;
        }
        provider = p;
        // The same-city shortcut was formerly a walk. Never turn it into
        // an unrequested paid teleport, even when the provider allows one.
        var trip = client.TerritoryType == hub.Territory
            ? FlagRoute.Options(FlagRoute.FreeOnly, FlagRoute.Inherit, true)
            : FlagRoute.Options(prefs.Current.FlagFare, FlagRoute.Inherit, false);
        trip["LandAndDismount"] = true;
        var mayTeleport = FlagRoute.ConfigureTeleport(trip, nativeTeleport.Origin != 0);
#if JOURNAL
        JourneyJournal.Note("请求 MTR 大水晶路线", $"允许传送 {mayTeleport}");
#endif
        route = path.InvokeFunc(hub.Territory, hub.Id, 0f, trip);
        Observe(route);
#if JOURNAL
        JourneyJournal.Note("已发出 MTR 大水晶路线", "等待回执");
#endif
        Stage($"MTR 正在前往{HubLabel(hub.Id)}大水晶，目的服为{target.Name}。");
    }

    private bool Owns() => provider != null && mineGate.Matches(provider) && mine.InvokeFunc();

    private static void Observe(Task task) => _ = task.ContinueWith(static t => _ = t.Exception,
        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    internal void StopTravel()
    {
        Cancel();
        navigation.Flag?.Stop();
    }

    private void Cancel()
    {
        if (!Active) return;
#if JOURNAL
        journalStopping = true;
        JourneyJournal.Note(disposed ? "卸载释放旅行" : "收到旅行停止指令",
            FollowingPathfinder ? "仅释放本次探路者行程" :
            submitted || menu.Submitted ? "跨服队列由游戏管理" :
            transfer != null || sparrow?.Transferring == true || HousingSubmitted || recovery.Landing != 0 ?
                "已提交的传送仍可能生效" : "释放当前路线");
#endif
        Finish("已停止本次旅行。" + (FollowingPathfinder ? "已提交的传送或跨界排队仍可能生效。" :
            submitted || menu.Submitted ? "跨界排队可能仍在进行，请在原生窗口管理排队。" :
            transfer != null || sparrow?.Transferring == true || HousingSubmitted || recovery.Landing != 0
                ? "传送已提交，落地后不会自动续行。" : ""));
    }

    private void End(string reason)
    {
        if (!Active || disposed) { Finish(reason); return; }
        if (recovery.Waiting) return;
        var now = Environment.TickCount64;
        var landing = sparrow?.PendingTerritory ?? 0;
        recovery.Defer(now, landing);
#if JOURNAL
        JourneyJournal.Note("旅行暂缓", landing != 0 || transfer != null || HousingSubmitted ?
            "保留原传送，等待落点" : menu.Submitted ?
            "保留跨服请求，等待回执" : "保留原目标，等待恢复", true);
#endif
        ReleaseLeg();
        var detail = reason.Split(['，', '。'], 2)[0];
        Stage($"保留旅行目标，等待恢复（{detail}）。");
    }

    private void ResumeTravel(long now)
    {
        var zone = client.TerritoryType;
        var loading = !client.IsLoggedIn || flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51] ||
            flags[ConditionFlag.LoggingOut] || objects.LocalPlayer is not { IsDead: false } || player.CurrentWorld.RowId == 0;
        var available = !loading && !flags[ConditionFlag.InCombat] && !flags[ConditionFlag.Unconscious] &&
            !navigation.Snapshot.Pathfinder.Yield && !WorldQueueBusy() &&
            !flags[ConditionFlag.WatchingCutscene] && !flags[ConditionFlag.WatchingCutscene78] &&
            !flags[ConditionFlag.OccupiedInCutSceneEvent] && !gui.GameUiHidden &&
            (player.CurrentWorld.RowId == source || target.Id != 0 && player.CurrentWorld.RowId == target.Id);
        if (loading && transfer != null) sawLoading = true;
        if (!recovery.Resume(now, character, player.ContentId, zone, available,
            available && (Manual(false) != null || prefs.ManualActions?.Holding == true))) return;
#if JOURNAL
        JourneyJournal.Note("旅行恢复", "核对当前位置和原请求");
#endif
        requested = next = now;
        deadline = now + 900_000;
        visitInputs = prefs.ManualActions?.VisitInputs ?? default;
        if (target.Id != 0 && player.CurrentWorld.RowId == target.Id)
        {
            if (residence != null)
            {
                ResumeHouse(now);
                if (journey == Trip.House) departure = new(now);
            }
            else Finish($"已确认抵达{target.Name}。");
            return;
        }
        if (transfer != null || HousingSubmitted || menu.Submitted ||
            deskVisit?.Confirmed == true || doorConfirmed)
        {
            Stage("正在复核原请求的实际落点。");
#if JOURNAL
            JourneyJournal.Note("复核已提交请求", "等待原操作的落点");
#endif
            return;
        }
        // Re-read the live world, ward, menus, position and mount. Do not
        // resume an old callback, path token, or click a stale object.
        menu.Reset();
        started = atHub = submitted = false;
        deskVisit = null;
        doorInstance = 0;
        companyRest = doorAt = 0;
        if (residence is { } trip)
        {
            wardMenu.Reset();
            housingNetwork.Reset();
            trip.Step = HouseStep.Start;
            if (!trip.Optional && !HousingSubmitted) trip.UsedNetwork = false;
            trip.Departure = null;
            trip.Ready = false;
        }
        departure = new(now);
        Stage("正在从当前位置重新规划。");
    }

    private void ReleaseLeg()
    {
        pathfinderWaypoint = null;
        pathfinderReceipt = PathfinderResult.None;
        pathfinderStable = 0;
        try
        {
            if (pathfinder.Active) pathfinder.Stop();
            sparrow?.Release();
            ground?.Release();
            if (route is { IsCompleted: false } && provider != null && stopGate.Matches(provider) && Owns())
            {
                Observe(stop.InvokeFunc());
#if JOURNAL
                JourneyJournal.Note("已请求释放 MTR 路线", "仅当前活动路段");
#endif
            }
        }
        catch (Exception ex) { log.Warning("[快速跨服] 未尝试全局停止。{Reason}", DiagnosticPrivacy.Error(ex)); }
        sparrow = null;
        ground = null;
        route = null;
        provider = null;
    }

    private bool InInteractionRange(SparrowTravel.Journey leg)
    {
        var (area, point) = leg.Target;
        if (client.TerritoryType != area || objects.LocalPlayer is not { IsDead: false, IsCasting: false } actor ||
            flags[ConditionFlag.Jumping] || flags[ConditionFlag.Swimming] || gui.GameUiHidden ||
            crystals.ConfirmPending || !(Vector3.DistanceSquared(actor.Position, point) <= 12 * 12)) return false;
        if (journey == Trip.None && target.Id != 0) return menu.InRange(hub.Id);
        if (journey == Trip.Inn) return menu.AtInn(InnDesk.For(destinationRoom.Id));
        if (journey == Trip.Company)
            return Vector3.DistanceSquared(actor.Position, point) <= 12.25f && menu.AtCompany(company, barracks);
        if (journey != Trip.House || residence is not { } house) return false;
        return house.Step switch
        {
            HouseStep.AtHub => menu.AtWardHub(house.Address),
            HouseStep.AtShard => Vector3.DistanceSquared(actor.Position, house.Shard) <= 64 &&
                menu.AtWardShard(house.Address, house.FromDivision, house.Shard),
            HouseStep.AtDoor => Vector3.DistanceSquared(actor.Position, house.Door) <= 9 &&
                MathF.Abs(actor.Position.Y - house.Door.Y) <= 1.5f && menu.AtDoor(house.Address) == true,
            _ => false
        };
    }

    private void Finish(string reason)
    {
        recovery.Clear();
        ReleaseLeg();
        pathfinderRetry = 0;
        failedSparrowLeg = null;
#if JOURNAL
        if (journalStarted)
        {
            var complete = Active && !disposed && !journalStopping;
            JourneyJournal.End(disposed ? "卸载结束旅行" : journalStopping ? "已停止旅行" :
                !complete ? "旅行未发起" : journey switch
                {
                    Trip.House => "住宅行程结束",
                    Trip.Inn => "已核实进入旅馆",
                    Trip.Company => "已抵达军团目的地",
                    Trip.Crystal => "已核实传送落点",
                    _ => "已核实跨服落点",
                }, "", !complete && !disposed && !journalStopping);
        }
        journalStarted = journalStopping = false;
#endif
        Stage(reason);
        menu.Reset();
        wardMenu.Reset();
        housingNetwork.Reset();
        residence = null;
        departure = null;
        nativeTeleport = default;
        lastTrace = "";
        target = default;
        journey = Trip.None;
        destinationRoom = default;
        company = default;
        doorInstance = 0;
        companyRest = doorAt = 0;
        barracks = doorConfirmed = false;
        deskVisit = null;
        chosenCrystal = null;
        sawLoading = false;
        refreshAt = 0;
        transfer = null;
        started = atHub = submitted = false;
        if (!disposed) chat.Print($"[机灵] {reason}");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        framework.Update -= Tick;
        if (registered) commands.RemoveHandler(Command);
        if (travelRegistered) commands.RemoveHandler(TravelCommand);
        if (Active) Cancel();
        pathfinder.Dispose();
    }
}
