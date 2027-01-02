using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace LocalToolkit;

internal sealed unsafe partial class SmartEvadeModule : IDisposable
{
    private readonly ToolboxPreferences preferences;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly ITargetManager targets;
    private readonly IPartyList party;
    private readonly IPluginLog log;
    private readonly TargetPriorityModule priority;
    private readonly SheathedAutomationModule automation;
    private readonly CliffGuardModule cliff;
    private readonly WrathTankTargetAdapter wrath;
    private readonly Func<bool> idle;
    private WeakReference<Assembly>? source;
    private long planAt, consumed, nextPoll, manualUntil, nextAction, nextLog, nextError, nextReady;
    private bool ready, disposed;
    private uint zone, job, self;
    private long sentAt;
    private long nextReturn;
    private ulong returnTarget;
    private bool pendingReturn;
    private uint pending, sequence, confirmed;
    internal string Status { get; private set; } = "等待 BMR 的 PvE 避险指令。";
    internal bool ReserveAvailable => !disposed && ready && preferences.Current.SmartEvade &&
        EvadePolicy.Fresh(planAt, Environment.TickCount64) && condition[ConditionFlag.InCombat] && !client.IsPvP;

    internal SmartEvadeModule(ToolboxPreferences preferences, IFramework framework, IClientState client,
        ICondition condition, IObjectTable objects, ITargetManager targets, IPartyList party, IPluginLog log,
        TargetPriorityModule priority, SheathedAutomationModule automation, CliffGuardModule cliff,
        WrathTankTargetAdapter wrath, Func<bool> idle)
    {
        this.preferences = preferences;
        this.framework = framework;
        this.client = client;
        this.condition = condition;
        this.objects = objects;
        this.targets = targets;
        this.party = party;
        this.log = log;
        this.priority = priority;
        this.automation = automation;
        this.cliff = cliff;
        this.wrath = wrath;
        this.idle = idle;
        framework.Update += Update;
        var c = preferences.Current;
        log.Information("[智能位移避险] 启用 {Enabled}，优先位移 {Prefer}，保留一层 {Reserve}，紧急冲刺 {Sprint}。",
            c.SmartEvade, c.EvadePreferDash, c.EvadeReserveCharge, c.EvadeSprint);
    }

    internal bool YieldForMechanic() => !disposed && framework.IsInFrameworkUpdateThread &&
        (condition[ConditionFlag.Jumping] || condition[ConditionFlag.Jumping61] || pending != 0 ||
        EvadePolicy.Fresh(planAt, Environment.TickCount64) && source != null &&
        source.TryGetTarget(out var assembly) && objects.LocalPlayer is { } player &&
        EvadeNavigation.ProtectMechanic(assembly, player.Position));

    internal void ObservePlan(Assembly assembly)
    {
        if (disposed || !framework.IsInFrameworkUpdateThread) return;
        returnTarget = 0;
        if (source == null || !source.TryGetTarget(out var last) || last != assembly)
        {
            source = new(assembly);
            ready = false;
            nextReady = 0;
        }
        planAt = Environment.TickCount64;
    }

    // Only the range preference submitted during this RunPlan may authorize
    // a return. The actual movement decision is checked after RunAutomovement.
    internal void OfferMeleeReturn(ulong target, long now)
    {
        if (disposed || !framework.IsInFrameworkUpdateThread) return;
        returnTarget = EvadePolicy.Fresh(planAt, now) ? target : 0;
    }

    // Network hook only matches IDs. A successful local submission or visible
    // movement is not a server confirmation of the action or of avoiding damage.
    internal void Effect(uint caster, uint id, uint seq)
    {
        var expected = Volatile.Read(ref pending);
        if (expected != 0 && EvadePolicy.Receipt(self, caster, expected, id, sequence, seq))
            Volatile.Write(ref confirmed, seq);
    }

    private void Receive(long now)
    {
        if (pending == 0) return;
        var matched = sequence != 0 && Volatile.Read(ref confirmed) == sequence;
        if (!matched && now - sentAt < 2000) return;
        if (preferences.Current.EvadeDiagnostics)
            log.Information("[智能位移避险] #{Action} 请求序号 {Seq}，{Result}，间隔 {Delay} 毫秒。",
                pending, sequence, matched ? "收到本人技能效果回执" : "未匹配效果回执，未判定成功", now - sentAt);
        Volatile.Write(ref pending, 0);
    }

    private void Reset()
    {
        if (self != 0) Array.Clear(recent);
        self = job = zone = 0;
        ready = false;
        nextReady = nextAction = manualUntil = 0;
        returnTarget = 0;
        nextReturn = 0;
        pendingReturn = false;
        Volatile.Write(ref pending, 0);
        consumed = planAt;
    }

