using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static readonly string[] MapModes = ["近身地图", "全场地图", "经典雷达"];

    // Preview never sends effects to the real awareness tracker or the alert scanner.
    private static PvpMapFrame PreviewMapFrame(PvpAwareness sample, PvpMapSheet layer, int reach, float meters) =>
        new(layer.Zone, new(layer.Center.X, 0, layer.Center.Y), sample.Heading, reach, sample.Contacts.ToArray()) { MiniRange = meters, Look = Vector2.Normalize(new Vector2(.8f, -.6f)) };

    private static void DrawMapPreview(PvpCombatModule combat, ITextureProvider? textures)
    {
        var cfg = combat.Preferences.Current;
        ToolboxUi.Section(cfg.WantsTacticalMinimap ? "小地图预览" : "独立浮层预览");
        var unit = ImGui.GetFontSize();
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("模拟场景");
        ToolboxHelp.Inline(ToolboxHelp.MapTopics.Scene);
        ToolboxHelp.SameLineIfFits(unit * 8);
        ImGui.SetNextItemWidth(Math.Max(1, Math.Min(ImGui.GetContentRegionAvail().X, unit * 11)));
        if (ImGui.BeginCombo("##模拟场景", radarSceneNames[radarScene]))
        {
            try
            {
                for (var i = 0; i < radarSceneNames.Length; i++)
                    if (ImGui.Selectable(radarSceneNames[i], radarScene == i)) radarScene = i;
            }
            finally { ImGui.EndCombo(); }
        }
        ImGui.Spacing();
        var reach = RadarDisplayRange(combat, true);
        var outer = cfg.WantsTacticalMinimap || cfg.PvpMapView == 1 ? cfg.PvpMap.MinimapRange :
            combat.DistanceFor(cfg.PvpDistances.RadarMode, cfg.PvpDistances.Radar);
        var preview = RadarSample(reach, outer, cfg.PvpShowElixirOutline);
        var palette = radarColorDraft ?? cfg.PvpRadarColors;
        var layer = PvpMapSheet.All[0];
        var start = ImGui.GetCursorScreenPos();
        var extent = Math.Min(width, 22f * unit);
        var center = start + new Vector2(width, extent) * .5f;
        var draw = ImGui.GetWindowDrawList();
        var radius = extent * .45f;
        draw.AddRectFilled(start, start + new Vector2(width, extent), palette.Canvas | 0xFF000000u);
        var axes = RadarAxes.From(!cfg.WantsTacticalMinimap && cfg.PvpMapView == 1 || cfg.PvpRadarFollowCamera
            ? 0 : cfg.PvpRadarAngle, default);
        var retreat = cfg.PvpRetreat && preview.Retreat && float.IsFinite(preview.SafeAngle)
            ? axes.Heading(preview.SafeAngle) : Vector2.Zero;
        if (cfg.WantsTacticalMinimap)
        {
            if (PvpTerrain.Ready(layer) is { } terrain)
                PvpWorldMap.DrawMinimap(draw, terrain, PreviewMapFrame(preview, layer, reach, outer), cfg.PvpMap, palette,
                    new(center, radius), axes, unit, retreat);
            else DredgenTheme.Label(draw, center - ImGui.CalcTextSize("地形加载中") * .5f, palette.HudText,
                PvpTerrain.Failed(layer) ? "地形不可用" : "地形加载中");
        }
        else if (cfg.PvpMapView == 1)
            PvpWorldMap.DrawOverview(draw, textures, PreviewMapFrame(preview, layer, reach, outer), layer, center, radius, unit, palette, retreat, cfg.PvpMap);
        else
        {
            if (textures != null && cfg.PvpMapView == 0)
                PvpWorldMap.DrawLocalTerrain(draw, textures, layer, layer.Center, center, radius, axes, cfg.PvpMap, outer, palette);
            var rings = palette.DistanceRings(preview.NearestEnemySquared, reach, outer);
            var scale = radius / outer;
            draw.AddCircle(center, radius, rings.Outer, 100, 1.55f);
            var inner = Math.Max(1, Math.Min(radius - 3, reach * scale));
            if (reach <= outer) draw.AddCircle(center, inner, rings.Inner, 72, 1.55f);
            draw.AddLine(center - Vector2.UnitY * radius, center + Vector2.UnitY * radius, PvpRadarColors.Opacity(palette.Grid, 85));
            draw.AddLine(center - Vector2.UnitX * radius, center + Vector2.UnitX * radius, PvpRadarColors.Opacity(palette.Grid, 85));
            DredgenTheme.Label(draw, center + axes.Screen(-Vector2.UnitY) * (radius - unit) - new Vector2(.3f, .5f) * unit, palette.North, "N");
            foreach (ref readonly var actor in preview.Contacts)
                DrawRadarContact(draw, center + axes.Screen(new(actor.X, actor.Z)) * scale, unit * 1.12f, palette, actor, reach, cfg.PvpMap);
            PvpWorldMap.DrawSelf(draw, center, unit, axes.Heading(preview.Heading), inner, default, 0, palette);
            if (retreat != Vector2.Zero)
                DrawRetreatDirection(draw, center, radius, unit, retreat, reach <= outer ? inner : 0, palette.RetreatGreen);
        }
        ImGui.Dummy(new Vector2(width, extent));
        ImGui.TextUnformatted($"职业射程 {reach} 米   ·   范围 {outer:0.#} 米");
        DrawRadarLegend(palette, cfg.PvpShowElixirOutline);
        ImGui.TextDisabled("模拟数据，不触发操作和音效");
        if (ImGui.Button("打开全局地图")) ActivePage = PvpPage.Map;
        ToolboxHelp.Inline(ToolboxHelp.MapTopics.OpenViewer);
    }
}
