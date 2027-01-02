using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

// Register before any automation callbacks. Don't start or cancel a countdown,
// change other plugins' settings, hide messages, or save instance state to disk.
internal sealed class DutyCountdownMonitor : IDisposable
{
    private readonly ToolboxPreferences preferences;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IDutyState duties;
    private readonly ICondition condition;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private CountdownActionPolicy? allowed;
    private readonly DutyCountdownPolicy policy = new();
    private volatile bool holding;
    private volatile string status = "正在检查当前副本。";
    private string? previous;
    private long nextWarning;
    private bool disposed;

    internal DutyCountdownMonitor(ToolboxPreferences preferences, IFramework framework, IClientState client,
        IDutyState duties, ICondition condition, IChatGui chat, IPluginLog log, IObjectTable objects, IDataManager data)
    {
        this.preferences = preferences;
        this.framework = framework;
        this.client = client;
        this.duties = duties;
        this.condition = condition;
        this.chat = chat;
        this.log = log;
        this.objects = objects;
        this.data = data;
        chat.LogMessage += OnMessage;
        framework.Update += Update;
    }

    internal string Status => status;
    internal long CurrentInstance => policy.CurrentInstance;

    private static unsafe float? ActiveSeconds()
    {
        var agent = AgentCountDownSettingDialog.Instance();
        return agent != null && agent->Active ? agent->TimeRemaining : null;
    }

    internal unsafe bool Preparing
    {
        get
        {
            var config = preferences.Current;
            if (!config.AllowCountdownPreparation || !config.PauseAutomationWhenSheathed ||
                !framework.IsInFrameworkUpdateThread || !Blocked || !policy.Counting) return false;
            try
            {
                if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
                    objects.LocalPlayer is not { Address: not 0, IsDead: false } player) return false;
                return policy.CanPrepare(config.WaitForFirstCountdown, config.AllowCountdownPreparation,
                    config.PauseAutomationWhenSheathed, ((Character*)player.Address)->IsWeaponDrawn, ActiveSeconds());
            }
            catch (Exception error) { FailClosed(error); return false; }
        }
    }

    // Called only for known automatic requests. Re-read the weapon and the
    // countdown at execution, and check the actual transformed action.
    internal unsafe bool AllowsSpell(uint id, bool adjusted = false)
    {
        if (!Preparing || id is 0 or >= 1_000_000) return false;
        try
        {
            allowed ??= CountdownActionPolicy.Build(data.GetExcelSheet<Lumina.Excel.Sheets.Action>());
            if (!adjusted)
            {
                var manager = ActionManager.Instance();
                if (manager == null || ActionManager.MemberFunctionPointers.GetAdjustedActionId == null) return false;
                id = manager->GetAdjustedActionId(id);
            }
            return allowed.Allows(id);
        }
        catch (Exception error) { FailClosed(error); return false; }
    }

    internal bool Blocked
    {
        get
        {
            if (disposed || !preferences.Current.WaitForFirstCountdown) return false;
            // A provider already loaded before us can run ahead of our Update.
            if (framework.IsInFrameworkUpdateThread)
            {
                try { Sync(); }
                catch (Exception error) { FailClosed(error); }
            }
            return holding;
        }
    }

    private void Sync()
    {
        var loggedIn = client.IsLoggedIn;
        var bound = loggedIn && (condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] ||
            condition[ConditionFlag.BoundByDuty95]);
        var changing = loggedIn && (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]);
        policy.Sync(loggedIn, bound, changing, loggedIn ? duties.ContentFinderCondition.RowId : 0,
            loggedIn ? client.TerritoryType : 0);
        holding = policy.Blocked(true);
    }

    private void OnMessage(ILogMessage message)
    {
        if (disposed || !DutyCountdownPolicy.Relevant(message.LogMessageId)) return;
        try
        {
            Sync();
            if (!policy.InDuty || policy.Complete) return;
            policy.Message(message.LogMessageId);
            holding = policy.Blocked(true);
            if (preferences.Current.WaitForFirstCountdown)
                log.Information("[等待首次倒数] 游戏消息 {Id}，等待 {Waiting}。", message.LogMessageId, holding);
        }
        catch (Exception error) { FailClosed(error); }
    }

    private unsafe void Update(IFramework sender)
    {
        if (disposed || sender.IsFrameworkUnloading) return;
        try
        {
            Sync();
            var enabled = preferences.Current.WaitForFirstCountdown;
            if (holding && enabled && !condition[ConditionFlag.BetweenAreas] && !condition[ConditionFlag.BetweenAreas51])
            {
                policy.Observe(ActiveSeconds());
            }
            status = !enabled ? "未开启，自动操作遵循原有设置。" :
                !policy.InDuty ? "当前不在副本内，进本后开始等待。" :
                policy.Complete ? "本次副本首次倒数已结束，自动操作遵循原有设置。" :
                Preparing ? "正在倒数，已拔刀。允许非攻击准备，自动攻击仍暂停。" :
                policy.Counting ? "倒数中，等待游戏确认倒数结束。" : "等待首次开怪倒数，自动操作暂停。";
            if (status == previous) return;
            if (enabled || previous != null) log.Information("[等待首次倒数] {State}", status);
            previous = status;
        }
        catch (Exception error) { FailClosed(error); }
    }

    private void FailClosed(Exception error)
    {
        holding = true;
        var now = Environment.TickCount64;
        if (now < nextWarning) return;
        nextWarning = now + 10000;
        status = "暂时无法核实副本倒数，开启等待时将暂停自动操作。";
        log.Warning("[等待首次倒数] 状态读取失败。{Error}", DiagnosticPrivacy.Error(error));
    }

    public void Dispose()
    {
        disposed = true;
        framework.Update -= Update;
        chat.LogMessage -= OnMessage;
    }
}
