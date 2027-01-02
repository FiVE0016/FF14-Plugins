using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static void DrawCrystalAreaLayout(ToolboxPreferences prefs)
    {
        var locked = prefs.Current.PvpCrystalAreaLocked;
        if (ToolboxUi.Toggle("锁定水晶冲突大地图", ref locked))
            SaveCrystalLayout(prefs, cfg => cfg.PvpCrystalAreaLocked = locked);
        ToolboxHelp.Inline(ToolboxHelp.MapTopics.CrystalLayout);
        if (ImGui.Button("恢复大图位置和大小"))
            SaveCrystalLayout(prefs, static cfg =>
            {
                cfg.PvpCrystalAreaSize = 0;
                cfg.PvpCrystalAreaX = cfg.PvpCrystalAreaY = 0;
            });
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("恢复水晶冲突大图的默认布局，保留锁定状态。");
        CombatNote("解锁后拖动全图移动窗口，拖右下角调整大小。放大后拖动平移视野，双击还原全图。");
    }

    internal static string? SaveCrystalLayout(ToolboxPreferences prefs, Action<Configuration> change)
    {
        try
        {
            prefs.Update(change);
            return pvpMapSaveError = null;
        }
        catch (Exception ex)
        {
            return pvpMapSaveError = $"大图布局保存失败，仍沿用原设置。{DiagnosticPrivacy.Error(ex)}";
        }
    }
}
