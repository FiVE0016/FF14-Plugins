using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace LocalToolkit;

internal sealed unsafe partial class SheathedAutomationModule : IDisposable
{
    private enum State { Disabled, Countdown, WaitingForPlayer, WaitingForAutoDuty, AutoDuty, DutyNavigation, Quest, FieldCombat, Navigation, Drawn, ManualTarget, PartyAttack, Paused, ReviveGuard, Resumed }
    private readonly RevivalWindow revival = new();
    private bool wasAllowedInFight;

    private readonly ToolboxPreferences preferences;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly IPluginLog log;
    private readonly Func<bool>? hasManualAttackTarget;
    private readonly SheathedAutomationAdapters adapters;
    private readonly FieldMovementGuard movement;
    private readonly ICallGateProvider<bool> pause;
    private readonly ICallGateSubscriber<bool> questRunning, fieldCombat;
    private readonly ICallGateSubscriber<bool> lifestreamBusy;
    private readonly ICallGateSubscriber<bool> bossAi;
    private readonly ICallGateSubscriber<bool> rebornNavigating, reborn40Navigating, reborn40Enabled;
    private readonly NavigationManager? navigation;
    private volatile bool disposed;
    private volatile string status = "正在检查收刀状态。";
    private State? previous;
    private long nextWarning;

    internal SheathedAutomationModule(IDalamudPluginInterface pi, ToolboxPreferences preferences, IFramework framework,
        IClientState client, ICondition condition, IObjectTable objects, IPluginLog log, NavigationManager? navigation,
        Func<bool>? hasManualAttackTarget = null, Func<bool>? guardedWrath = null)
    {
        this.preferences = preferences;
        this.framework = framework;
        this.client = client;
        this.condition = condition;
        this.objects = objects;
        this.log = log;
        this.hasManualAttackTarget = hasManualAttackTarget;
        adapters = new(pi, log, IsPaused)
        {
            DutyFramework = framework,
            Countdown = preferences.Countdown,
            GuardedWrath = guardedWrath,
            PauseMovement = () => preferences.Current.PauseBossMovementWhenSheathed && !revival.AllowMechanics,
            RaiseProtection = () => revival.Protected,
            Manual = preferences.ManualActions,
        };
        questRunning = pi.GetIpcSubscriber<bool>("Questionable.IsRunning");
        fieldCombat = pi.GetIpcSubscriber<bool>("Wayfinder.FieldCombat.Armed");
        lifestreamBusy = pi.GetIpcSubscriber<bool>("Lifestream.IsBusy");
        bossAi = pi.GetIpcSubscriber<bool>("BossMod.AI.IsEnabled");
        rebornNavigating = pi.GetIpcSubscriber<bool>("BossMod.AI.IsNavigating");
        reborn40Navigating = pi.GetIpcSubscriber<bool>("BossModReborn.AI.IsNavigating");
        reborn40Enabled = pi.GetIpcSubscriber<bool>("BossModReborn.AI.IsEnabled");
        this.navigation = navigation;
        movement = new(pi, client, objects, condition, log);
        pause = pi.GetIpcProvider<bool>("LocalToolkit.SheathedAutomation.IsPaused");
        pause.RegisterFunc(IsPaused);
        framework.Update += Update;
    }

    internal bool Enabled => preferences.Current.PauseAutomationWhenSheathed;
    internal ToolboxPreferences Preferences => preferences;
    internal string CountdownStatus => preferences.Countdown?.Status ?? "等待首次倒数未加载。";
    internal string Status => status;
    internal bool JustRaised => revival.JustRaised;

    internal void SetEnabled(bool value) => _ = framework.RunOnFrameworkThread(() =>
    {
        if (disposed || value == Enabled) return;
        try { preferences.Update(config => config.PauseAutomationWhenSheathed = value); }
        catch (Exception error) { Warn(error); }
    });

    internal bool IsPaused()
    {
        if (!framework.IsInFrameworkUpdateThread) return !disposed && preferences.WaitingForCountdown;
        try { return ReadState() is State.Paused or State.Countdown or State.ReviveGuard; }
        catch (Exception error) { Warn(error); return false; }
    }

