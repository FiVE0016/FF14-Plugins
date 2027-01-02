using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using MapHelp = LocalToolkit.ToolboxHelp.MapTopics;

namespace LocalToolkit;

// Standalone viewer. The two native views reuse this projection and player snapshot.
internal sealed partial class PvpWorldMap
{
    private PvpMapSheet? current;
    private uint lastZone;
    private int preview;
    private float zoom = 1;
    private Vector2 center;
    private bool follow;
    private static int lastLiveDraw = -10;
    internal static bool DisplayingLiveMap => ImGui.GetFrameCount() - lastLiveDraw is 0 or 1;

    internal void Draw(PvpCombatModule combat, ITextureProvider? textures)
    {
        // DrawNative runs first. Reuse its player snapshot, camera and measured
        // minimap radius only within this ImGui frame and this territory.
        var frame = sharedDrawFrame;
        if (sharedDrawZone == 0 || sharedDrawTick != ImGui.GetFrameCount() || sharedDrawZone != combat.PvPMapZone)
        {
            frame = combat.RequestMapFrame();
            if (frame != null) combat.UpdateLens(frame);
        }
        var zone = frame?.Zone ?? 0;
        var live = zone != 0;
        var unit = ImGui.GetFontSize();
        var compact = ImGui.GetContentRegionAvail().X < unit * 32;
        if (!live)
        {
            ImGui.SetNextItemWidth(Math.Max(1, Math.Min(unit * 15, ImGui.GetContentRegionAvail().X - ToolboxHelp.InlineWidth)));
            if (ImGui.BeginCombo("##MapPreview", "预览 · " + PvpMapSheet.All[preview].Name))
            {
                try
                {
                    for (var i = 0; i < PvpMapSheet.All.Length; ++i)
                        if (ImGui.Selectable(PvpMapSheet.All[i].Name, i == preview)) preview = i;
                }
                finally { ImGui.EndCombo(); }
            }
        }

        var layer = live ? PvpMapSheet.Find(zone) : PvpMapSheet.All[preview];
        if (layer == null)
        {
            ImGui.TextWrapped($"区域 {zone} 暂无可核对的地图坐标，已停止显示上一场的位置。");
            return;
        }
        if (live) ImGui.TextUnformatted(layer.Name);
        ToolboxHelp.Inline(ToolboxHelp.PvpMap);
        var padding = 2 * ImGui.GetStyle().FramePadding.X;
        void NextButton(string text) =>
            ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(text).X + padding + ToolboxHelp.InlineWidth);
        NextButton("地图设置");
        if (ImGui.SmallButton("地图设置")) ImGui.OpenPopup("##terrain-options");
        ToolboxHelp.Inline(MapHelp.OpenSettings);
        ImGui.SetNextWindowSizeConstraints(new Vector2(unit * 25, unit * 5), new Vector2(unit * 32, unit * 32));
        if (ImGui.BeginPopup("##terrain-options"))
        {
            try { MaintenancePanel.DrawMapSettings(combat.Preferences); }
            finally { ImGui.EndPopup(); }
        }
        if (layer != current || zone != lastZone)
        {
            current = layer;
            lastZone = zone;
            Reset(layer);
        }
        var me = frame == null ? layer.Center : new Vector2(frame.Self.X, frame.Self.Z);
        var settings = combat.Preferences.Current.PvpMap;
        var cameraFollow = live && settings.LargeFollowCamera;
        if (!compact) NextButton("全图");
        if (ImGui.SmallButton("全图")) Reset(layer);
        ToolboxHelp.Inline(MapHelp.ResetView);
        NextButton(" - ");
        if (ImGui.SmallButton(" - ##out")) zoom = Math.Max(1, zoom / 1.35f);
        ToolboxHelp.Inline(MapHelp.ZoomOut);
        var ratio = $"{zoom:0.0}×";
        ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(ratio).X);
        ImGui.TextUnformatted(ratio);
        NextButton(" + ");
        if (ImGui.SmallButton(" + ##in")) zoom = Math.Min(PvpMapProjection.MaxZoom, zoom * 1.35f);
        ToolboxHelp.Inline(MapHelp.ZoomIn);
        ToolboxHelp.SameLineIfFits(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X +
                                   ImGui.CalcTextSize("跟随").X + ToolboxHelp.InlineWidth);
        var showFollow = cameraFollow || follow;
        ImGui.BeginDisabled(!live || cameraFollow);
        try
        {
            if (ImGui.Checkbox("跟随", ref showFollow))
            {
                follow = showFollow;
                if (follow) zoom = Math.Max(2, zoom);
            }
        }
        finally { ImGui.EndDisabled(); }
        ToolboxHelp.Inline(MapHelp.Follow);
        if (follow) center = me;
        else if (zoom == 1) center = layer.Center;

        var footer = ((compact ? 3.9f : 2.8f) + (live ? (compact ? 2 : 1) : 0)) * ImGui.GetTextLineHeightWithSpacing();
        var remaining = ImGui.GetContentRegionAvail();
        var size = new Vector2(Math.Max(1, remaining.X), Math.Max(unit * 9, remaining.Y - footer));
        var start = ImGui.GetCursorScreenPos();
        var end = start + size;
        var mouse = ImGui.GetMousePos();
        ImGui.InvisibleButton("##DredgenMap", size);
        var hover = ImGui.IsItemHovered();
        var colors = combat.Preferences.Current.PvpRadarColors;
        var axes = LargeAxes(settings, frame);
        var camera = PvpMapProjection.FitCanvas(start, size, center, layer.Span, zoom);
        var wheel = ImGui.GetIO().MouseWheel;
        if (hover && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) Reset(layer);
        else if (hover && wheel != 0 && float.IsFinite(wheel))
        {
            var next = Math.Clamp(zoom * MathF.Pow(1.2f, wheel), 1, PvpMapProjection.MaxZoom);
            if (!cameraFollow && !follow) center = next == 1 ? layer.Center : ZoomAt(camera, mouse, next / zoom, axes);
            zoom = next;
        }
        if (!cameraFollow && ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left) && zoom > 1)
        {
            follow = false;
            center -= WorldDelta(ImGui.GetIO().MouseDelta, camera.PixelsPerMeter, axes);
        }
        var half = new Vector2(layer.Span * .5f);
        if (!follow) center = Vector2.Clamp(center, layer.Center - half, layer.Center + half);
        camera = PvpMapProjection.FitCanvas(start, size, center, layer.Span, zoom);

        var draw = ImGui.GetWindowDrawList();
        var counts = default(MapCounts);
        PvpAwareness.Contact? selected = null;
        bool ready;
        draw.PushClipRect(start, end, true);
        try
        {
            camera = LargeProjection(camera, frame, draw.CmdHeader.ClipRect, cameraFollow);
            draw.AddRectFilled(start, end, colors.Canvas | 0xFF000000u);
            ready = DrawTerrain(draw, textures, camera, layer, settings, colors, axes);
            if (!ready) DrawGrid(draw, start, end, camera, layer.Span, axes, colors);
            if (frame != null)
            {
                lastLiveDraw = ImGui.GetFrameCount();
                counts = DrawBattlefield(draw, combat, frame, camera, start, end, unit,
                    colors, mouse, hover, out selected, axes);
            }
            DrawScale(draw, start, end, camera.PixelsPerMeter, unit, axes, colors);
        }
        finally { draw.PopClipRect(); }
        if (selected is { } target)
        {
            var state = target.Hp == 0 ? "阵亡" : $"HP {target.Hp}%";
            var point = new Vector2(target.X, target.Z);
            var relation = target.Enemy ? "敌方" : "友方";
            var status = target.Guarding ? " · 防御" : target.Dashed ? " · 地形遮挡" :
                target.ShowDistance ? target.HeightBlocked ? " · 基础攻击高差超距" : " · 基础攻击超距" :
                target.RadarBlocked ? " · 状态保护或目标无效" : "";
            var threat = target.Attacking ? " · 正在攻击你" : target.LockedOn ? " · 锁定你" : "";
            var detail = target.Hp > 0 && combat.Preferences.Current.PvpTacticalHud &&
                combat.Threats is { } threats && combat.ThreatZone == zone
                ? threats.Detail(target.Id, Environment.TickCount64) : "";
            var extra = string.IsNullOrEmpty(detail) ? "" : "\n" + detail;
            ImGui.SetTooltip($"{relation} · {MaintenancePanel.PvpJobName(target.Job)} · {state}{status}{threat}\n水平距离 {point.Length():0.0} 米    高差 {target.HeightDelta:+0.0;-0.0;0} 米{extra}");
        }
        var spacing = PvpTerrain.Spacing(camera.PixelsPerMeter, combat.Preferences.Current.PvpMap.ContourInterval);
        var type = !ready ? "底图未就绪 · 坐标网格" :
            layer.IsLargeBattle && PvpTerrain.Ready(layer) == null ? "坐标网格 · 等待矢量地形" :
            layer.IsLargeBattle && layer.Interval == 0 ? "矢量概略轮廓 · 无高度数据" :
            layer.Vectors == null ? "平面底图 · 无高度数据" :
            PvpTerrain.Failed(layer) ? "矢量数据不可用 · 备用底图" :
            combat.Preferences.Current.PvpMap.ShowContours ? $"矢量 · 等高距 {spacing} 米" : "矢量 · 等高线已关闭";
        if (frame != null)
        {
            ImGui.TextWrapped($"已加载 · 敌 {counts.Enemies}   友 {counts.Allies}   阵亡 {counts.Dead}    |    {type}");
            ImGui.TextWrapped($"射程 {frame.Range} 米 · 敌 {counts.CloseEnemies}   友 {counts.CloseAllies}     小地图圈 {ViewRadius(frame, combat.Preferences.Current.PvpMap.MinimapRange):0.#} 米 · 尖角朝向 / 外弧镜头");
        }
        else ImGui.TextWrapped($"局外地形预览 · {type}    |    进入 PvP 后自动切换场地");
        ImGui.TextDisabled(cameraFollow ? "镜头跟随 · 角色居中 · 滚轮缩放 · 双击还原倍率" : "滚轮缩放 · 拖动平移 · 双击全图");
    }

    private static MapCounts DrawBattlefield(ImDrawListPtr draw, PvpCombatModule? combat, PvpMapFrame frame,
        PvpMapProjection camera, Vector2 start, Vector2 end, float unit, PvpRadarColors colors, Vector2 mouse,
        bool hover, out PvpAwareness.Contact? selected, RadarAxes? axes)
    {
        selected = null;
        var me = new Vector2(frame.Self.X, frame.Self.Z);
        var counts = CountPlayers(frame);
        var p = FieldPoint(me, camera, axes);
        DrawReach(draw, p, camera.PixelsPerMeter, frame, colors, counts, unit);
        DrawCourse(draw, frame, camera, start, end, unit, colors, axes);
        if (frame.HasField && combat?.Preferences.Current.PvpMap.FieldMarkers != false)
            DrawField(draw, frame, camera, start, end, unit, colors, axes);
        var best = MathF.Pow(unit * .65f, 2);
        var mark = Math.Clamp(unit * 1.13f, 17, 33);
        DrawThreatLinks(draw, combat, frame.Zone, frame.Players, p, camera.PixelsPerMeter, axes,
            start, end, mark, colors);
        for (int pass = -1; pass <= 2; ++pass)
        {
            foreach (ref readonly var actor in frame.Players.AsSpan())
            {
                if (actor.Id == 0) continue;
                var layerIndex = actor.Hp <= 0 ? -1 : PvpRadarColors.Layer(actor, frame.Range);
                if (pass != layerIndex) continue;
                var at = FieldPoint(me + new Vector2(actor.X, actor.Z), camera, axes);
                if (at.X < start.X - mark || at.Y < start.Y - mark || at.X > end.X + mark || at.Y > end.Y + mark) continue;
                if (pass < 0)
                {
                    var v = new Vector2(mark * .18f);
                    var w = new Vector2(v.X, -v.Y);
                    var color = actor.Enemy ? colors.Enemy : colors.Ally;
                    draw.AddLine(at - v, at + v, color, 1.7f);
                    draw.AddLine(at - w, at + w, color, 1.7f);
                }
                else MaintenancePanel.DrawRadarContact(draw, at, mark, colors, actor, frame.Range, frame.Display);
                var distance = Vector2.DistanceSquared(at, mouse);
                if (hover && distance <= best) { best = distance; selected = actor; }
            }
        }
        DrawMapSelf(draw, p, frame, camera.PixelsPerMeter, unit, axes, colors);
        if (combat != null) DrawTacticalInfo(draw, combat, frame, start, end, p, camera.PixelsPerMeter, unit, axes);
        return counts;
    }

    private void Reset(PvpMapSheet layer)
    {
        follow = false;
        zoom = 1;
        center = layer.Center;
    }

    private static void DrawGrid(ImDrawListPtr draw, Vector2 start, Vector2 end, PvpMapProjection camera,
        float span, RadarAxes? axes, PvpRadarColors colors)
    {
        var pitch = Math.Max(8, span * camera.PixelsPerMeter / 12);
        var origin = FieldPoint(Vector2.Zero, camera, axes);
        var center = (start + end) * .5f;
        var radius = Vector2.Distance(start, end) * .5f;
        var ink = PvpRadarColors.Opacity(colors.Grid, 65);
        void Lines(Vector2 axis)
        {
            var offset = Vector2.Dot(center - origin, axis) % pitch;
            var side = new Vector2(-axis.Y, axis.X) * radius;
            for (var x = -MathF.Ceiling(radius / pitch) * pitch - offset; x <= radius; x += pitch)
                draw.AddLine(center + axis * x - side, center + axis * x + side, ink);
        }
        Lines(axes?.Screen(Vector2.UnitX) ?? Vector2.UnitX);
        Lines(axes?.Screen(Vector2.UnitY) ?? Vector2.UnitY);
    }

    private static void DrawScale(ImDrawListPtr draw, Vector2 start, Vector2 end, float scale, float unit,
        RadarAxes? axes, PvpRadarColors colors, float northInset = 0)
    {
        float meters = 1;
        foreach (var m in (ReadOnlySpan<int>)[2, 5, 10, 20, 50, 100, 200, 500])
        {
            if (m * scale > Math.Min(6 * unit, (end.X - start.X) * .31f)) break;
            meters = m;
        }
        var left = new Vector2(start.X + unit * .8f, end.Y - unit * .78f);
        var right = left + new Vector2(scale * meters, 0);
        var up = new Vector2(0, unit * .26f);
        draw.AddRectFilled(left - new Vector2(.33f, 1.6f) * unit,
            new Vector2(Math.Max(right.X, left.X + unit * 3), left.Y) + new Vector2(unit * .33f), PvpRadarColors.Opacity(colors.HudBack, 207));
        DredgenTheme.Label(draw, left - new Vector2(0, unit * 1.5f), colors.ScaleInk, $"{meters} m");
        draw.AddLine(left - up, left, colors.ScaleInk, 1.5f);
        draw.AddLine(left, right, colors.ScaleInk, 1.5f);
        draw.AddLine(right - up, right, colors.ScaleInk, 1.5f);
        DrawNorth(draw, new(end.X - 1.55f * unit, start.Y + 1.55f * unit + northInset), unit, axes, colors.North);
    }
}
