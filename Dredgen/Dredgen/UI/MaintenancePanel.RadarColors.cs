using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static readonly string[] radarStyleNames = ["经典上下", "左图右文", "精简圆盘"];
    private static readonly string[] radarSceneNames = ["仅友方", "敌人在射程外", "敌人进入射程", "撤退提示"];
    private static int radarScene = 2;
    private static PvpRadarColors? radarColorDraft;
    private static readonly PvpAwareness radarSample = new();

    // This snapshot is only for the settings preview. Never enqueue effects, alerts or combat inputs.
    private static PvpAwareness RadarSample(float reach, float outer, bool showElixir)
    {
        var sample = radarSample;
        sample.BeginScan(10000, MathF.PI, outer);
        reach = Math.Min(reach, outer);
        sample.Add(1, 21, -.38f * outer, .39f * outer, 100, false, false, radarScene == 2, false, PvpRadarTeam.Flames);
        sample.Add(2, 24, -.58f * outer, .24f * outer, 100, false, false, false, false, PvpRadarTeam.Flames, heightDelta: -3);
        if (radarScene > 0 && reach < outer)
        {
            var distance = (reach + outer) * .5f;
            sample.Add(3, 31, -distance * .6f, -distance * .8f, 100, true, false, false, false, PvpRadarTeam.Maelstrom);
            sample.Add(4, 19, distance, 0, 100, true, false, false, false, PvpRadarTeam.Adder);
        }
        if (radarScene == 2)
        {
            sample.Add(5, 21, -.7f * reach, -.25f * reach, 100, true, false, false, false, PvpRadarTeam.Maelstrom,
                radarBlocked: true, heightDelta: 4, terrainBlocked: true, drinkingElixir: showElixir);
            sample.Add(6, 31, .55f * reach, -.6f * reach, 100, true, true, false, false, PvpRadarTeam.Adder, heightDelta: -2);
            sample.Add(9, 19, .4f * reach, .6f * reach, 100, true, false, true, false, PvpRadarTeam.Adder);
            sample.Add(10, 32, -.35f * reach, .62f * reach, 100, true, false, false, true, PvpRadarTeam.Maelstrom,
                radarBlocked: true);
            sample.Add(11, 31, -.14f * reach, -.88f * reach, 100, true, false, false, false, PvpRadarTeam.Adder,
                heightDelta: 12, heightBlocked: true);
            sample.Add(12, 23, .89f * reach, .06f * reach, 100, true, false, false, false, PvpRadarTeam.Maelstrom,
                rangeBlocked: true);
        }
        if (radarScene == 3)
        {
            sample.Add(7, 21, 11, -8, 100, true, true, false, false, PvpRadarTeam.Maelstrom);
            sample.Add(8, 31, 5, -14, 100, true, true, false, false, PvpRadarTeam.Adder);
        }
        sample.Complete(radarScene == 3 ? 30 : 100);
        return sample;
    }

    private static void DrawRadarStyle(ToolboxPreferences p, float width)
    {
        static int Choice(string label, string[] options, int current, float width)
        {
            ImGui.SetNextItemWidth(width);
            if (!ImGui.BeginCombo(label, options[current])) return current;
            try
            {
                for (var i = 0; i < options.Length; ++i)
                    if (ImGui.Selectable(options[i], current == i)) return i;
            }
            finally { ImGui.EndCombo(); }
            return current;
        }

        var style = (RadarStyle)Choice("雷达布局", radarStyleNames, (int)p.Current.PvpRadarStyle, width);
        ToolboxHelp.Inline(ToolboxHelp.RadarViewHelp["雷达布局"]);
        if (style != p.Current.PvpRadarStyle) SaveRadar(p, c => c.PvpRadarStyle = style);
        if (radarPreview)
        {
            radarScene = Choice("预览场景", radarSceneNames, radarScene, width);
            ToolboxHelp.Inline(ToolboxHelp.RadarViewHelp["预览场景"]);
            if (radarScene == 2)
                DrawRadarLegend(radarColorDraft ?? p.Current.PvpRadarColors, p.Current.PvpShowElixirOutline);
            if (radarScene == 3 && !p.Current.PvpRetreat)
                ImGui.TextWrapped("开启「撤退提示与突进保护」后可预览撤退方向。");
        }
    }

    // At short attack ranges the actual sample points can overlap the player's arrow.
    // Show the same glyphs at a stable scale alongside the live colour preview.
    private static void DrawRadarLegend(PvpRadarColors colors, bool showElixir)
    {
        var em = ImGui.GetFontSize();
        var draw = ImGui.GetWindowDrawList();
        void Item(string label, int direction, uint fill, uint? rim, bool dashed = false, bool threat = false,
            bool elixir = false, PvpRadarColors.Bars? bars = null)
        {
            ImGui.BeginGroup();
            try
            {
                var size = new Vector2(em * 1.45f, ImGui.GetFrameHeight());
                DrawRadarMarker(draw, ImGui.GetCursorScreenPos() + size * .5f, em * .28f,
                    MathF.Max(1.5f, em * .1f), direction, fill, threat, rim, dashed, colors, elixir, bars);
                ImGui.Dummy(size);
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(label);
            }
            finally { ImGui.EndGroup(); }
        }

        var width = em * 2 + ImGui.CalcTextSize("高处 · 遮挡").X;
        Item("高处 · 遮挡", 1, colors.InRange, colors.ProtectedOutline, true);
        ToolboxHelp.SameLineIfFits(width);
        Item("低处 · 威胁", -1, colors.Threat, null, threat: true);
        ToolboxHelp.SameLineIfFits(width);
        Item("同高 · 防御", 0, colors.InRange, colors.GuardOutline);
        ToolboxHelp.SameLineIfFits(width);
        Item("同高 · 保护", 0, colors.InRange, colors.ProtectedOutline);
        ToolboxHelp.SameLineIfFits(width);
        Item("高差超距", 1, colors.InRange, null, bars: new(colors.HeightBars, true));
        ToolboxHelp.SameLineIfFits(width);
        Item("普通超距", 0, colors.InRange, null, bars: new(colors.RangeBars, false));
        if (showElixir)
        {
            ToolboxHelp.SameLineIfFits(width);
            Item("圣灵药", 0, colors.InRange, colors.ProtectedOutline, elixir: true);
        }
    }

    private sealed record ColorEntry(string Label, Func<PvpRadarColors, uint> Read,
        Func<PvpRadarColors, uint?, PvpRadarColors> Write);

    private static readonly ColorEntry[] PlayerColors =
    [
        new("恒辉队", static c => c.Flames, static (c, v) => c with { Flames = v ?? PvpRadarColors.Defaults.Flames }),
        new("黑涡团", static c => c.Maelstrom, static (c, v) => c with { Maelstrom = v ?? PvpRadarColors.Defaults.Maelstrom }),
        new("双蛇党", static c => c.Adder, static (c, v) => c with { Adder = v ?? PvpRadarColors.Defaults.Adder }),
        new("射程内敌人", static c => c.InRange, static (c, v) => c with { InRange = v ?? PvpRadarColors.Defaults.InRange }),
        new("锁定或命中我", static c => c.Threat, static (c, v) => c with { Threat = v ?? PvpRadarColors.Defaults.Threat }),
        new("防御描边", static c => c.GuardOutline, static (c, v) => c with { GuardOutline = v ?? PvpRadarColors.Defaults.GuardOutline }),
        new("无敌与遮挡描边", static c => c.ProtectedOutline, static (c, v) => c with { ProtectedOutline = v ?? PvpRadarColors.Defaults.ProtectedOutline }),
        new("高差超距标记", static c => c.HeightBars, static (c, v) => c with { HeightBars = v ?? PvpRadarColors.Defaults.HeightBars }),
        new("普通超距标记", static c => c.RangeBars, static (c, v) => c with { RangeBars = v ?? PvpRadarColors.Defaults.RangeBars }),
        new("圣灵药外框", static c => c.ElixirOutline, static (c, v) => c with { ElixirOutline = v ?? PvpRadarColors.Defaults.ElixirOutline }),
        new("射程圈 · 无敌人", static c => c.InnerClear, static (c, v) => c with { InnerClear = v ?? PvpRadarColors.Defaults.InnerClear }),
        new("射程圈 · 有敌人", static c => c.InnerAlert, static (c, v) => c with { InnerAlert = v ?? PvpRadarColors.Defaults.InnerAlert }),
        new("视野圈 · 无敌人", static c => c.OuterClear, static (c, v) => c with { OuterClear = v ?? PvpRadarColors.Defaults.OuterClear }),
        new("视野圈 · 有敌人", static c => c.OuterAlert, static (c, v) => c with { OuterAlert = v ?? PvpRadarColors.Defaults.OuterAlert }),
        new("其他敌方", static c => c.Enemy, static (c, v) => c with { Enemy = v ?? PvpRadarColors.Defaults.Enemy }),
        new("其他友方", static c => c.Ally, static (c, v) => c with { Ally = v ?? PvpRadarColors.Defaults.Ally }),
    ];

    private static readonly ColorEntry[] ObjectiveColors =
    [
        new("据点预告", static c => c.UpcomingSite, static (c, v) => c with { UpcomingSite = v ?? PvpRadarColors.Defaults.UpcomingSite }),
        new("空置据点", static c => c.NeutralSite, static (c, v) => c with { NeutralSite = v ?? PvpRadarColors.Defaults.NeutralSite }),
        new("未知归属", static c => c.UnknownMark, static (c, v) => c with { UnknownMark = v ?? PvpRadarColors.Defaults.UnknownMark }),
        new("动态标记", static c => c.EventLabel, static (c, v) => c with { EventLabel = v ?? PvpRadarColors.Defaults.EventLabel }),
        new("黑涡团基地", static c => c.BaseTint(0), static (c, v) => c with { BaseMaelstrom = v }),
        new("双蛇党基地", static c => c.BaseTint(1), static (c, v) => c with { BaseAdder = v }),
        new("恒辉队基地", static c => c.BaseTint(2), static (c, v) => c with { BaseFlames = v }),
        new("未知基地", static c => c.BaseTint(3), static (c, v) => c with { BaseOther = v }),
        new("地图旗标", static c => c.Flag, static (c, v) => c with { Flag = v ?? PvpRadarColors.Defaults.Flag }),
    ];

    private static readonly ColorEntry[] DirectionColors =
    [
        new("自身位置", static c => c.You, static (c, v) => c with { You = v ?? PvpRadarColors.Defaults.You }),
        new("角色朝向", static c => c.Facing, static (c, v) => c with { Facing = v ?? PvpRadarColors.Defaults.Facing }),
        new("镜头方向", static c => c.Sight, static (c, v) => c with { Sight = v ?? PvpRadarColors.Defaults.Sight }),
        new("指北标记", static c => c.North, static (c, v) => c with { North = v ?? PvpRadarColors.Defaults.North }),
        new("撤离方向", static c => c.RetreatGreen, static (c, v) => c with { RetreatGreen = v ?? PvpRadarColors.Defaults.RetreatGreen }),
        new("警戒提示", static c => c.Warning, static (c, v) => c with { Warning = v ?? PvpRadarColors.Defaults.Warning }),
        new("普通人物外缘", static c => c.ContactRim, static (c, v) => c with { ContactRim = v ?? PvpRadarColors.Defaults.ContactRim }),
        new("威胁外缘", static c => c.ThreatRim, static (c, v) => c with { ThreatRim = v ?? PvpRadarColors.Defaults.ThreatRim }),
        new("状态分隔线", static c => c.StatusRim, static (c, v) => c with { StatusRim = v ?? PvpRadarColors.Defaults.StatusRim }),
    ];

    private static readonly ColorEntry[] TerrainColors =
    [
        new("地图背景", static c => c.Canvas, static (c, v) => c with { Canvas = v ?? PvpRadarColors.Defaults.Canvas }),
        new("普通等高线", static c => c.MinorLine, static (c, v) => c with { MinorLine = v ?? PvpRadarColors.Defaults.MinorLine }),
        new("主等高线", static c => c.MajorLine, static (c, v) => c with { MajorLine = v ?? PvpRadarColors.Defaults.MajorLine }),
        new("下层虚线", static c => c.LowerLine, static (c, v) => c with { LowerLine = v ?? PvpRadarColors.Defaults.LowerLine }),
        new("地形边界", static c => c.BoundaryLine, static (c, v) => c with { BoundaryLine = v ?? PvpRadarColors.Defaults.BoundaryLine }),
        new("悬崖线", static c => c.CliffLine, static (c, v) => c with { CliffLine = v ?? PvpRadarColors.Defaults.CliffLine }),
        new("网格与十字线", static c => c.Grid, static (c, v) => c with { Grid = v ?? PvpRadarColors.Defaults.Grid }),
        new("比例尺", static c => c.ScaleInk, static (c, v) => c with { ScaleInk = v ?? PvpRadarColors.Defaults.ScaleInk }),
        new("切图键 · 战术图", static c => c.TacticalSwitch, static (c, v) => c with { TacticalSwitch = v ?? PvpRadarColors.Defaults.TacticalSwitch }),
        new("切图键 · 原图", static c => c.OriginalSwitch, static (c, v) => c with { OriginalSwitch = v ?? PvpRadarColors.Defaults.OriginalSwitch }),
        new("缩放按钮", static c => c.ZoomInk, static (c, v) => c with { ZoomInk = v ?? PvpRadarColors.Defaults.ZoomInk }),
        new("战术信息", static c => c.HudText, static (c, v) => c with { HudText = v ?? PvpRadarColors.Defaults.HudText }),
        new("辅助文字", static c => c.HudSecondary, static (c, v) => c with { HudSecondary = v ?? PvpRadarColors.Defaults.HudSecondary }),
        new("信息栏底色", static c => c.HudBack, static (c, v) => c with { HudBack = v ?? PvpRadarColors.Defaults.HudBack }),
        new("解锁边框", static c => c.HudMove, static (c, v) => c with { HudMove = v ?? PvpRadarColors.Defaults.HudMove }),
    ];

    private static void DrawRadarColors(ToolboxPreferences p)
    {
        if (ToolboxUi.Jump is { } topic && ToolboxHelp.RadarColorHelp.ContainsValue(topic))
            ImGui.SetNextItemOpen(true, ImGuiCond.Always);
        var expanded = ImGui.TreeNode("雷达配色");
        ToolboxHelp.Inline(ToolboxHelp.PvpRadarColors);
        if (!expanded) { radarColorDraft = null; return; }
        try
        {
            var showElixir = p.Current.PvpShowElixirOutline;
            if (ToolboxUi.Toggle("标出正在读圣灵药的敌人", ref showElixir))
                SaveRadar(p, c => c.PvpShowElixirOutline = showElixir);
            ToolboxHelp.Inline(ToolboxHelp.RadarColorHelp["标出正在读圣灵药的敌人"]);
            var saved = p.Current.PvpRadarColors;
            var next = radarColorDraft ?? saved;
            var map = p.Current.PvpMap;
            ImGui.TextWrapped($"以自己脚下为准。上方 {map.TriangleAbove:0.##} 米、下方 {map.TriangleBelow:0.##} 米以内显示圆点，超出范围显示向上三角或向下三角。");
            ImGui.TextWrapped("圈内按水平距离着色。基础攻击因高差超距时显示上下短横线，普通超距时显示左右短竖线。");
            ImGui.TextWrapped("防御优先显示独立实线描边，适用于射程内的敌人和雷达上的所有友方。射程内敌人无敌、锁血、受卫护或不可选中时显示保护色实线，仅被地形挡住时显示同色虚线。");
            ImGui.TextWrapped("点色块选色，点「还原」只恢复这一项。基地还原后跟随阵营配色。");
            var columns = ImGui.GetContentRegionAvail().X >= 2 * (ImGui.CalcTextSize("射程圈 · 无敌人  还原").X +
                ImGui.GetFrameHeight() + ToolboxHelp.InlineWidth + 3 * ImGui.GetStyle().ItemSpacing.X) ? 2 : 1;
            void Section(string name, ReadOnlySpan<ColorEntry> entries, bool always = false)
            {
                if (!always)
                {
                    if (ToolboxUi.Jump is { } jump)
                        foreach (var e in entries)
                            if (ToolboxHelp.RadarColorHelp[e.Label] == jump) ImGui.SetNextItemOpen(true, ImGuiCond.Always);
                    if (!ImGui.TreeNode(name)) return;
                }
                try
                {
                    if (!ImGui.BeginTable("##colors" + name, columns)) return;
                    try
                    {
                        foreach (var entry in entries)
                        {
                            ImGui.TableNextColumn();
                            ImGui.PushID(entry.Label);
                            try
                            {
                                var v = ImGui.ColorConvertU32ToFloat4(entry.Read(next));
                                var rgb = new Vector3(v.X, v.Y, v.Z);
                                if (ImGui.ColorEdit3(entry.Label, ref rgb, ImGuiColorEditFlags.NoInputs))
                                    next = entry.Write(next, ImGui.ColorConvertFloat4ToU32(new(rgb, 1)));
                                ToolboxHelp.Inline(ToolboxHelp.RadarColorHelp[entry.Label]);
                                ImGui.SameLine();
                                if (ImGui.SmallButton("还原")) next = entry.Write(next, null);
                            }
                            finally { ImGui.PopID(); }
                        }
                    }
                    finally { ImGui.EndTable(); }
                }
                finally { if (!always) ImGui.TreePop(); }
            }
            Section("人物与射程", PlayerColors, true);
            Section("据点、基地与事件", ObjectiveColors);
            Section("人物、方位与提示", DirectionColors);
            Section("地形与地图控件", TerrainColors);
            ImGui.BeginGroup();
            try
            {
                if (ImGui.SmallButton("恢复默认配色")) next = new();
                ToolboxHelp.Inline(ToolboxHelp.RadarColorHelp["恢复默认配色"]);
            }
            finally { ImGui.EndGroup(); }
            // Preview continuously but write the config only when the drag ends.
            radarColorDraft = null;
            if (next == saved) return;
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) radarColorDraft = next;
            else SaveRadar(p, c => c.PvpRadarColors = next);
        }
        finally { ImGui.TreePop(); }
    }
}
