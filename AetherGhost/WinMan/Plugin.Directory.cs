using System.Numerics;
using Dalamud.Bindings.ImGui;
using static LocalToolkit.WinMan.GhostUi;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private List<ToolSections.Section>? visibleSections;
    private Action<List<ToolSections.Section>, bool>? directoryRenderer;

    private void RegisterDiagnostics()
    {
        maintenance.Add("重复功能", DrawOverlaps);
        maintenance.Add("最近事件", DrawStatusPanels);
#if JOURNAL
        maintenance.Add("故障回放", DrawJourneyCenter);
#endif
        maintenance.Add("内存诊断", () => MaintenancePanel.DrawMemoryDiagnostics(preferences));
        maintenance.Add("窗口诊断", DrawWindowDiagnostics,
            visible: () => error == null && manager is { Ready: true, Error: null });
    }

    private void DrawDirectoryPage(Action? render)
    {
        if (render == null) { ImGui.TextWrapped("等待功能模块就绪。"); return; }
        var previous = ToolboxUi.Directory;
        ToolboxUi.Directory = directoryRenderer ??= DrawDirectory;
        try { render(); }
        finally { ToolboxUi.Directory = previous; }
    }

    private void DrawDirectory(List<ToolSections.Section> entries, bool combat)
    {
        var visible = visibleSections ??= [];
        visible.Clear();
        foreach (var entry in entries)
        {
            if (combat && ToolLink.CombatHome(entry.Title) != page) continue;
            if (entry.Visible?.Invoke() != false) visible.Add(entry);
        }
        if (visible.Count == 0) { ImGui.TextWrapped("本页功能暂未就绪。"); return; }

        // Preserve the existing landing panel for active maintenance mode.
        var wanted = Selected ?? visible.Find(static s => s.Expanded?.Invoke() == true)?.Title ?? page switch
        {
            ToolPage.Combat => "收刀暂停",
            ToolPage.Support => "复活统一管理",
            ToolPage.Mobility => "智能位移避险",
            ToolPage.Maintenance => "内存诊断",
            _ => null,
        };
        var index = 0;
        var found = false;
        for (var i = 0; i < visible.Count; i++)
        {
            if (visible[i].Title != wanted) continue;
            index = i;
            found = true;
            break;
        }
        if (!found && ToolboxUi.Jump?.Header is { } missing)
            ImGui.TextWrapped($"「{missing}」暂未就绪，已显示可用设置。");
        (selections ??= [])[page] = visible[index].Title;

        var area = ImGui.GetContentRegionAvail();
        var wide = area.X >= 44 * Em && area.Y >= 20 * Em;
        var picked = wide ? DrawDirectoryList(visible, index, area) : DrawDirectoryPicker(visible, index);
        if (picked != index)
        {
            Remember();
            selections[page] = visible[picked].Title;
            ToolboxUi.Jump = null;
        }

        var current = visible[picked];
        ImGui.PushID(current.Title);
        try
        {
            // Each feature keeps its own scroll and control state. The directory stays in view.
            var show = ImGui.BeginChild("##detail", Vector2.Zero, false);
            try
            {
                if (!show) return;
                if (ToolboxUi.Jump != null) ImGui.SetScrollY(0);
                if (wide)
                {
                    SectionLine(current.Title, true);
                    ImGui.Spacing();
                }
                if (DrawRelated(current.Title)) return;
                ImGui.Separator();
                ImGui.Spacing();
                current.Body();
            }
            finally { ImGui.EndChild(); }
        }
        finally { ImGui.PopID(); }
    }

    private static int DrawDirectoryList(List<ToolSections.Section> rows, int selected, Vector2 area)
    {
        var f = Em;
        var picked = selected;
        var show = ImGui.BeginChild("##features", new Vector2(13.2f * f, 0), false);
        try
        {
            if (show)
            {
                var width = Math.Max(1, ImGui.GetContentRegionAvail().X - 2);
                var spacing = ImGui.GetStyle().ItemSpacing.Y;
                var height = Math.Clamp((area.Y - spacing * (rows.Count - 1) - 2) / rows.Count, 1.96f * f, 3.5f * f);
                var size = new Vector2(width, height);
                var draw = ImGui.GetWindowDrawList();
                for (var i = 0; i < rows.Count; ++i)
                {
                    var title = rows[i].Title;
                    var p = ImGui.GetCursorScreenPos();
                    var active = selected == i;
                    if (Hit("##feature" + title, size)) picked = i;
                    if (active && ToolboxUi.Jump != null) ImGui.SetScrollHereY(.45f);
                    var hovered = ImGui.IsItemHovered() || ImGui.IsItemFocused();
                    if (active || hovered) draw.AddRectFilled(p, p + size, active ? ImGui.GetColorU32(ToolboxUi.Selected) : Light, .23f * f);
                    else draw.AddLine(p + new Vector2(.5f * f, height), p + size - new Vector2(.55f * f, 0), Line);
                    var hint = Guide.Entries.GetValueOrDefault(title)?.Hint;
                    var twoLines = height >= 2.7f * f && !string.IsNullOrEmpty(hint);
                    var x = p.X + f * .72f;
                    var w = width - 1.08f * f;
                    if (active) draw.AddRectFilled(p + new Vector2(0, height * .23f),
                        p + new Vector2(.17f * f, height * .77f), Ice, 2);
                    Label(new(x, p.Y + height * (twoLines ? .33f : .5f)), title,
                        active ? Ice : hovered ? White : Text, w);
                    if (twoLines) Label(new(x, p.Y + height * .72f), hint!, Muted, w);
                    if (hovered && (ImGui.CalcTextSize(title).X > w || !twoLines ||
                        hint != null && ImGui.CalcTextSize(hint).X > w))
                        ImGui.SetTooltip(string.IsNullOrEmpty(hint) ? title : title + "\n" + hint);
                }
            }
        }
        finally { ImGui.EndChild(); }
        ImGui.SameLine();
        return picked;
    }

    private static int DrawDirectoryPicker(List<ToolSections.Section> rows, int selected)
    {
        var picked = selected;
        var title = rows[selected].Title;
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemWidth(width > 30 * Em ? 14 * Em : -1);
        if (ImGui.BeginCombo("##features", title, ImGuiComboFlags.HeightLarge))
        {
            try
            {
                for (var i = 0; i < rows.Count; i++)
                {
                    if (ImGui.Selectable(rows[i].Title, i == selected)) picked = i;
                    if (i == selected) ImGui.SetItemDefaultFocus();
                }
            }
            finally { ImGui.EndCombo(); }
        }
        if (width > 30 * Em && Guide.Entries.GetValueOrDefault(title)?.Hint is { } hint)
        {
            ImGui.SameLine();
            ImGui.TextDisabled(hint);
        }
        return picked;
    }
}
