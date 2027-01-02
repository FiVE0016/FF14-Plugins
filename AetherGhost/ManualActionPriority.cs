using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using static FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureHotbarModule;
using ActionRow = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

// Use the existing ActionManager and BMR boundaries. The CN hotbar addresses
// alias two incompatible delegates, so neither ambiguous entry is hooked.
// An unclassified native input gets priority but is never proof of authorship.
internal sealed unsafe partial class ManualActionPriority : IDisposable
{
    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly ICondition flags;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly IChatGui chat;
    private readonly ToolboxPreferences prefs;
    private readonly Func<bool> raising, reservingInstant;
    private readonly ManualActionWindow window = new();
    private readonly ManualActionDiagnostics diagnostics;
    private readonly BossActionRejections rejections;
    internal readonly BossManualSettings Boss;
    private Hook<Delegates.ExecuteDutyActionSlot>? duty;
    private Func<bool>? pending;
    private uint player, job, territory;
    private bool inSlot, pendingManual;
    private long pendingUntil, nextPoll, nextWarning, nextLog;
    private volatile bool disposed;
    private int inputs, deferred, invalid;
    private string last = "等待手动操作。";
    private long lastServerLog;
    private long lastLocalLog, lastInputAt;
    private uint lastInputAction;
#if JOURNAL
    // Keep distinct actions from the same frame. Never store a target, key
    // or character identifier. Format on Update, outside the native calls.
    private readonly Queue<(string? Owner,ActionType Type,uint Id)> journalActions=new(32);
    private void JournalAction(string? owner,ActionType type,uint action)
    {
        if(!JourneyJournal.Active || !JourneyJournal.Enabled) return;
        if(journalActions.Count==32) journalActions.Dequeue();
        journalActions.Enqueue((owner,type,action));
    }
#endif

    internal ManualActionPriority(IDalamudPluginInterface pi, IGameInteropProvider interop, IFramework framework,
        IClientState client, ICondition flags, IObjectTable objects, IDataManager data, IPluginLog log,
        ToolboxPreferences prefs, IChatGui chat, IToastGui toasts, Func<bool> raising, Func<bool> reservingInstant)
    {
        this.pi = pi;
        this.framework = framework;
        this.client = client;
        this.flags = flags;
        this.objects = objects;
        this.data = data;
        this.log = log;
        this.prefs = prefs;
        this.chat = chat;
        this.raising = raising;
        this.reservingInstant = reservingInstant;
        Boss = new(pi, log, prefs);
        rejections = new(pi, Rejected);
        diagnostics = new(toasts, log, prefs);
        try
        {
            try
            {
                duty = interop.HookFromAddress<Delegates.ExecuteDutyActionSlot>(
                    RaptureHotbarModule.Addresses.ExecuteDutyActionSlot.Value, OnDutySlot);
                duty.Enable();
            }
            catch (Exception error) { Warn(error); }
            chat.LogMessage += Message;
            framework.Update += Update;
            log.Information("[手动技能] 技能入口与手动队列协调已启动，任务技能 {Duty}，优先 {Enabled}，保护 {Time}ms，隔离自动入队 {Separate}，失败退避 {Guard}。",
                duty?.IsEnabled == true, prefs.Current.ManualActionPriority, prefs.Current.ManualActionHoldMs,
                prefs.Current.ManualSeparateQueue, prefs.Current.ManualGuardInvalidTargets);
        }
        catch { Dispose(); throw; }
    }

    internal string Status => $"{last}  输入候选 {inputs} 次，自动让出 {deferred} 次，目标检查拦截 {invalid} 次。";
    internal string DiagnosticStatus => diagnostics.Status;
    private bool Local => !disposed && framework.IsInFrameworkUpdateThread && client.IsLoggedIn && !client.IsPvP;
    internal VisitInputStamp VisitInputs { get; private set; }
    internal long LastStateError { get; private set; }
    internal bool InsideSlot => inSlot && Local;
    internal bool Holding => prefs.Current.ManualActionPriority && Local &&
        (inSlot || window.Held(Environment.TickCount64) || raising());

    internal bool Yield()
    {
        if (!Holding) return false;
        deferred++;
        return true;
    }

    private bool OnDutySlot(RaptureHotbarModule* bars, uint index)
    {
        var before = inSlot;
        try { if (!before) Begin(0, "任务技能"); }
        catch (Exception error) { Warn(error); }
        try { return duty!.Original(bars, index); }
        finally { inSlot = before; }
    }

    private void Begin(uint id, string source)
    {
        if (!Local || RaiseWrath.InRotation || MovementCast.AutomaticSource.Identify(pi) != null) return;
        inSlot = true;
        ObserveManual(id, 0, source);
    }

