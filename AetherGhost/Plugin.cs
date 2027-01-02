using Dalamud.Game.Command;
using Dalamud.Game.Gui;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using LocalToolkit.MovementCast;
using LocalToolkit.WinMan;
using ConditionFlag = Dalamud.Game.ClientState.Conditions.ConditionFlag;

namespace LocalToolkit;

public sealed partial class Plugin : IDisposable
{
#if JOURNAL
    private Action? detachJournal;
#endif
    private readonly MemoryMonitor? memory;
    private readonly ICommandManager commands;
    private readonly MonitorModule? monitor;
    private readonly ManualActionPriority? manualActions;
    private readonly RetryModule? retry;
    private readonly SquadronHide? squadron;
    private readonly WindowManagerModule? windowManager;
    private readonly IconFixModule? iconFix;
    private readonly WrathIpcStatus? wrathIpcStatus;
    private readonly DredgenBridge bridge;
    private readonly TargetPriorityModule? targetPriority;
    private readonly WrathTankTargetAdapter? wrathTankTarget;
    private readonly CombatApproach? combatApproach;
    private readonly NavigationManager? navigation;
    private readonly MeleePositionalModule? positionals;
    private readonly DutyFinderModule? dutyFinder;
    private readonly JobGaugeLayerModule? jobGauges;
    private readonly MinimapLayerModule? minimapLayer;
    private readonly HotbarPalette? palette;
    private readonly RoleHotbarModule? roleHotbar;
    private readonly QuickPanelLayerModule? quickPanel;
    private readonly SmartEvadeModule? evade;
    private readonly AoePositionModule? areaPosition;
    private readonly CliffGuardModule? cliffGuard;
    private readonly GlamourOutfitModule? glamourOutfits;
    private readonly CabinetAutoStore? cabinetAutoStore;
    private readonly MarketPriceModule? marketPrices;
    private readonly AutoPotionModule? autoPotion;
    private readonly AutoGearsetModule? autoGearset;
    private readonly AutoRepair? autoRepair;
    private readonly CharacterGearsetModule? characterGearset;
    private readonly VendorSale? vendorSale;
    private readonly IdleKeepAlive? idleKeepAlive;
    private readonly SessionShortcuts? session;
    private readonly DeveloperModeNotice? developerModeNotice;
    private readonly PluginTranslationManager? translations;
    private readonly PlayerUtilityModule? playerUtility;
    private readonly SheathedAutomationModule? sheathedAutomation;
    private readonly DutyCountdownMonitor? countdown;
    private readonly MovementCastModule? movementCast;
    private readonly bool ppmonCommand;
    private readonly bool repoautoCommand;
    private readonly bool iconfixCommand;