    internal bool CanPosition(bool allowDuty, out bool duty, bool mechanic = false)
    {
        duty = false;
        if (disposed || !framework.IsInFrameworkUpdateThread || preferences.WaitForPreparation ||
            !adapters.TryReadDutyActivity(out duty, out var navigating) || navigating || (duty && !allowDuty) ||
            Running(questRunning) || Running(lifestreamBusy) || navigation?.Poll().Yield != false) return false;
        if (mechanic && revival.AllowMechanics) return true;
        if (revival.Protected) return false;
        return !Enabled || duty || revival.Continuing || objects.LocalPlayer is { Address: not 0 } player &&
            (((Character*)player.Address)->IsWeaponDrawn || hasManualAttackTarget?.Invoke() == true || PartyActive());
    }

    internal bool CanApproachCombat()
    {
        return ApproachBlock() == null;
    }

    // Exclude route occupancy here. The approach must distinguish its own MTR route from other callers.
    private string? ApproachBlock()
    {
        if (disposed || !framework.IsInFrameworkUpdateThread) return "等待框架就绪";
        if (preferences.WaitForPreparation) return "等待本次副本首次开怪倒数结束";
        try
        {
            if (!client.IsLoggedIn || client.IsPvP || condition[ConditionFlag.BetweenAreas] ||
                condition[ConditionFlag.BetweenAreas51] || objects.LocalPlayer is not { IsDead: false, Address: not 0 } player)
                return "等待进入可操作的 PvE 场景";
            if (!adapters.TryReadDutyActivity(out var duty, out var dutyNavigation)) return "等待确认 AutoDuty 状态";
            if (duty || dutyNavigation) return "AutoDuty 正在运行";
            if (Running(questRunning)) return "QST 正在执行任务";
            if (Running(lifestreamBusy)) return "Lifestream 正在旅行";
            if (Running(bossAi)) return "原版 BossMod AI 已启用";
            if (Running(reborn40Enabled) || Running(reborn40Navigating) ||
                rebornNavigating.HasFunction && (adapters.RebornControlsMovement() || rebornNavigating.InvokeFunc()))
                return "Reborn AI 正在接管移动或等待确认";
            if (revival.Protected) return "生还保护中，暂不接近攻击目标";
            if (Enabled && !revival.Continuing && !((Character*)player.Address)->IsWeaponDrawn && hasManualAttackTarget?.Invoke() != true && !PartyActive())
                return "收刀暂停中，等待拔刀或手动锁敌";
            return null;
        }
        catch (Exception error) { Warn(error); return "移动控制状态暂不可读"; }
    }

