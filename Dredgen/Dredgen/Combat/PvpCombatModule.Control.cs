using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using static LocalToolkit.PvpTargetPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpControl control = new();
    // Keep only the stop bit across reloads in this game process. Never write
    // it or the session owner to the player's preferences.
    private const string StopKey = "Dredgen.Combat.Stopped.v1";
    private PvpRunSession session = new(AppDomain.CurrentDomain.GetData(StopKey) is true);
    private ulong SessionActor => client.IsLoggedIn && objects.LocalPlayer is { Address: not 0 } ? identity.ContentId : 0;
    internal bool AutomationHeld => session.Requested || RotationEnabled;
    private readonly PvpWrathPause wrathPause;
    private bool pressed, previewing;
    private uint previewAction;
    private long previewUntil;
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<bool> solverRunning;
    private bool yieldToSolver;
    private bool Driving => !session.Stopped && (previewing || !yieldToSolver && (RotationEnabled || pressed));
    internal string WrathPauseStatus => yieldToSolver ? "RSR 正在运行，DREDGEN 暂停自动出招和一键连招。" :
        wrathPause?.Status ?? "未接入外部协调";
    internal PvpControlMode Mode => session.Stopped ? PvpControlMode.Off :
        session.Requested ? PvpControlMode.Automatic : Preferences.Current.PvpControl;
    internal string ComboHint => Mode switch
    {
        PvpControlMode.OneKey => "按一次只检查一次，不补发。",
        PvpControlMode.Recommend when previewAction != 0 && Environment.TickCount64 <= previewUntil =>
            "推荐　" + (data.GetExcelSheet<Skill>().GetRowOrDefault(previewAction)?.Name.ExtractText(useSoftHyphen: false)
                ?? previewAction.ToString()),
        PvpControlMode.Recommend => "当前没有可用推荐。",
        _ => PvpControl.Describe(Mode)
    };

    internal void LimitCommand(string value)
    {
        if (disposed) return;
        if (value is not ("" or "status" or "on" or "off"))
        {
            chat.Print("DREDGEN　/dredgen lb on | off | status");
            return;
        }
        try
        {
            if (value is "on" or "off" && Preferences.Current.PvpAutoLimit != (value == "on"))
                Preferences.Update(c => c.PvpAutoLimit = value == "on");
            chat.Print(Preferences.Current.PvpAutoLimit
                ? "DREDGEN　自动极限技已开启，仍按各职业设置执行。"
                : "DREDGEN　自动极限技已关闭，可手动释放。");
        }
        catch (Exception ex) { Report(ex); }
    }

    internal void ControlCommand(string value)
    {
        if (AutomationHeld) { chat.Print("DREDGEN　" + StopHint); return; }
        var mode = value switch
        {
            "auto" => PvpControlMode.Automatic,
            "one" => PvpControlMode.OneKey,
            "hint" => PvpControlMode.Recommend,
            "off" => PvpControlMode.Off,
            _ => (PvpControlMode?)null
        };
        if (mode.HasValue) SelectControl(mode.Value);
        chat.Print($"DREDGEN　{PvpControl.Describe(Mode)}。/dredgen mode auto | one | hint | off　单次连招 /dredgen combo");
    }

    internal void SelectControl(PvpControlMode mode)
    {
        if (disposed || AutomationHeld || !Enum.IsDefined(mode)) return;
        try
        {
            if (Preferences.Current.PvpControl != mode) Preferences.Update(c => c.PvpControl = mode);
            if (!session.Select(mode == PvpControlMode.Automatic, SessionActor)) return;
            if (mode == PvpControlMode.Automatic) AppDomain.CurrentDomain.SetData(StopKey, null);
            ResetControl();
            ResetFullRotation();
            ApplyRotation(session.Active(SessionActor));
            if (mode != PvpControlMode.Automatic) state = ComboHint;
            nextTick = 0;
        }
        catch (Exception ex) { Report(ex); }
    }

    internal void RunCommand(string argument)
    {
        if (disposed) return;
        switch (SessionCommand(argument, AutomationHeld))
        {
            case SessionAction.Stop:
                StopFromCommand();
                chat.Print("DREDGEN　" + state);
                break;
            case SessionAction.Start:
                StartRotation(command: true);
                chat.Print("DREDGEN　" + state);
                break;
            case SessionAction.StopHint:
                chat.Print("DREDGEN　" + StopHint);
                break;
            case SessionAction.Status:
                var mode = Preferences.Current.PvpWhileSheathed ? "收刀也输出" : "收刀暂停";
                chat.Print(AutomationHeld ? $"DREDGEN　自动循环已开启，{mode}。{StopHint}。{Status}" :
                    session.Stopped ? "DREDGEN　已停止，输入 /dredgen start 恢复自动循环。" :
                    $"DREDGEN　{PvpControl.Describe(Mode)}。{ComboHint} {WrathPauseStatus}");
                break;
            default:
                chat.Print("用法 /ltpvp on | stop | status | stats");
                break;
        }
    }

    private void StopFromCommand()
    {
        session.Stop(control);
        AppDomain.CurrentDomain.SetData(StopKey, true);
        pressed = previewing = false;
        ResetControl();
        EndElixirPursuit();
        departure = default;
        pursuitControl = default;
        cadence.Reset();
        if (!RotationEnabled) ResetAwareness();
        ApplyRotation(false);
        wrathPause.Update(Environment.TickCount64, false);
        state = "已停止，输入 /dredgen start 恢复自动循环。";
#if JOURNAL
        JournalNotice("停止执行","已停用自动循环并释放追击");
#endif
    }

    internal bool SetFromIpc(bool value)
    {
        if (disposed || !session.AcceptIpc(value, value ? SessionActor : 0)) return false;
        if (value && !AutomationHeld) StartRotation();
        return value == AutomationHeld;
    }

    internal void StartRotation(bool command = false)
    {
        if (disposed) return;
        var id = SessionActor;
        if (id is 0 or ulong.MaxValue)
        {
            state = "等待角色就绪，请进入游戏后再开启。";
            return;
        }
        if (AutomationHeld)
        {
            // Starting again cannot replace the owner. An explicit command may
            // resume opted-in dummy practice once a duel is completely over.
            if (command && !RotationEnabled && session.SameOwner(id) && client.TerritoryType == Den &&
                !DuelBlocksPractice && Preferences.Current.PvpPractice) RefreshSession(true);
            return;
        }
        if (!session.Select(true, id)) return;
        ResetControl();
        AppDomain.CurrentDomain.SetData(StopKey, null);
        ApplyRotation(true);
    }

    private bool RefreshSession(bool? desired = null)
    {
        var id = SessionActor;
        var same = session.SameOwner(id);
        if (Mode == PvpControlMode.Automatic)
        {
            if (!session.Requested && desired == null && initialLogin && Preferences.Current.PvpStartEnabled)
                desired = true;
            session.Observe(id, desired);
        }
        if (same) initialLogin = false;
        ApplyRotation(Mode == PvpControlMode.Automatic && session.Active(id));
        if (!same && session.Requested)
        {
            ResetControl();
            state = "等待原角色恢复，保留自动循环。";
        }
        return same;
    }

    private bool initialLogin = true;

    private void ResetControl()
    {
        control.Clear();
        previewAction = 0;
        previewUntil = 0;
    }

    internal void RequestCombo()
    {
        if (disposed || Mode != PvpControlMode.OneKey || !client.IsLoggedIn || !client.IsPvP || completed ||
            !ready() || !InPvp() || hasSoftTarget() ||
            objects.LocalPlayer is not { IsDead: false, CurrentHp: > 0, Address: not 0 } player) return;
        if (control.Press(Mode, Environment.TickCount64, client.TerritoryType, player.EntityId, player.ClassJob.RowId,
                visibleTarget(), scene.Duel.Opponent))
            nextTick = 0;
    }

    private void UpdateControl(long now)
    {
        var playing = client.IsLoggedIn && client.IsPvP && client.TerritoryType != 0 && !completed;
        var blocked = condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas] ||
            condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51];
        // RSR has no temporary pause lease and rejects re-enabling through
        // its IPC in PvP. Yield our own action requests without changing its mode.
        try { yieldToSolver = playing && !blocked && solverRunning.HasFunction && solverRunning.InvokeFunc(); }
        catch (Exception) { yieldToSolver = playing && !blocked; }
        if (!playing || blocked || yieldToSolver || session.Stopped)
        {
            ResetControl();
            EndElixirPursuit();
            departure = default;
        }
        wrathPause.Update(now, PvpControl.Coordinate(Mode, RotationEnabled, playing, blocked, Preferences.Current.PvpPauseWrath));
    }

    // Last common boundary for targeted, self and ground actions. No preview
    // may issue a request. One press may spend at most one request token.
    private bool AuthorizeControl(uint action)
    {
        if (session.Stopped || session.Requested && !session.Active(SessionActor)) return false;
        if (!PvpAllLimits.Allowed(Preferences.Current.PvpAutoLimit, action)) return false;
        if (previewing)
        {
            previewAction = action;
            previewUntil = Environment.TickCount64 + 400;
            return false;
        }
        return !yieldToSolver && control.Allow(Mode, RotationEnabled, pressed, action);
    }
}
