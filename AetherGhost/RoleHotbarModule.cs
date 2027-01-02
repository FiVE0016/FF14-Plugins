using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using static FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureHotbarModule;
using Prepare = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureHotbarModule.Delegates.PrepareSlotForRender;

namespace LocalToolkit;

internal sealed unsafe class RoleHotbarModule : IDisposable
{
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPlayerState player;
    private readonly ICondition condition;
    private readonly IGameInteropProvider interop;
    private readonly IPluginLog log;
    private readonly RoleHotbarSlots slots;
    private Hook<Prepare>? render;
    private long nextCheck;
    private bool active, failed, requested, loggedIcon;
    private int disposed;
    private (uint Job, int Match, int Changed, int Missing)? reported;
    internal ToolboxPreferences Preferences { get; }
    internal RoleActionCatalog Catalog { get; }
    internal uint Job { get; private set; }
    internal int Level { get; private set; }
    internal string Status { get; private set; } = "等待角色和热键栏就绪。";

    internal RoleHotbarModule(ToolboxPreferences preferences, IFramework framework, IClientState client,
        IPlayerState player, ICondition condition, IGameInteropProvider interop, IDataManager data, IPluginLog log)
    {
        Preferences = preferences;
        this.framework = framework;
        this.client = client;
        this.player = player;
        this.condition = condition;
        this.interop = interop;
        this.log = log;
        Catalog = RoleActionCatalog.Build(data.GetExcelSheet<Lumina.Excel.Sheets.Action>());
        Catalog.CraftActions = data.GetExcelSheet<Lumina.Excel.Sheets.CraftAction>();
        slots = new(Catalog);
        if (Catalog.Groups.Count == 0) throw new InvalidOperationException("无法核对职能技能组。");
        framework.Update += Update;
    }

    private void Update(IFramework _)
    {
        if (Volatile.Read(ref disposed) != 0 || framework.IsFrameworkUnloading) return;
        var enabled = Preferences.Current.AdaptRoleActions;
        var now = Environment.TickCount64;
        if (now < nextCheck && enabled == requested) return;
        requested = enabled;
        nextCheck = now + 150;
        try
        {
            if (!enabled)
            {
                failed = false;
                if (active) Restore();
                Status = Preferences.Current.AdaptRoleActions ? "安装与更新模式中，暂用原版热键栏。" : "已关闭，沿用原版热键栏。";
                return;
            }
            if (failed) return;
            if (!client.IsLoggedIn || !player.IsLoaded || client.IsPvP)
            {
                if (active) Restore();
                Status = client.IsPvP ? "PvP 热键栏保持原样。" : "等待角色登录。";
                return;
            }
            if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
                condition[ConditionFlag.LoggingOut] || condition[ConditionFlag.OccupiedInCutSceneEvent]) return;
            var module = RaptureHotbarModule.Instance();
            var job = player.ClassJob.RowId;
            // Use the learned level. The game decides availability under level sync.
            var level = player.Level;
            if (module == null || !module->ModuleReady || module->UIModule == null || module->PvPHotbarsActive ||
                job == 0 || job != module->ActiveHotbarClassJobId || level <= 0)
            {
                Status = "等待职业与热键栏同步。";
                reported = null;
                Job = 0;
                return;
            }
            if (HotbarSlot.MemberFunctionPointers.Set == null) throw new NotSupportedException();
            if (job == 36)
            {
                var manager = ActionManager.Addresses.Instance.Value == 0 ? null : ActionManager.Instance();
                Catalog.SetBlueMagic(manager == null ? [] : manager->BlueMageActions);
            }
            active = true;
            if (!slots.Apply(module, job, level, true)) return;
            Job = job;
            Level = level;
            if (slots.Missing > 0)
            {
                var address = RaptureHotbarModule.Addresses.PrepareSlotForRender.Value;
                if (address == 0) throw new NotSupportedException();
                render ??= interop.HookFromAddress<Prepare>(address, PrepareSlot);
                if (!render.IsEnabled) render.Enable();
            }
            else if (render?.IsEnabled == true) render.Disable();
            if (!loggedIcon && slots.DrewPlaceholder)
            {
                loggedIcon = true;
                log.Information("[职能热键] 已向游戏热键栏输出原生「目标·禁止」图标。");
            }
            var state = (job, slots.Matched, slots.Replaced, slots.Missing);
            if (reported == state) return;
            reported = state;
            Status = $"识别 {Catalog.Groups.Count} 组 · 当前职业匹配 {slots.Matched} 格，其中切换 {slots.Replaced} 格 · 禁止占位 {slots.Missing} 格";
            log.Information("[职能热键] 职业 {Job}，{Summary}", job, Status);
        }
        catch (Exception error)
        {
            failed = true;
            Restore();
            Status = "职能技能切换暂停。可关闭后重新开启。";
            log.Warning("[职能热键] 已暂停。{Error}", DiagnosticPrivacy.Error(error));
        }
    }

    private void PrepareSlot(RaptureHotbarModule* module, HotbarSlot* slot, HotbarUIIntermediate* output)
    {
        render!.Original(module, slot, output);
        if (active && Volatile.Read(ref disposed) == 0) slots.Filter(module, slot, output);
    }

    private void Restore()
    {
        active = false;
        reported = null;
        Job = 0;
        try
        {
            if (client.IsLoggedIn && player.IsLoaded && !framework.IsFrameworkUnloading)
            {
                var module = RaptureHotbarModule.Instance();
                if (module != null && module->UIModule != null)
                    slots.Apply(module, module->ActiveHotbarClassJobId, 0, false);
            }
        }
        catch (Exception error) { log.Warning("[职能热键] 恢复工作栏失败。{Error}", DiagnosticPrivacy.Error(error)); }
        finally
        {
            slots.Reset();
            try { if (render?.IsEnabled == true) render.Disable(); }
            catch (Exception error) { log.Warning("[职能热键] 关闭占位图标失败。{Error}", DiagnosticPrivacy.Error(error)); }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        framework.Update -= Update;
        void Stop()
        {
            try { Restore(); }
            finally { render?.Dispose(); }
        }
        if (framework.IsInFrameworkUpdateThread || framework.IsFrameworkUnloading) Stop();
        else _ = framework.RunOnFrameworkThread(Stop);
    }
}