    private State ReadState()
    {
        if (disposed) return State.Disabled;
        if (preferences.WaitingForCountdown) return State.Countdown;
        if (revival.Protected) return State.ReviveGuard;
        if (!Enabled) return State.Disabled;
        if (!client.IsLoggedIn || client.IsPvP || condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] || objects.LocalPlayer is not { IsDead: false } player || player.Address == 0)
            return State.WaitingForPlayer;
        if (!adapters.TryReadDutyActivity(out var dutyRunning, out var dutyNavigation)) return State.WaitingForAutoDuty;
        if (dutyRunning) return State.AutoDuty;
        if (dutyNavigation) return State.DutyNavigation;
        if (Running(questRunning)) return State.Quest;
        if (Running(fieldCombat)) return State.FieldCombat;
        if (navigation?.Poll().Active == true) return State.Navigation;
        if (((Character*)player.Address)->IsWeaponDrawn) return State.Drawn;
        if (revival.Continuing) return State.Resumed;
        return hasManualAttackTarget?.Invoke() == true ? State.ManualTarget : PartyActive() ? State.PartyAttack : State.Paused;
    }

    private static bool Running(ICallGateSubscriber<bool> channel) => channel.HasFunction && channel.InvokeFunc();

    private static bool ShouldLog(State? state) =>
        state is State.WaitingForAutoDuty or State.Paused or State.ReviveGuard or State.Resumed or State.AutoDuty or State.DutyNavigation or State.Quest or
            State.Navigation or State.ManualTarget or State.FieldCombat;

    private void ObserveRevival()
    {
        if (!client.IsLoggedIn || client.IsPvP || client.TerritoryType == 0 ||
            condition[ConditionFlag.LoggingOut] || condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51])
        {
            revival.Reset();
            wasAllowedInFight = false;
            return;
        }
        if (objects.LocalPlayer is not { Address: not 0, ClassJob.IsValid: true } player) return;
        var down = player.IsDead || condition[ConditionFlag.Unconscious] || player.CurrentHp == 0;
        var guarded = false;
        if (!down && revival.NeedsStatus)
            foreach (var status in player.StatusList)
                if (RevivalWindow.IsProtection(status.StatusId)) { guarded = true; break; }
        revival.Observe(player.GameObjectId, player.ClassJob.RowId, client.TerritoryType,
            preferences.Countdown?.CurrentInstance ?? 0, down, condition[ConditionFlag.InCombat],
            ((Character*)player.Address)->IsWeaponDrawn, wasAllowedInFight, guarded);
    }

    private void Update(IFramework _)
    {
        if (disposed) return;
        try
        {
            ObserveRevival();
            movement.Update(Environment.TickCount64, navigation?.Poll().Active == true, Running(fieldCombat));
            PartyRoster();
            var problem = Enabled || preferences.Current.ManualActionPriority || preferences.Current.SmartEvade || preferences.Current.WaitForFirstCountdown || preferences.Current.ApproachBlockedTarget || preferences.Current.MeleePositionals ||
                preferences.Current.AutoAoePosition || preferences.Current.MaintainCombatRange
                ? adapters.Refresh() : null;
            if (navigation?.NeedsBlockReason() == true) navigation.UpdateBlockReason(ApproachBlock());
            var state = ReadState();
            wasAllowedInFight = condition[ConditionFlag.InCombat] &&
                state is State.Drawn or State.ManualTarget or State.PartyAttack or State.Resumed;
            var text = state switch
            {
                State.ReviveGuard => "生还保护中，暂缓自动循环，机制走位照常。",
                State.Resumed => "已复活，继续本次战斗。再次拔刀后恢复通常的收刀规则。",
                State.Disabled => "收刀暂停已关闭。",
                State.Countdown => CountdownStatus,
                State.WaitingForPlayer => "等待进入可操作的 PvE 场景。",
                State.WaitingForAutoDuty => "正在确认 AutoDuty 的运行状态。",
                State.AutoDuty => "AutoDuty 正在运行，收刀暂停已跳过。",
                State.DutyNavigation => "AutoDuty 正在移动或寻路，收刀暂停已跳过。",
                State.FieldCombat => "WAYFINDER 已确认攻击目标，临时放行战斗循环。",
                State.Quest => "QST 正在执行任务，收刀暂停已跳过。",
                State.Navigation => "自动寻路正在算路或移动，收刀暂停已跳过。",
                State.Drawn => "已拔刀，自动循环可以继续。",
                State.PartyAttack => "同小队成员已发动攻击，本次临时放行循环。",
                State.ManualTarget => "已手动锁定敌人，收刀时允许自动循环。",
                _ => preferences.Current.PauseBossMovementWhenSheathed
                    ? "已收刀，战斗循环和 BossMod 自动移动暂停。"
                    : "已收刀，战斗循环暂停。任务交互和导航不受此项限制。",
            };
            status = problem == null ? text : text + " " + problem;
            if (previous != state)
            {
                if (ShouldLog(state) || ShouldLog(previous))
                    log.Information("[收刀暂停] {State}", status);
                previous = state;
            }
        }
        catch (Exception error) { Warn(error); }
    }

    private void Warn(Exception error)
    {
        var now = Environment.TickCount64;
        if (now < nextWarning) return;
        nextWarning = now + 10_000;
        log.Warning(error, "收刀暂停暂时无法读取状态或设置。");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        framework.Update -= Update;
        movement.Dispose();
        pause.UnregisterFunc();
        if (framework.IsInFrameworkUpdateThread || framework.IsFrameworkUnloading) adapters.Dispose();
        else _ = framework.RunOnFrameworkThread(adapters.Dispose);
    }
}
