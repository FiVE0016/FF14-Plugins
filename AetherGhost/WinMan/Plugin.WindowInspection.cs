using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private List<InspectedWindow> inspected = [];
    private readonly HashSet<string> inspectedPlugins = new(StringComparer.OrdinalIgnoreCase);
    private WindowKind inspectionKind;
    private string inspectionQuery = "";
    private bool offscreenOnly, inspectNested;
    private double nextInspection;
    private string? radarNotice;

    private void ResetWindowInspection()
    {
        inspectionKind = WindowKind.All;
        offscreenOnly = inspectNested = false;
        inspectionQuery = "";
        radarNotice = null;
        nextInspection = 0;
    }

    private void RefreshWindowInspection()
    {
        nextInspection = ImGui.GetTime() + 0.4;
        var plugins = new List<RestoreMatch.PluginName>();
        inspectedPlugins.Clear();
        try
        {
            foreach (var p in pi.InstalledPlugins)
            {
                if (p == null || !p.IsLoaded) continue;
                inspectedPlugins.Add(p.InternalName);
                plugins.Add(new(p.InternalName, p.Name));
            }
        }
        catch (Exception)
        {
            // The plugin list can be replaced during a hot reload. Keep the
            // read-only window scan available but don't guess a radar handler.
            inspectedPlugins.Clear();
            plugins.Clear();
        }
        inspected = manager!.InspectWindows(plugins);
    }

    private void DrawWindowInspector(bool ready)
    {
        if (!ready) { ImGui.TextWrapped("窗口管理就绪后即可检查当前显示的窗口。"); return; }
        if (ImGui.GetTime() >= nextInspection) RefreshWindowInspection();
        if (ImGui.Button("扫描屏幕外窗口"))
        {
            ResetWindowInspection();
            offscreenOnly = true;
            RefreshWindowInspection();
        }
        ToolboxHelp.SameLineIfFits(ImGui.GetFontSize() * 9);
        if (ImGui.Button("显示全部")) { ResetWindowInspection(); RefreshWindowInspection(); }
        ToolboxHelp.SameLineIfFits(ImGui.GetFontSize() * 11);
        ImGui.Checkbox("包含内部子区域", ref inspectNested);
        ImGui.SetNextItemWidth(Math.Min(Math.Max(ImGui.GetContentRegionAvail().X, 1), ImGui.GetFontSize() * 35));
        ImGui.InputTextWithHint("##inspection", "搜索窗口、所属插件、标识或排除原因", ref inspectionQuery, 120);
        var visible = inspected.Where(w => (inspectNested || !w.Nested) && (!offscreenOnly || w.Offscreen)
            && w.Matches(inspectionQuery.Trim())).ToList();

        void Filter(WindowKind key, string label)
        {
            int count = key == WindowKind.All ? visible.Count : visible.Count(w => w.Kind == key);
            string text = $"{label}  {count}###WindowFilter{key}";
            if (key != WindowKind.All) ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(text, hideTextAfterDoubleHash: true).X + ImGui.GetFontSize());
            if (ToolboxUi.Tab(text, inspectionKind == key)) inspectionKind = key;
        }
        Filter(WindowKind.All, offscreenOnly ? "屏幕外" : "全部");
        Filter(WindowKind.Available, "可托管");
        Filter(WindowKind.Floating, "独立悬浮");
        Filter(WindowKind.Layer, "特殊图层");
        Filter(WindowKind.Managed, "已托管");
        if (inspectionKind != WindowKind.All) visible.RemoveAll(w => w.Kind != inspectionKind);
        ImGui.Separator();
        if (offscreenOnly)
        {
            var targets = visible.Where(w => w.CanCenter).ToArray();
            if (targets.Length > 0 && ImGui.Button($"复位本页可移动窗口（{targets.Length}）"))
            {
                radarNotice = null;
                manager!.CenterWindows(targets, true);
                nextInspection = 0;
            }
            ImGui.TextWrapped("包含部分越界和完全离屏的窗口。批量复位只移动列表中的独立可移动窗口。组合请在「窗口与组合」复位，锁定雷达请单独复位。");
        }
        else
            ImGui.TextWrapped("列出当前卫月窗口。定位会描边 3 秒。插件可固定窗口位置，名称匹配仅供参考。游戏原生界面和直接绘制的图形没有独立卫月窗口。");
        if ((radarNotice ?? manager!.InspectionResult) is { } notice)
            ImGui.TextColored(ToolboxUi.Accent, notice);
        ImGui.BeginChild("##WindowInspectorRows", new Vector2(0, Math.Max(ImGui.GetFrameHeightWithSpacing() * 5, ImGui.GetContentRegionAvail().Y)), true);
        try
        {
            if (visible.Count == 0) ImGui.TextWrapped(offscreenOnly
                ? "当前范围中没有发现越界窗口。窗口正在显示时再扫描一次。" : "当前范围内没有匹配窗口。可清除筛选条件，或在目标窗口显示时再检查。");
            foreach (var row in visible) DrawInspectionRow(row);
            if (!offscreenOnly && inspectionKind is WindowKind.All or WindowKind.Layer) DrawLayerReferences();
        }
        finally { ImGui.EndChild(); }
    }

    private void DrawInspectionRow(InspectedWindow w)
    {
        ImGui.PushID(unchecked((int)w.Id));
        try
        {
            ImGui.TextColored(ToolboxUi.Accent, w.Category);
            ImGui.SameLine();
            ImGui.PushTextWrapPos(0);
            try
            {
                ImGui.TextUnformatted($"{w.Title}  ·  {w.Owner}");
                if (ImGui.IsItemHovered())
                {
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted(w.Name);
                    ImGui.EndTooltip();
                }
                var r = w.Bounds;
                string status = w.Hidden ? "暂时隐藏" : w.Edge switch
                {
                    VisibilityEdge.Outside => "完全离屏",
                    VisibilityEdge.Clipped => "部分越界",
                    VisibilityEdge.Unknown => "位置未知",
                    _ => "屏幕内",
                };
                ImGui.TextUnformatted(w.Id == 0 ? w.Reason :
                    $"{status}   ({r.X:F0}, {r.Y:F0})   {r.Width:F0} × {r.Height:F0}   {w.Reason}");
            }
            finally { ImGui.PopTextWrapPos(); }
            if (w.Id != 0 && (!w.Hidden || w.Kind == WindowKind.Managed))
            {
                if (ImGui.SmallButton(w.Kind == WindowKind.Managed ? "转到标签" : "定位"))
                {
                    radarNotice = null;
                    manager!.MarkWindow(w);
                }
                if (w.CanCenter)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("移回游戏中央"))
                    {
                        radarNotice = null;
                        manager!.CenterWindows([w], false);
                        nextInspection = 0;
                    }
                }
            }
            if (w.Kind == WindowKind.Available && (!w.Hidden || w.IsRadar))
            {
                if (!w.Hidden) ImGui.SameLine();
                if (ImGui.SmallButton("新建组合")) manager!.Import(w.Id);
            }
            if (w.IsRadar)
            {
                if (ImGui.SmallButton("雷达居中并恢复 1 倍缩放")) RunRadarCommand("/bmr radar reset");
                ToolboxHelp.SameLineIfFits(ImGui.GetFontSize() * 10);
                if (ImGui.SmallButton("打开 BMR 设置")) RunRadarCommand("/bmr");
                ImGui.TextWrapped("保留缩放时，请在 BMR 设置暂时解锁雷达，拖到所需位置再锁定。");
            }
            ImGui.Separator();
        }
        finally { ImGui.PopID(); }
    }

    private void RunRadarCommand(string command)
    {
        radarNotice = "未能确认雷达来源，请检查 BossMod Reborn 的加载状态。";
        try
        {
            var bosses = pi.InstalledPlugins.Where(p => p != null && p.IsLoaded && p.InternalName is "BossMod" or "BossModReborn").ToArray();
            if (bosses.Length != 1 || bosses[0].InternalName != "BossModReborn") return;
            radarNotice = !commands.ProcessCommand(command) ? "BMR 命令未执行，请在原插件内调整。"
                : command == "/bmr" ? "已请求打开 BMR 设置。" : "已请求 BMR 重置雷达位置和缩放，下次绘制时生效。";
        }
        catch (Exception) { radarNotice = "BMR 当前不可用，请稍后重试。"; }
    }

    private void DrawLayerReferences()
    {
        bool started = false;
        void Reference(string id, string label)
        {
            if (!inspectedPlugins.Contains(id) || (!label.Contains(inspectionQuery.Trim(), StringComparison.OrdinalIgnoreCase)
                && !id.Contains(inspectionQuery.Trim(), StringComparison.OrdinalIgnoreCase))) return;
            if (!started)
                ImGui.TextWrapped("直接绘制的图层 · 以下是已加载插件的功能参考。无法判定当前是否绘制，不计入上方窗口数。");
            started = true;
            ImGui.TextWrapped(label);
        }
        Reference("LocalToolkit", "AETHER GHOST · 市场价格提示、热键栏辅助");
        Reference("Dredgen", "DREDGEN · 雷达和地图图形");
        Reference("WrathCombo", "Wrath Combo · 推荐目标高亮边框");
        Reference("AutoHook", "AutoHook · 海钓鱼点标记");
        Reference("MappingTheRealm", "MappingTheRealm · 场景调试图形");
    }
}