    public Plugin(IDalamudPluginInterface pi, IGameInteropProvider interop,
        IObjectTable objects, ITargetManager targets, IDataManager data,
        ICommandManager commands, IChatGui chat, IPluginLog log, IFramework framework,
        IAddonLifecycle lifecycle, IGameGui gameGui, IClientState clientState, ICondition condition, ISigScanner scanner,
        IGameConfig gameConfig, IDutyState dutyState, IPartyList party, IJobGauges gauges,
        ITextureProvider textures, IGamepadState gamepad, IPlayerState playerState, IReliableFileStorage files, IToastGui toasts, ISeStringEvaluator evaluator)
    {
        this.commands = commands;
        ReloadBridgeMigration.BeforeInstall(log);
        var starterGuide = WindowManagerModule.CreateGuide(pi, log);
        var storage = ConfigStorage.Open(pi.ConfigFile.FullName, files);
        var preferences = new ToolboxPreferences(LoadPreferences(storage, log), storage.Save);
        ShortcutKeys.Attach(preferences, () => pi.UiBuilder.WindowHandlePtr);
        countdown = preferences.Countdown = new(preferences, framework, clientState, dutyState, condition, chat, log, objects, data);
        try
        {
            developerModeNotice = new(chat, preferences);
            log.Information("隐藏卫月开发者模式提示 {HideNotice}。", preferences.Current.HideDeveloperModeNotice);
        }
        catch (Exception ex) { log.Warning("开发者模式提示过滤未加载。{Error}", DiagnosticPrivacy.Error(ex)); }
        try
        {
            manualActions = preferences.ManualActions = new(pi, interop, framework, clientState, condition, objects,
                data, log, preferences, chat, toasts, () => wrathTankTarget?.Raises.Execution?.ManualPending == true,
                () => wrathTankTarget?.Raises.Execution?.ReservingInstant == true);
        }
        catch (Exception ex) { log.Warning("手动技能优先未加载。{Error}", DiagnosticPrivacy.Error(ex)); }
        bridge = new(pi, log);
        try { translations = new PluginTranslationManager(preferences, pi, framework, log); }
        catch (Exception error) { log.Warning(error, "插件汉化管理器未加载。"); }
        try
        {
            session = new SessionShortcuts(preferences, pi.Reason, framework, clientState, condition, gameGui, lifecycle, data, log);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 启动与退出功能加载失败，保留游戏默认流程。");
        }
        var incomingAutoTarget = new IncomingAutoTargetModule(gameConfig, framework, clientState, log);
        try { navigation = new(pi, framework, clientState, preferences, log); }
        catch (Exception ex) { log.Warning(ex, "[统一寻路] 初始化失败，暂停自动接近和站位建议。"); }
        if (navigation != null)
        {
            try
            {
                navigation.WorldVisit = new(pi, navigation, framework, commands, chat, preferences, condition, clientState,
                    playerState, objects, data, gameGui, evaluator, log, party);
            }
            catch (Exception ex) { log.Warning("[轨道转移] 加载失败。{Reason}", DiagnosticPrivacy.Error(ex)); }
            try { navigation.Flag = new(pi, navigation, framework, clientState, playerState, objects, condition, chat, commands,
                log, preferences, data, gameGui, party); }
            catch (Exception ex) { log.Warning("[前往旗标] 加载失败。{Reason}", DiagnosticPrivacy.Error(ex)); }
        }
        try
        {
            sheathedAutomation = new SheathedAutomationModule(pi, preferences, framework, clientState, condition, objects, log, navigation,
                () => targetPriority?.HasManualAttackTarget() == true,
                () => movementCast?.SkillGuardReady == true && targetPriority?.WrathGuardReady == true) { Party = party };
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 收刀暂停启动失败");
        }
        try
        {
            cliffGuard = new(preferences, framework, interop, gameConfig, clientState, condition, objects, log, data,
                () => movementCast?.SkillGuardReady == true);
        }
        catch (Exception ex) { log.Warning("悬崖保护未加载。{Error}", DiagnosticPrivacy.Error(ex)); }
        var partySupport = new PartySupport(preferences, framework, clientState, condition, objects, targets, party, data, log,
            () => targetPriority?.SupportLock() ?? 0, () => preferences.ManualActions?.Holding == true || preferences.WaitForPreparation ||
                sheathedAutomation?.IsPaused() == true && !countdown.Preparing) { Gauges = gauges };
        try
        {
            movementCast = new MovementCastModule(pi, preferences, interop, framework, clientState, condition,
                objects, commands, chat, log, targets, data, cliffGuard, partySupport);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 移动与咏唱协调启动失败");
        }
        try
        {
            wrathIpcStatus = new WrathIpcStatus(pi, framework, log);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: Wrath IPC 后台状态检查启动失败");
        }
        try
        {
            targetPriority = new TargetPriorityModule(pi, preferences, interop, commands, framework, clientState,
                condition, objects, targets, data, chat, log, lifecycle, scanner, partySupport, () => sheathedAutomation?.IsPaused() == true,
                () => movementCast?.Enabled == true || movementCast?.EvadeEnabled == true, action => movementCast?.ShouldDelayBossAction(action) == true,
                () => wrathIpcStatus?.Availability ?? WrathIpcAvailability.Unavailable,
                () => wrathTankTarget?.CombatAssistanceEnabled == true,
                (locked, candidates) => wrathTankTarget?.ShouldPauseBossCombat(locked, candidates) == true,
                (action, target, candidates) => wrathTankTarget?.RouteBossCombat(action, target, candidates) ?? target,
                (action, target) => preferences.ManualActions?.AllowAutomatic("Wrath", action, target) != false &&
                    (!preferences.WaitingForCountdown || countdown.AllowsSpell(action, adjusted: true)) &&
                    wrathTankTarget?.AllowFinalWrathAttack(action, target) != false,
                id => wrathTankTarget?.ExcludeEnemy(id) == true,
                delayWrathAction: id => movementCast?.ShouldDelayWrathAction(id) == true);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 手动目标优先启动失败");
        }
        try
        {
            wrathTankTarget = new WrathTankTargetAdapter(pi, preferences, framework, clientState, condition, objects,
                data, log, () => targetPriority?.HasProtectedTarget() == true, () => preferences.ManualActions?.Holding == true || sheathedAutomation?.IsPaused() == true,
                targets, () => targetPriority?.AttackLock() ?? 0, () => targetPriority?.HasBorrowedTarget() == true,
                (action, target) => combatApproach?.Request(action, target),
                target => combatApproach?.PreferReachableTarget(target)) { PartySupport = partySupport };
            try
            {
                partySupport.RaiseGuard = wrathTankTarget.Raises.Execution = new(pi, framework, clientState, condition, objects,
                    new(clientState, objects, targets, party, data, condition) { Plugins = pi }, interop, log, preferences,
                    () => preferences.ManualActions?.Holding == true || sheathedAutomation?.IsPaused() == true)
                    { YieldToEvade = () => evade?.YieldForMechanic() == true };
            }
            catch (Exception error) { log.Warning("[复活管理] 保护入口不可用。{Error}", DiagnosticPrivacy.Error(error)); }
            if (targetPriority != null)
            {
                targetPriority.AttackFilter = wrathTankTarget;
                targetPriority.Emergency = wrathTankTarget.Emergency;
            }
            log.Information("[致死保护] 预计单次致死时使用无敌 {Enabled}，无样本单次死刑保底 {Fallback}，含盾体力阈值 {Threshold}%。",
                preferences.Current.LethalInvulnerability, preferences.Current.UnknownTankbusterFallback,
                preferences.Current.UnknownTankbusterThreshold);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 战斗选敌启动失败");
        }
        try
        {
            combatApproach = navigation == null ? null : new CombatApproach(navigation, framework, clientState, condition, objects, log,
                () => preferences.Current.ApproachBlockedTarget, () => sheathedAutomation?.CanApproachCombat() == true,
                enemy => wrathTankTarget?.IsInvincible(enemy) == true,
                enemy => wrathTankTarget?.IsSightBlocked(enemy) == true);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 视线受阻时的自动接近功能启动失败");
        }
        try
        {
            if (targetPriority != null && sheathedAutomation != null)
            {
                positionals = new(pi, preferences, framework, clientState, condition, objects, targets, data,
                    log, targetPriority, sheathedAutomation, combatApproach, wrathTankTarget);
                targetPriority.Positionals = positionals;
                if (wrathTankTarget != null) wrathTankTarget.Positionals = positionals;
            }
        }
        catch (Exception ex) { log.Warning("近战身位协调未加载。{Error}", DiagnosticPrivacy.Error(ex)); }
        try
        {
            if (targetPriority != null && sheathedAutomation != null && wrathTankTarget != null)
            {
                areaPosition = new(pi, preferences, framework, clientState, condition, objects, targets, data,
                    log, targetPriority, sheathedAutomation, combatApproach, wrathTankTarget);
                targetPriority.AreaPosition = areaPosition;
            }
        }
        catch (Exception ex) { log.Warning("群攻自动站位未加载。{Error}", DiagnosticPrivacy.Error(ex)); }
        if (targetPriority != null && sheathedAutomation != null && cliffGuard != null && wrathTankTarget != null)
        {
            try
            {
                evade = new(preferences, framework, clientState, condition, objects, targets, party, log,
                    targetPriority, sheathedAutomation, cliffGuard, wrathTankTarget,
                    () => movementCast?.EvadeReady == true && combatApproach?.Busy != true);
                targetPriority.Evade = evade;
                wrathTankTarget.EvadeReserveAvailable = () => evade.ReserveAvailable;
            }
            catch (Exception error) { log.Warning("智能位移避险未加载。{Error}", DiagnosticPrivacy.Error(error)); }
        }
        try
        {
            dutyFinder = new(pi, preferences, framework, clientState, playerState, gameGui, lifecycle,
                condition, log, gameConfig, data, textures);
        }
        catch (Exception ex) { log.Warning("任务界面优化未加载。{Error}", DiagnosticPrivacy.Error(ex)); }
        try { jobGauges = new(preferences, framework, clientState, gameGui, lifecycle, log); }
        catch (Exception ex) { log.Warning("职业量谱置底未加载。{Error}", DiagnosticPrivacy.Error(ex)); }
        try { minimapLayer = new(preferences, framework, clientState, gameGui, lifecycle, log); }
        catch (Exception ex) { log.Warning("小地图层级未加载。{Error}", DiagnosticPrivacy.Error(ex)); }
        try { roleHotbar = new(preferences, framework, clientState, playerState, condition, interop, data, log); }
        catch (Exception ex) { log.Warning("[职能热键] 未加载。{Error}", DiagnosticPrivacy.Error(ex)); }
        try { quickPanel = new(preferences, framework, clientState, gameGui, lifecycle, log); }
        catch (Exception ex) { log.Warning("快捷面板置顶未加载。{Error}", DiagnosticPrivacy.Error(ex)); }
        try
        {
            monitor = new MonitorModule(pi, interop, objects, targets, data, chat, log, framework, condition)
            {
                Navigation = navigation,
                Evade = evade,
                Casts = movementCast,
                PartyAttacks = sheathedAutomation?.PartyAttacks,
                ObserveTankDamage = () => wrathTankTarget?.Enabled == true,
                TankDamage = (caster, enemy) => wrathTankTarget?.ObserveDamage(caster, enemy),
                AllianceReceipts = partySupport.AllianceReceipts,
                RaiseGuard = partySupport.RaiseGuard,
                Announcements = wrathTankTarget == null ? null :
                    new RaiseAnnouncements(preferences, clientState, condition, objects, party, data, log),
                FloorHits = wrathTankTarget?.FloorHits,
                AttackReceipts = targetPriority?.AttackReceipts,
                RangeEvidence = targetPriority?.RangeEvidence,
                Emergency = wrathTankTarget?.Emergency,
            };
            if (wrathTankTarget != null)
            {
                wrathTankTarget.Emergency.ReceiverReady = monitor.ReceivesActionEffects;
                if (monitor.ReceivesActionEffects) wrathTankTarget.Raises.Announcements = monitor.Announcements;
            }
            ppmonCommand = commands.AddHandler("/ppmon", new CommandInfo(monitor.OnCommand)
            {
                HelpMessage = "LocalToolkit 身位诊断：on/off/clear/status",
            });
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 身位诊断启动失败");
            monitor?.Dispose();
            monitor = null;
            if (wrathTankTarget != null) wrathTankTarget.Emergency.ReceiverReady = false;
        }

        try
        {
            retry = new RetryModule(chat, log, framework, preferences.Current.AutoRetryRepositories,
                enabled => preferences.Update(configuration => configuration.AutoRetryRepositories = enabled));
            repoautoCommand = commands.AddHandler("/repoauto", new CommandInfo(retry.OnCommand)
            {
                HelpMessage = "LocalToolkit 仓库重试：on/off/now/status",
            });
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 仓库重试启动失败");
            retry?.Dispose();
            retry = null;
        }

        try
        {
            squadron = new SquadronHide(preferences, commands, framework, log, lifecycle, gameGui, chat);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 分队号令热键栏功能启动失败");
            squadron = null;
        }

        try
        {
            iconFix = new IconFixModule(log, framework, preferences.Current.AutoFillPluginIcons,
                enabled => preferences.Update(configuration => configuration.AutoFillPluginIcons = enabled));
            iconfixCommand = commands.AddHandler("/iconfix", new CommandInfo(iconFix.OnCommand)
            {
                HelpMessage = "LocalToolkit 图标补给：on/off/now/status",
            });
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 图标补给功能启动失败");
            iconFix?.Dispose();
            iconFix = null;
        }

        try
        {
            glamourOutfits = new GlamourOutfitModule(preferences, framework, gameGui, clientState, data, log,
                message => chat.Print(message));
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 投影柜自动收纳启动失败");
        }

        try
        {
            cabinetAutoStore = new CabinetAutoStore(preferences, framework, gameGui, clientState, data, log,
                message => chat.Print(message));
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 收藏柜自动收藏启动失败");
        }

        try
        {
            marketPrices = new MarketPriceModule(preferences, pi, gameGui, data, clientState, log);
        }
        catch (Exception ex)
        {
            log.Warning("[国服比价] 初始化失败。{Error}", DiagnosticPrivacy.Error(ex));
        }

        try
        {
            autoRepair = new AutoRepair(preferences, framework, gameGui, clientState, condition, playerState, log, data, objects);
        }
        catch (Exception ex)
        {
            log.Warning("[自动修理] 加载失败。{Reason}", DiagnosticPrivacy.Error(ex));
        }

        try
        {
            // Dispatch manual releases before the gear worker gets this frame.
            characterGearset = new CharacterGearsetModule(pi.UiBuilder, preferences, framework, clientState,
                condition, objects, log, data, gameGui);
        }
        catch (Exception ex)
        {
            log.Warning("[点击切职] 加载失败。{Reason}", DiagnosticPrivacy.Error(ex));
        }

        try
        {
            autoGearset = new AutoGearsetModule(preferences, framework, clientState, condition, objects, log,
                interop, data, gameGui, () => characterGearset?.Pressing == true);
        }
        catch (Exception ex)
        {
            log.Warning("[套装更新] 初始化失败。{Error}", DiagnosticPrivacy.Error(ex));
        }

        try
        {
            vendorSale = new VendorSale(preferences, framework, gameGui, clientState, condition, playerState,
                log, data, objects, marketPrices);
        }
        catch (Exception ex)
        {
            log.Warning("[自动出售] 加载失败。{Reason}", DiagnosticPrivacy.Error(ex));
        }

        try
        {
            autoPotion = new AutoPotionModule(preferences, framework, clientState, condition, objects, data, log);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 自动喝药启动失败");
        }

        try
        {
            idleKeepAlive = new IdleKeepAlive(preferences, framework, clientState, log);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 防挂机登出启动失败");
        }
        try
        {
            playerUtility = new PlayerUtilityModule(preferences, framework, clientState, condition, objects, log);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 盾姿与冲刺启动失败");
        }
        try
        {
            var bossSwitch = new BossPluginSwitch(pi, condition, log, navigation, combatApproach);
            try { palette = new(pi, gameGui, clientState, condition, objects, data, textures, commands, preferences, chat, log, roleHotbar?.Catalog, navigation?.Flag?.Registered == true) { WorldVisit = navigation?.WorldVisit }; }
            catch (Exception error) { log.Warning("热键栏功能页未加载。{Error}", DiagnosticPrivacy.Error(error)); }
            windowManager = new WindowManagerModule(pi, commands, log, framework, clientState, condition, interop,
                installerIcons => MaintenancePanel.CreateMaintenance(retry, iconFix, squadron, installerIcons,
                    idleKeepAlive, session, developerModeNotice),
                MaintenancePanel.CreateCombat(targetPriority, sheathedAutomation, incomingAutoTarget, movementCast, wrathTankTarget,
                    playerUtility, positionals, jobGauges, cliffGuard, quickPanel, areaPosition, bossSwitch, navigation, combatApproach, roleHotbar, minimapLayer, pi),
                MaintenancePanel.CreateItems(autoPotion, glamourOutfits, cabinetAutoStore, preferences, autoGearset,
                    marketPrices, autoRepair, characterGearset, vendorSale),
                () =>
                {
                    if (translations != null) translations.Draw();
                    else Dalamud.Bindings.ImGui.ImGui.TextWrapped("插件汉化未加载，请查看卫月日志。");
                },
                preferences: preferences, dredgen: bridge, textures: textures, navigation: navigation,
                overviewStatus: new OverviewStatus(clientState, objects, condition, data),
                overviewActions: new OverviewActions(bridge, targetPriority, autoPotion, cliffGuard, playerUtility),
                gamepad: gamepad, gameGui: gameGui)
            {
                TutorialGuide = starterGuide,
                StopPending = () =>
                {
                    autoGearset?.CancelPending();
                    autoRepair?.CancelPending();
                    vendorSale?.CancelPending();
                    if (combatApproach?.Busy == true) combatApproach.CancelByUser();
                }
            };
            log.Information("[插件速启] 已接入卫月主界面与设置入口，显示插件名称 {Names}。", preferences.Current.LauncherShowNames);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "LocalToolkit: 窗口管理功能启动失败");
            windowManager = null;
        }