    internal void ObserveManual(uint spell, ulong target, string source, VisitInputSource visitSource = VisitInputSource.Manual,
        ActionType kind = ActionType.Action)
    {
        if (!Local) return;
#if JOURNAL
        JournalAction(null,kind,spell);
#endif
        Record(source, spell, target, "手动输入");
        if (!prefs.Current.ManualActionPriority) return;
        var now = Environment.TickCount64;
        VisitInputs = VisitInputs.Next(spell, visitSource,(uint)kind);
        if (now - lastInputAt > 25 || lastInputAction != spell) inputs++;
        lastInputAt = now;
        lastInputAction = spell;
        window.Press(now, prefs.Current.ManualActionHoldMs);
        last = spell != 0 ? $"{source} · 技能 {spell}" : source;
        if (prefs.Current.ManualActionDiagnostics && now >= nextLog)
        {
            nextLog = now + 2000;
            log.Information("[手动技能] {Source} {Spell}，自动让出累计 {Deferred}，无效目标拦截 {Invalid}。", source, spell, deferred, invalid);
        }
    }

    internal void Record(string source, uint action, ulong target, string stage, uint status = 0) =>
        diagnostics.Record(source, action, target, stage, status);

    // Return null for an unchanged BMR Push. False sends a known automatic cast
    // down its normal native path instead of letting it replace a player's entry.
    internal bool? QueueDecision(uint spell, ulong target, RaiseManualQueue queue)
    {
        if (PluginActionScope.Match((uint)ActionType.Action,spell)!=null) return null;
        if (!Local || !prefs.Current.ManualActionPriority) return null;
        var automatic = RaiseWrath.InRotation;
        if (!automatic && !inSlot)
        {
            var identified = MovementCast.AutomaticSource.Inspect(pi, out var programmatic, out var bossInput);
            automatic = identified == "WrathCombo";
            if (!automatic)
            {
                if (identified != null || programmatic || !bossInput) return null;
                // RaiseManualQueue has already checked the packed action type.
                // Keep BMR and combat priority unchanged. Only travel classifies this candidate.
                ObserveManual(spell, target, "BMR 输入候选", VisitInputSource.BmrSpell);
            }
        }
        if (inSlot || !automatic)
        {
            pending ??= queue.Pending;
            pendingUntil = Environment.TickCount64 + 3050;
            nextPoll = 0;
            Record("BMR", spell, target, "手动入队检查");
            return null;
        }
        if (Yield()) return true;
        if (!prefs.Current.ManualSeparateQueue) return null;
        Record("Wrath", spell, target, "绕过手动队列");
        return false;
    }

    internal bool AllowAutomatic(string source, uint action, ulong target)
    {
        if (!Local || inSlot) return true;
        if (Yield()) return false;
        if (prefs.Current.ManualActionPriority && reservingInstant() && action is > 0 and < 1000000 &&
            data.GetExcelSheet<ActionRow>().GetRowOrDefault(action) is
                { IsPvP: false, CanTargetHostile: true, Cast100ms: > 0, ActionCategory.RowId: 2 })
        {
            deferred++;
            Record(source, action, target, "自动输出让出复活即刻");
            return false;
        }
        if (prefs.Current.ManualActionPriority && prefs.Current.ManualGuardInvalidTargets &&
            action is > 0 and < 1000000 && !RaiseTargets.IsRaise(action))
        {
            var now = Environment.TickCount64;
            if (window.Waiting(now, action, target)) return false;
            try
            {
                var m = ActionManager.Instance();
                if (ManualActionWindow.Explicit(target) && m != null && ActionManager.MemberFunctionPointers.GetActionStatus != null &&
                    data.GetExcelSheet<ActionRow>().GetRowOrDefault(action) is { IsPvP: false, TargetArea: false } &&
                    m->GetActionStatus(ActionType.Action, action, target, false, false) == 563)
                {
                    window.Denied(now, action, target);
                    invalid++;
                    Record(source, action, target, "提交前目标无效", 563);
                    if (prefs.Current.ManualActionDiagnostics && now >= nextLog)
                    {
                        nextLog = now + 1500;
                        log.Information("[手动技能] {Source} 技能 {Action} 原生检查 563，推迟同技能同目标 450ms。", source, action);
                    }
                    return false;
                }
            }
            catch (Exception error) { Warn(error); }
        }
        Record(source, action, target, "自动选定");
        return true;
    }

    // A true result defers only a positively identified automatic submission.
    // A possible manual action goes through the original call exactly once.
    internal bool ShouldSkipInput(ActionType type, uint action, ulong target, ActionManager.UseActionMode mode, out bool opened)
    {
        opened = false;
        if (!Local) return false;
        if(mode==ActionManager.UseActionMode.None && PluginActionScope.Match((uint)type,action) is {} sender)
        {
#if JOURNAL
            JournalAction(sender,type,action);
#endif
            // This is the exact synchronous call, not a player hotbar press.
            // Do not alter the native result, manual hold or transfer stamp.
            return false;
        }
        if (type is not (ActionType.Action or ActionType.GeneralAction or ActionType.Item)) return false;
        try
        {
            if (inSlot) return false;
            if (mode == ActionManager.UseActionMode.Queue)
            {
                Record("游戏队列", action, target, "队列回放");
                return false;
            }
            if (RaiseWrath.InRotation)
            {
#if JOURNAL
                JournalAction("WrathCombo",type,action);
#endif
                return Yield();
            }
            var known = MovementCast.AutomaticSource.Inspect(pi, out var programmatic, out _);
#if JOURNAL
            if (known != null) JournalAction(known,type,action);
#endif
            if (known != null) return Yield();
            if (programmatic || mode is not (ActionManager.UseActionMode.None or ActionManager.UseActionMode.Macro))
            {
                Record("未分类", action, target, "技能入口");
                return false;
            }
            ObserveManual(action, target, mode == ActionManager.UseActionMode.Macro ? "宏" : "原生输入候选",
                mode == ActionManager.UseActionMode.None && type == ActionType.Action
                    ? VisitInputSource.NativeSpell : VisitInputSource.Manual,type);
            opened = inSlot = true;
        }
        catch (Exception error) { Warn(error); }
        return false;
    }

