using System.Numerics;
using Dalamud.Bindings.ImGui;
using MapHelp = LocalToolkit.ToolboxHelp.MapTopics;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static (uint Id, int Frame, float Value) pvpMapDraft;
    private static string? pvpMapSaveError;

    // The tactics page and the full map's settings popup share the same controls.
    internal static void DrawMapSettings(ToolboxPreferences prefs)
    {
        ImGui.PushID("DredgenMapSettings");
        try
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(ToolboxUi.Accent, "PvP 地图接管");
            ToolboxHelp.Inline(ToolboxHelp.PvpMapControls);
            ImGui.Separator();
            DrawMapSwitches(prefs);
            var cfg = prefs.Current;
            if (cfg.PvpMap.ReplaceMinimap && !cfg.WantsTacticalMinimap)
                ImGui.TextWrapped("小地图仍用原版。需在「战术地图」同时开启「战术地图浮层」与「显示战术浮层」。");
            ImGui.Spacing();
            CombatSection("视角与切换");
            MapToggle(prefs, "大地图跟随镜头", MapHelp.LargeFollow, prefs.Current.PvpMap.LargeFollowCamera,
                static (s, v) => s with { LargeFollowCamera = v });
            if (prefs.Current.PvpMap.LargeFollowCamera)
                CombatNote($"角色保持在可见地图中央，镜头前方朝上。按住 {cfg.NorthUpKey.Label} 可临时回正插旗。");
            MapToggle(prefs, "小地图旁显示切换键", MapHelp.SwitchButton, prefs.Current.PvpMap.SwitchButton,
                static (s, v) => s with { SwitchButton = v });
            CombatNote($"按住 {cfg.OriginalMapKey.Label} 暂看原图。加减键之间的双向箭头可切换两种地图。");
            MapHotbarButton.DrawSettings();

            ImGui.Spacing();
            CombatSection("小地图");
            ImGui.TextWrapped(MinimapLayerLink.Current switch
            {
                3 => "跟随 AETHER GHOST · 始终置顶",
                4 => "跟随 AETHER GHOST · 原版机制",
                5 or 6 => "跟随 AETHER GHOST · 始终置底",
                _ => "使用本地地图层级。启用 AETHER GHOST 后自动跟随其小地图设置。",
            });
            CombatNote("水晶冲突独立雷达支持悬停滚轮和加减按钮。其他模式沿用原版缩放，未读到缩放时使用备用范围。");
            DrawMinimapSettings(prefs);
            DrawCrystalSettings(prefs);
            ImGui.Spacing();
            CombatSection("水晶冲突 · 大小地图");
            DrawCrystalAreaLayout(prefs);
            MapToggle(prefs, "水晶占领圆环", MapHelp.CrystalCapture, prefs.Current.PvpMap.CrystalCapture,
                static (s, v) => s with { CrystalCapture = v });
            MapToggle(prefs, "水晶路线、战术点和终点", MapHelp.CrystalRoute, prefs.Current.PvpMap.CrystalRoute,
                static (s, v) => s with { CrystalRoute = v });
            CombatNote("绿色实线表示无人，绿色圆点表示争夺。单方占领用敌我颜色。菱形是战术点，双框方块是终点。");
            ImGui.Spacing();
            CombatSection("大型战场");
            CombatNote("远处人员为空心标记，未知阵营显示灰色。出生保护区按实际范围半透明染色，归属不明时显示灰色。");
            MapToggle(prefs, "记录前线位置诊断", MapHelp.FieldDiagnostics, prefs.Current.PvpMap.FieldDiagnostics,
                static (s, v) => s with { FieldDiagnostics = v });
            MapToggle(prefs, "显示战场标记与远处人员", MapHelp.FieldMarkers, prefs.Current.PvpMap.FieldMarkers,
                static (s, v) => s with { FieldMarkers = v });
            MapSlider(prefs, "据点线宽与节点大小", MapHelp.SiteScale, prefs.Current.PvpMap.SiteScale,
                35, 100, true, static (s, v) => s with { SiteScale = (int)v }, "%d%%");
            ResourceLegend(prefs.Current.PvpMap, prefs.Current.PvpRadarColors);
            MapToggle(prefs, "显示实际踩点位置", MapHelp.ControlAreas, prefs.Current.PvpMap.ControlAreas,
                static (s, v) => s with { ControlAreas = v });
            MapToggle(prefs, "显示小地图视野边界", MapHelp.ShowFootprint, prefs.Current.PvpMap.ShowFootprint,
                static (s, v) => s with { ShowFootprint = v });
            ToolboxUi.Section("地形与线宽");
            DrawTerrainSettings(prefs);
            ImGui.TextWrapped("缩小地图时等高线自动变稀，下层虚线可能隐藏。放大后可查看更多细节。");
            ImGui.TextWrapped("拖动滑条、在右侧直接输入，或按住 Ctrl 点击滑条。松开、回车或移开输入焦点后保存。");
            ImGui.BeginGroup();
            try
            {
                if (ImGui.Button("恢复地图默认值"))
                {
                    pvpMapDraft = default;
                    // The player height controls live with the radar, with their own reset.
                    var current = prefs.Current.PvpMap;
                    var defaults = PvpMapSettings.Default with
                    {
                        TriangleAbove = current.TriangleAbove, TriangleBelow = current.TriangleBelow
                    };
                    if (current != defaults) SaveMap(prefs, defaults, static (_, value) => value);
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("恢复接管选择、水晶圆环与路线、小地图范围与形状、信息栏位置和间距、地形图层和线宽。保留雷达、音效和自动循环设置。");
                ToolboxHelp.Inline(MapHelp.Reset);
            }
            finally { ImGui.EndGroup(); }
            if (pvpMapSaveError != null) ImGui.TextWrapped(pvpMapSaveError);
        }
        finally { ImGui.PopID(); }
    }

    private static void ResourceLegend(PvpMapSettings settings, PvpRadarColors colors)
    {
        var unit = ImGui.GetFontSize();
        var size = Math.Clamp(unit * .72f, 7, 18) * settings.SiteScale / 100f;
        var large = PvpWorldMap.ResourceRadius(554, 'A', size);
        var height = Math.Max(large * 2 + 5, unit);
        void Sample(string label, uint zone, char rank, uint ink, float fraction)
        {
            var radius = PvpWorldMap.ResourceRadius(zone, rank, size);
            var gap = radius * 2 + .5f * unit;
            var width = ImGui.CalcTextSize(label).X + gap + .5f * unit;
            ToolboxHelp.SameLineIfFits(width);
            var start = ImGui.GetCursorScreenPos();
            var draw = ImGui.GetWindowDrawList();
            PvpWorldMap.DrawResourceRing(draw, start + new Vector2(radius + 2, height * .5f), radius,
                Math.Clamp(.95f + size * .065f, 1.15f, 1.7f), fraction, ink, colors.NeutralSite);
            DredgenTheme.Label(draw, start + new Vector2(gap, (height - unit) * .5f), ImGui.GetColorU32(ImGuiCol.Text), label);
            ImGui.Dummy(new Vector2(width, height));
        }
        var spawn = ImGui.GetCursorScreenPos();
        PvpWorldMap.DrawSpawnRing(ImGui.GetWindowDrawList(), spawn + new Vector2(6, height * .5f), colors.UpcomingSite);
        DredgenTheme.Label(ImGui.GetWindowDrawList(), spawn + new Vector2(15, (height - unit) * .5f),
            ImGui.GetColorU32(ImGuiCol.Text), "刷新点");
        ImGui.Dummy(new Vector2(15 + ImGui.CalcTextSize("刷新点").X + .5f * unit, height));
        Sample("大冰余 75%", 554, 'A', colors.NeutralSite, .75f);
        Sample("小冰余 25%", 554, 'B', colors.NeutralSite, .25f);
        Sample("已占 50%", 888, 'A', colors.Maelstrom, .5f);
        CombatNote("图例中实线表示资源余量或已占进度，圆点表示已消耗或尚未占领的部分。");
    }

    private static void DrawMapSwitches(ToolboxPreferences prefs)
    {
        MapToggle(prefs, "接管原版大地图", MapHelp.Large, prefs.Current.PvpMap.ReplaceMap,
            static (s, v) => s with { ReplaceMap = v });
        MapToggle(prefs, "接管原版小地图", MapHelp.Mini, prefs.Current.PvpMap.ReplaceMinimap,
            static (s, v) => s with { ReplaceMinimap = v });
    }

    private static readonly string[] MiniInfoSides = ["自动", "上方", "下方", "左侧", "右侧"];

    internal static void StepCrystalRange(ToolboxPreferences prefs, bool closer, int steps = 1)
    {
        var old = prefs.Current.PvpMap.CrystalRange;
        var next = old;
        for (var i = 0; i < Math.Min(steps, 12); i++) next = PvpCrystalAnchor.Step(next, closer);
        if (next != old) prefs.SetCrystalRange(next, Environment.TickCount64);
    }

    private static void DrawCrystalSettings(ToolboxPreferences prefs)
    {
        MapToggle(prefs, "水晶冲突独立小地图", MapHelp.Crystal, prefs.Current.PvpMap.CrystalIndependent,
            static (s, v) => s with { CrystalIndependent = v });
        if (!prefs.Current.PvpMap.CrystalIndependent) return;
        MapToggle(prefs, "悬停滚轮缩放", MapHelp.CrystalWheel, prefs.Current.PvpMap.CrystalWheel,
            static (s, v) => s with { CrystalWheel = v });
        MapSlider(prefs, "水晶冲突视野半径", MapHelp.CrystalRange, prefs.Current.PvpMap.CrystalRange,
                PvpMapSettings.RangeMin, PvpMapSettings.RangeMax, true, static (s, v) => s with { CrystalRange = (int)v });
    }

    private static void DrawMinimapSettings(ToolboxPreferences prefs)
    {
        var square = prefs.Current.PvpMap.SquareMinimap;
        var available = ImGui.GetContentRegionAvail().X;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var half = MathF.Floor((available - gap) * .5f);
        var cell = MathF.Min(half < 5 * ImGui.GetFontSize() ? available : half, 8 * ImGui.GetFontSize());
        var width = MathF.Max(1, cell - ToolboxHelp.InlineWidth);
        if (ToolboxUi.Tab("圆形", !square, width) && square)
            SaveMap(prefs, false, static (s, v) => s with { SquareMinimap = v });
        ToolboxHelp.Inline(MapHelp.Circle);
        ToolboxHelp.SameLineIfFits(cell);
        if (ToolboxUi.Tab("方形", square, width) && !square)
            SaveMap(prefs, true, static (s, v) => s with { SquareMinimap = v });
        ToolboxHelp.Inline(MapHelp.Square);
        var side = (int)prefs.Current.PvpMap.MinimapInfoSide;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("信息栏位置");
        ToolboxHelp.Inline(MapHelp.Side);
        ToolboxHelp.SameLineIfFits(cell);
        ImGui.SetNextItemWidth(MathF.Max(1, cell));
        if (ImGui.BeginCombo("##信息栏位置", MiniInfoSides[side]))
        {
            try
            {
                for (var i = 0; i < MiniInfoSides.Length; ++i)
                    if (ImGui.Selectable(MiniInfoSides[i], i == side) && i != side)
                        SaveMap(prefs, (PvpMinimapInfoSide)i, static (s, v) => s with { MinimapInfoSide = v });
            }
            finally { ImGui.EndCombo(); }
        }
        MapSlider(prefs, "信息栏间距", MapHelp.Gap, prefs.Current.PvpMap.MinimapInfoGap,
            0, PvpMapSettings.MaxInfoGap, true, static (s, v) => s with { MinimapInfoGap = (int)v }, "%d px");
        ImGui.TextWrapped("自动沿用紧凑布局。指定方向后，信息从小地图向外增加。空间不足时压缩额外间距、折行或临时换边。");
        MapSlider(prefs, "备用小地图范围", MapHelp.Range, prefs.Current.PvpMap.MinimapRange,
            PvpMapSettings.RangeMin, PvpMapSettings.RangeMax, true, static (s, v) => s with { MinimapRange = (int)v });
    }

    private static void DrawTerrainSettings(ToolboxPreferences prefs)
    {
        var map = prefs.Current.PvpMap;
        var start = ImGui.GetCursorPosX();
        var column = Math.Min(14 * ImGui.GetFontSize(), ImGui.GetContentRegionAvail().X * .5f);
        var inline = column >= 8 * ImGui.GetFontSize() + ToolboxHelp.InlineWidth + ImGui.GetStyle().ItemSpacing.X;
        MapToggle(prefs, "等高线", MapHelp.Contours, map.ShowContours, static (s, v) => s with { ShowContours = v });
        if (inline) ImGui.SameLine(start + column);
        MapToggle(prefs, "下层虚线", MapHelp.Lower, map.ShowLower, static (s, v) => s with { ShowLower = v });
        MapToggle(prefs, "边界线", MapHelp.Boundary, map.ShowBoundaries, static (s, v) => s with { ShowBoundaries = v });
        if (inline) ImGui.SameLine(start + column);
        MapToggle(prefs, "悬崖线", MapHelp.Cliff, map.ShowCliffs, static (s, v) => s with { ShowCliffs = v });

        MapSlider(prefs, "等高距", MapHelp.Interval, map.ContourInterval, PvpMapSettings.IntervalMin,
            PvpMapSettings.IntervalMax, true, static (s, v) => s with { ContourInterval = (int)v });
        void Width(string label, HelpTopic topic, float value, Func<PvpMapSettings, float, PvpMapSettings> write) =>
            MapSlider(prefs, label, topic, value, PvpMapSettings.WidthMin, PvpMapSettings.WidthMax, false, write);
        Width("普通等高线", MapHelp.MinorWidth, map.LineWidth, static (s, v) => s with { LineWidth = v });
        Width("主等高线", MapHelp.MajorWidth, map.MajorWidth, static (s, v) => s with { MajorWidth = v });
        Width("边界线宽", MapHelp.BoundaryWidth, map.BoundaryWidth, static (s, v) => s with { BoundaryWidth = v });
        Width("悬崖线宽", MapHelp.CliffWidth, map.CliffWidth, static (s, v) => s with { CliffWidth = v });
    }

    private static void MapToggle(ToolboxPreferences prefs, string label, HelpTopic topic, bool value,
        Func<PvpMapSettings, bool, PvpMapSettings> change)
    {
        if (ToolboxUi.Toggle(label, ref value)) SaveMap(prefs, value, change);
        ToolboxHelp.Inline(topic);
    }

    private static void MapSlider(ToolboxPreferences prefs, string label, HelpTopic topic, float saved, float min, float max,
        bool meters, Func<PvpMapSettings, float, PvpMapSettings> change, string? intFormat = null)
    {
        var unit = ImGui.GetFontSize();
        var start = ImGui.GetCursorPosX();
        var column = Math.Max(6.5f * unit, ImGui.CalcTextSize(label).X + ImGui.GetStyle().ItemSpacing.X) +
                     ToolboxHelp.InlineWidth;
        var inline = ImGui.GetContentRegionAvail().X >= column + 6 * unit;
        if (inline) ImGui.AlignTextToFramePadding();
        ImGui.TextWrapped(label);
        ToolboxHelp.Inline(topic);
        if (inline) ImGui.SameLine(start + column);
        var width = MathF.Max(1, MathF.Min(18 * unit, ImGui.GetContentRegionAvail().X));
        // A slider may exist in two windows. Never transfer unfinished input between them.
        var key = "##" + label;
        var id = ImGui.GetID(key);
        var frame = ImGui.GetFrameCount();
        var value = pvpMapDraft.Id == id && frame - pvpMapDraft.Frame is 0 or 1 ? pvpMapDraft.Value : saved;
        bool active, commit;
        if (meters)
        {
            var distance = (int)value;
            commit = PvpNumber.Int(key, ref distance, (int)min, (int)max, intFormat ?? "%d 米", width, out active);
            value = distance;
        }
        else commit = PvpNumber.Float(key, ref value, min, max, "%.1f px", width, out active);
        if (active) pvpMapDraft = (id, frame, value);
        if (float.IsFinite(value) && value != saved)
        {
            // Only live-preview a pointer drag. Keep partial text and Ctrl-click
            // edits local until the user commits the number.
            if (topic == MapHelp.CrystalRange && active && ImGui.IsMouseDown(ImGuiMouseButton.Left) &&
                !ImGui.GetIO().WantTextInput)
                prefs.SetCrystalRange((int)value, Environment.TickCount64);
            else if (commit)
                SaveMap(prefs, Math.Clamp(value, min, max), change);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"范围 {min:0.#}～{max:0.#}，按住 Ctrl 点击可直接输入。");
    }

    private static void SaveMap<T>(ToolboxPreferences prefs, T value, Func<PvpMapSettings, T, PvpMapSettings> change)
    {
        try
        {
            prefs.Update(next => next.PvpMap = change(next.PvpMap, value));
            pvpMapSaveError = null;
        }
        catch (Exception ex)
        {
            pvpMapSaveError = $"地图设置保存失败，仍沿用原设置。{DiagnosticPrivacy.Error(ex)}";
        }
    }
}
