using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static string? manualSave, separateSave, invalidSave, diagnosticSave, timingSave;
    private static int? manualTime;

    private static void DrawManualPriority(ToolboxPreferences? prefs, IDalamudPluginInterface? pi)
    {
        if (prefs == null) { ImGui.TextWrapped("等待手动技能设置服务。"); return; }
        var service = prefs.ManualActions;
        DrawCombatOption(prefs, service?.Status ?? "技能入口未就绪，未接管。", ToolboxHelp.ManualActions,
            "手动技能优先", static c => c.ManualActionPriority, static (c,v) => c.ManualActionPriority = v, ref manualSave);
        ImGui.TextWrapped("按键与宏优先，自动技能短暂停让。保留自动躲避、手动连招、悬崖保护和游戏原有的技能限制。");
        var time = manualTime ?? prefs.Current.ManualActionHoldMs;
        ImGui.TextUnformatted("手动操作保护时间");
        ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X, ImGui.GetFontSize() * 16));
        if (ImGui.SliderInt("##manualDelay", ref time, 250, 1500, "%d 毫秒", ImGuiSliderFlags.AlwaysClamp))
            manualTime = time;
        if (ImGui.IsItemDeactivatedAfterEdit() && manualTime.HasValue) SetManualTime(prefs, manualTime.Value);
        ToolboxHelp.SameLineIfFits(ImGui.GetFontSize() * 7);
        if (ImGui.SmallButton("恢复 850 毫秒")) SetManualTime(prefs, 850);
        if (timingSave != null) ImGui.TextWrapped(timingSave);
        DrawCombatOption(prefs, null, ToolboxHelp.SeparateManualQueue, "分开 Wrath 自动技能与 BMR 手动队列",
            static c => c.ManualSeparateQueue, static (c,v) => c.ManualSeparateQueue = v, ref separateSave);
        PluginNotice.Draw(pi, PluginNeed.Wrath, "分开 Wrath 自动技能与 BMR 手动队列", PluginNeed.Reborn);
        DrawCombatOption(prefs, null, ToolboxHelp.ManualInvalidTarget, "自动技能目标或状态无效时退避",
            static c => c.ManualGuardInvalidTargets, static (c,v) => c.ManualGuardInvalidTargets = v, ref invalidSave);
        DrawCombatOption(prefs, service?.DiagnosticStatus, ToolboxHelp.ManualDiagnostics, "手动技能诊断",
            static c => c.ManualActionDiagnostics, static (c,v) => c.ManualActionDiagnostics = v, ref diagnosticSave);
        ImGui.Separator();
        PluginNotice.Draw(pi, PluginNeed.Reborn, "BossMod Reborn 临时设置");
        if (service != null) service.Boss.Draw();
        else { ImGui.TextDisabled("未接入 BMR 临时设置。"); ToolboxHelp.Inline(ToolboxHelp.ManualBmr); }
    }

    private static void SetManualTime(ToolboxPreferences prefs, int ms)
    {
        try { prefs.Update(c => c.ManualActionHoldMs = ms); timingSave = null; }
        catch (Exception ex) { timingSave = $"保存失败，保留原设置。{DiagnosticPrivacy.Error(ex)}"; }
        finally { manualTime = null; }
    }
}