    private void Update(IFramework sender)
    {
        var now = Environment.TickCount64;
        if (disposed || now < nextPoll && !automation.JustRaised) return;
        // A raise must not inherit a pre-death dash, return target or idle poll.
        if (automation.JustRaised && self != 0) Reset();
        nextPoll = now + 45;
        try
        {
            Receive(now);
            if (!preferences.Current.SmartEvade || !client.IsLoggedIn || client.IsPvP ||
                !condition[ConditionFlag.InCombat] || condition[ConditionFlag.BetweenAreas] ||
                condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.LoggingOut] ||
                condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78] ||
                condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.Mounted] ||
                condition[ConditionFlag.RidingPillion] ||
                objects.LocalPlayer is not { Address: not 0, IsDead: false, CurrentHp: > 0, ClassJob.IsValid: true } me ||
                !EvadeJobs.Supported(me.ClassJob.RowId))
            {
                Reset();
                Status = preferences.Current.SmartEvade ? "等待 PvE 战斗。" : "智能位移避险未开启。";
                nextPoll = now + 150;
                return;
            }
            if (zone != client.TerritoryType || job != me.ClassJob.RowId || self != me.EntityId)
            {
                Reset();
                zone = client.TerritoryType;
                job = me.ClassJob.RowId;
                self = me.EntityId;
                nextPoll = now;
                return;
            }
            if (source == null || !source.TryGetTarget(out var assembly) || !EvadePolicy.Fresh(planAt, now))
            {
                ready = false;
                Status = "等待本机适配的 BMR 自动移动帧。";
                return;
            }
            if (consumed == planAt) return;
            consumed = planAt;
            if (now >= nextReady)
            {
                ready = EvadeNavigation.Available(assembly);
                nextReady = now + 400;
            }
            if (!ready) { Status = "需要已适配的 BMR 完整移动并跟随自己。"; return; }
            if (CombatApproach.ManualMovement() || InputManager.IsAutoRunning()) manualUntil = now + 450;
            if (now < nextAction || pending != 0 && !pendingReturn) return;
            var m = ActionManager.Instance();
            if (m == null || !CanSubmit(m, me, now)) { Status = "让出手动输入、读条或已有动作。"; return; }
            var allowReturn = returnTarget != 0 && preferences.Current.MaintainCombatRange &&
                now >= nextReturn && pending == 0;
            if (!EvadeNavigation.TryRead(assembly, me.GameObjectId, me.Position, allowReturn, out var frame, out var reason))
            {
                Status = reason;
                if (reason.Contains("不兼容") || reason.Contains("手动队列") || reason.Contains("禁止位移"))
                    Trace(now, reason);
                return;
            }
            if (!automation.CanPosition(true, out _, mechanic: !frame.Returning) || priority.HasBorrowedTarget() || targets.SoftTarget != null)
            {
                Status = "让出收刀暂停、任务导航或临时支援。";
                return;
            }
            foreach (var status in me.StatusList)
                if (status.StatusId is 1422 or 2936 or 3694 or 3909)
                { Status = "强制方向期间不使用位移。"; return; }
            Plan(m, me, frame, now);
        }
        catch (Exception error)
        {
            ready = false;
            nextPoll = now + 1500;
            Status = "避险判定异常，本次交给 BMR 走位。";
            if (now < nextError) return;
            nextError = now + 30000;
            log.Warning("[智能位移避险] {Reason} {Error}", Status, DiagnosticPrivacy.Error(error));
        }
    }

    private bool CanSubmit(ActionManager* m, IPlayerCharacter me, long now) =>
        ActionManager.MemberFunctionPointers.GetActionStatus != null &&
        ActionManager.MemberFunctionPointers.GetAdjustedActionId != null &&
        ActionManager.MemberFunctionPointers.UseActionLocation != null &&
        EvadePolicy.MayAct(now < manualUntil || preferences.ManualActions?.Holding == true, me.IsCasting || condition[ConditionFlag.Casting] ||
            condition[ConditionFlag.Casting87], m->AnimationLock > 0, m->ActionQueued,
            m->AreaTargetingActionId != 0, !idle() || condition[ConditionFlag.Jumping] ||
            condition[ConditionFlag.Jumping61] || preferences.WaitingForCountdown, now, nextAction);

    private void Trace(long now, string reason)
    {
        Status = reason;
        if (!preferences.Current.EvadeDiagnostics || now < nextLog) return;
        nextLog = now + 5000;
        log.Information("[智能位移避险] 职业 {Job}，{Reason}", job, reason);
    }

    public void Dispose()
    {
        disposed = true;
        framework.Update -= Update;
        source = null;
        Reset();
    }
}