    internal void EndInput() => inSlot = false;

    internal void AfterAutomatic(uint action, ulong target, (long Target, long State) before, bool accepted)
    {
        if (!Local) return;
        Record("Wrath", action, target, accepted ? "本地返回成功" : "本地返回未受理");
        // Only a toast observed synchronously inside this automatic call can add a hold.
        // A previous player error must not be attributed to the next automatic action.
        if (accepted || !prefs.Current.ManualActionPriority || !prefs.Current.ManualGuardInvalidTargets) return;
        if (diagnostics.TargetErrors != before.Target)
            window.Denied(Environment.TickCount64, action, target);
        if (diagnostics.StateErrors != before.State)
            window.StateDenied(Environment.TickCount64, action, target);
    }

    internal (long Target, long State) ErrorCounts => (diagnostics.TargetErrors, diagnostics.StateErrors);

    private void Update(IFramework _)
    {
        if (disposed) return;
        try
        {
            var local = Local && !flags[ConditionFlag.LoggingOut] && !flags[ConditionFlag.BetweenAreas] &&
                !flags[ConditionFlag.BetweenAreas51] && client.TerritoryType != 0;
            var me = local ? objects.LocalPlayer : null;
            var active = me != null && prefs.Current.ManualActionPriority;
            Boss.Tick(active);
            var now = Environment.TickCount64;
#if JOURNAL
            while(journalActions.TryDequeue(out var sample))
            {
                if(!local || !JourneyJournal.Active || !JourneyJournal.Enabled) continue;
                var detail=sample.Id==0?"动作编号未提供":$"{sample.Type} #{sample.Id}";
                JourneyJournal.Note(sample.Owner==null?"动作输入候选":"自动动作请求",detail,
                    source:sample.Owner??"来源未明");
            }
#endif
            if (me != null && prefs.Current.ManualActionDiagnostics) rejections.Refresh(now);
            else rejections.Dispose();
            if (!active || me == null || me.IsDead || player != me.EntityId || job != me.ClassJob.RowId ||
                territory != client.TerritoryType)
            {
                window.Reset();
                pendingUntil = nextPoll = 0;
                pendingManual = false;
                player = me?.EntityId ?? 0;
                job = me?.ClassJob.RowId ?? 0;
                territory = client.TerritoryType;
                return;
            }
            if (!window.Tracking(now)) return;
            if (pendingUntil > now && now >= nextPoll)
            {
                nextPoll = now + 80;
                pendingManual = pending?.Invoke() == true;
                if (!pendingManual) pendingUntil = 0;
            }
            var m = ActionManager.Instance();
            if (m != null) window.Update(now, m->ActionQueued, m->AreaTargetingActionId != 0,
                me.IsCasting || m->CastActionId != 0 && m->CastTimeTotal > m->CastTimeElapsed,
                pendingUntil > now && pendingManual);
        }
        catch (Exception error) { Warn(error); }
    }

    private void Message(ILogMessage message)
    {
        if (message.LogMessageId == 579 && Local) LastStateError = Environment.TickCount64;
        if (!disposed && message.LogMessageId is 563 or 579 && Local && prefs.Current.ManualActionDiagnostics &&
            Environment.TickCount64 - lastLocalLog >= 1500)
        {
            lastLocalLog = Environment.TickCount64;
            log.Information("[手动技能] 游戏本地消息 {Code}。仅记录消息，不据此推断请求来源。", message.LogMessageId);
        }
    }

    private void Rejected(uint action, uint sequence, uint error)
    {
        if (disposed || !prefs.Current.ManualActionDiagnostics || error is not (563 or 579)) return;
        var now = Environment.TickCount64;
        if (now - lastServerLog < 1000) return;
        lastServerLog = now;
        log.Information("[手动技能] 服务端拒绝 {Code}，技能 {Action}，请求序号 {Sequence}。", error, action, sequence);
    }

    private void Warn(Exception error)
    {
        var now = Environment.TickCount64;
        if (now < nextWarning) return;
        nextWarning = now + 15000;
        log.Warning("[手动技能] 暂时无法核对技能来源或队列。{Error}", DiagnosticPrivacy.Error(error));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        framework.Update -= Update;
        chat.LogMessage -= Message;
        pending = null;
        try { duty?.Dispose(); }
        finally
        {
            try { rejections.Dispose(); }
            finally { diagnostics.Dispose(); Boss.Dispose(); }
        }
    }
}