        memory = MemoryMonitor.Attach(this, preferences, framework, log, ReadMemoryCaches);
#if JOURNAL
        JourneyJournal.Attach("LocalToolkit",()=>pi.GetPluginConfigDirectory());
        var movementTrace=new MovementTrace();
        long nextJournal=0;
        JumpEvidence jumpEvidence=default;
        bool jumping=false;
        int jumpPresses=0;
        void RecordTools(IFramework _)
        {
            JourneyJournal.Pulse();
            try { movementTrace.Update(clientState,objects,targets,condition,navigation); }
            catch { movementTrace.Reset(); }
            if(!JourneyJournal.Active || !JourneyJournal.Enabled)
            {
                jumpEvidence=default;
                jumping=false;
                jumpPresses=0;
                return;
            }
            try
            {
                if(!clientState.IsLoggedIn || clientState.IsPvP) { jumpEvidence.Block(); jumping=false; return; }
                bool changing=condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
                if(changing) { jumpEvidence.Block(); jumping=false; }
                else
                {
                    var press=QuickWorldVisit.JumpPress(gamepad,ref jumpEvidence);
                    if(press==JumpEvidence.Result.Confirmed)
                        JourneyJournal.Note("跳跃输入",$"已确认，第 {++jumpPresses} 次",source:"玩家输入");
                    else if(press==JumpEvidence.Result.GameOnly)
                        JourneyJournal.Note("跳跃输入","仅游戏信号，未核实设备按下",source:"来源未明");
                    bool observed=condition[ConditionFlag.Jumping] || condition[ConditionFlag.Jumping61];
                    if(observed!=jumping)
                    {
                        jumping=observed;
                        JourneyJournal.Note(observed?"游戏进入跳跃状态":"游戏结束跳跃状态",source:"来源未明");
                    }
                }
                if(Environment.TickCount64<nextJournal) return;
                nextJournal=Environment.TickCount64+200;
                if(objects.LocalPlayer is { } me)
                {
                    string state=changing?"区域切换":condition[ConditionFlag.Diving]?"潜水":
                        condition[ConditionFlag.Swimming]?"游泳":condition[ConditionFlag.InFlight]?"飞行":
                        condition[ConditionFlag.InCombat]?"战斗中":condition[ConditionFlag.OccupiedInEvent]?"交互中":
                        condition[ConditionFlag.Casting]?"读条中":condition[ConditionFlag.Mounted]?"骑乘":"地面";
                    if(jumping) state=state=="地面"?"跳跃":state+"，跳跃";
                    JourneyJournal.Frame(clientState.TerritoryType,me.Position,state,
                        source:QuickWorldVisit.MovementSource());
                }
            }
            catch { /* Optional observation only. */ }
        }
        pi.UiBuilder.Draw+=QuickWorldVisit.CaptureJournalUi;
        framework.Update+=RecordTools;
        detachJournal=()=>
        {
            framework.Update-=RecordTools;
            pi.UiBuilder.Draw-=QuickWorldVisit.CaptureJournalUi;
        };
#endif
        log.Information("LocalToolkit {Version} 已加载。", typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "未知");
    }

    private static Configuration? LoadPreferences(ConfigStorage storage, IPluginLog log)
    {
        try
        {
            return storage.Load();
        }
        catch (Exception error)
        {
            log.Warning(error, "LocalToolkit: 读取工具箱设置失败，使用默认值，已阻止覆盖原配置。");
            return null;
        }
    }

    public void Dispose()
    {
#if JOURNAL
        detachJournal?.Invoke();
        detachJournal=null;
        JourneyJournal.Close();
#endif
        try { DisposeComponents(); }
        finally { ReloadBridge.Detach(); }
    }

    private void DisposeComponents()
    {
        memory?.Dispose();
        ShortcutKeys.Detach();
        palette?.Dispose();
        developerModeNotice?.Dispose();
        translations?.Dispose();
        session?.Dispose();
        if (ppmonCommand)
            commands.RemoveHandler("/ppmon");
        if (repoautoCommand)
            commands.RemoveHandler("/repoauto");
        if (iconfixCommand)
            commands.RemoveHandler("/iconfix");
        windowManager?.Dispose();
        navigation?.Flag?.Dispose();
        navigation?.WorldVisit?.Dispose();
        manualActions?.Dispose();
        dutyFinder?.Dispose();
        quickPanel?.Dispose();
        minimapLayer?.Dispose();
        roleHotbar?.Dispose();
        jobGauges?.Dispose();
        playerUtility?.Dispose();
        idleKeepAlive?.Dispose();
        autoRepair?.Dispose();
        vendorSale?.Dispose();
        marketPrices?.Dispose();
        characterGearset?.Dispose();
        autoGearset?.Dispose();
        autoPotion?.Dispose();
        cabinetAutoStore?.Dispose();
        glamourOutfits?.Dispose();
        combatApproach?.Dispose();
        navigation?.Dispose();
        wrathTankTarget?.Dispose();
        evade?.Dispose();
        targetPriority?.Dispose();
        wrathIpcStatus?.Dispose();
        movementCast?.Dispose();
        cliffGuard?.Dispose();
        sheathedAutomation?.Dispose();
        countdown?.Dispose();
        iconFix?.Dispose();
        squadron?.Dispose();
        retry?.Dispose();
        monitor?.Dispose();
    }
}
