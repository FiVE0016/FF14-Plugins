using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    private uint loggedAreaZone, loggedMiniZone;
    private int sharedDrawTick = -1;
    private uint sharedDrawZone;
    private PvpMapFrame? sharedDrawFrame;
    private readonly PvpMiniLayers miniLayers = new(), areaLayers = new();
    internal bool TacticalVisible { get; private set; }
    internal void ResetNativeVisibility()
    {
        TacticalVisible = false;
        sharedDrawZone = 0;
        sharedDrawFrame = null;
    }

    // The global viewer has its own projection and draw list. On large battlefields
    // its visibility says nothing about whether AreaMap or _NaviMap is visible.
    internal static bool ViewerBlocksMaps(PvpMapSheet sheet, bool live) => live && !sheet.IsLargeBattle;

    internal static bool InMiniView(Vector2 local, float reach, bool square) =>
        square ? Math.Max(Math.Abs(local.X), Math.Abs(local.Y)) <= reach : local.LengthSquared() <= reach * reach;

    // Return true only when the independent radar needs to yield. No native node is
    // modified, and no ImGui hit region is installed over either map.
    internal bool DrawNative(PvpCombatModule combat, Configuration cfg)
    {
        ResetNativeVisibility();
        var zone = combat.PvPMapZone;
        if (PvpMapSheet.Find(zone) is not { SupportsNative: true } sheet) return false;
        var original = combat.OriginalMapsRequested;
        var preview = ShortcutKeys.Held(cfg.OriginalMapKey);
        var crystal = combat.CrystalLayout(zone);
        var mini = default(PvpNativeMini);
        string? pause = null;
        var showButton = cfg.PvpMap.SwitchButton && !preview && (cfg.PvpMap.ReplaceMap || cfg.WantsTacticalMinimap);
        var positioned = (showButton || cfg.WantsTacticalMinimap && !original && !preview) &&
            (crystal ? combat.TryCrystalMini(zone, miniLayers, out mini, out pause) :
                combat.TryMiniMap(zone, miniLayers, out mini));
        // Controls have their own lifetime. The original-map path must never
        // suppress its own return button, even with no map frame or terrain.
        if (showButton)
        {
            var anchor = mini;
            var fallback = !positioned && !crystal && sheet.IsCrystal &&
                combat.TryCrystalAnchor(zone, miniLayers, out anchor, out _);
            if (positioned || fallback)
            {
                var view = ImGui.GetMainViewport();
                if (DrawSwitchButton(cfg, anchor, crystal || fallback, original, ImGui.GetFontSize(), view.Pos, view.Size))
                    combat.ToggleMaps();
            }
        }
        var viewer = DisplayingLiveMap;
        var areaOpen = false;
        if (preview || combat.OriginalMapsRequested)
        {
            var why = combat.OriginalMapsRequested ? "本区域切回原图" : "按住快捷键暂看原图";
            if (cfg.WantsTacticalMinimap) combat.ObserveMiniDraw(zone, why);
            if (sheet.IsLargeBattle) combat.ReportMapLayers(zone, viewer, false, why, why);
            return true;
        }
        TacticalVisible = sheet.IsLargeBattle || !PvpTerrain.Failed(sheet);
        var blocked = ViewerBlocksMaps(sheet, viewer);
        if (blocked && !crystal) return true;
        var area = default(PvpNativeArea);
        var large = !blocked && cfg.PvpMap.ReplaceMap && combat.TryAreaMap(zone, areaLayers, out area, out areaOpen);
        var small = cfg.WantsTacticalMinimap && positioned;
        void Report(string areaResult, string miniResult)
        {
            if (sheet.IsLargeBattle)
                combat.ReportMapLayers(zone, viewer, areaOpen,
                    large ? areaResult : !cfg.PvpMap.ReplaceMap ? "接管关闭" :
                        areaOpen ? "布局无效、遮挡或读取失败" : "窗口未打开或界面未就绪",
                    small ? miniResult : !cfg.WantsTacticalMinimap ? "接管关闭" : "原生小图未就绪或不可见");
        }
        if (!small && cfg.WantsTacticalMinimap)
            combat.ObserveMiniDraw(zone, pause ?? "原生地图未就绪或不可见");
        if (!large && !small)
        {
            Report("", "");
            return SuppressRadar(false, false, cfg.WantsTacticalMinimap, crystal, pause != null);
        }
        // A first request after a long pause can deliberately return no snapshot.
        // Share that result too so a second request cannot resurrect stale actors.
        if (sheet.IsLargeBattle || sheet.IsCrystal)
        {
            sharedDrawTick = ImGui.GetFrameCount();
            sharedDrawZone = zone;
        }
        var frame = combat.RequestMapFrame();
        var terrain = PvpTerrain.Ready(sheet) ?? (sheet.IsLargeBattle ? PvpTerrain.CoordinateGrid : null);
        if (terrain == null || frame == null || frame.Zone != zone || combat.PvPMapZone != zone)
        {
            var why = terrain == null ? "等待矢量地形" : "等待当前区域角色数据";
            if (small) combat.ObserveMiniDraw(zone, why);
            Report(why, why);
            return SuppressRadar(false, false, cfg.WantsTacticalMinimap, crystal, pause != null);
        }

        combat.UpdateLens(frame, mini.Range);
        if (sheet.IsLargeBattle || sheet.IsCrystal) sharedDrawFrame = frame;
        var viewport = ImGui.GetMainViewport();
        var draw = ImGui.GetBackgroundDrawList(viewport);
        var unit = ImGui.GetFontSize();
        var offsets = (draw.Flags & ImDrawListFlags.AllowVtxOffset) != 0;
        // A shared legacy draw list may already contain another overlay. Keep the
        // native map visible when there is no room for terrain and the full roster.
        if (!offsets && draw.VtxCurrentIdx > 39000)
        {
            if (small) combat.ObserveMiniDraw(zone, "绘制列表剩余容量不足");
            Report("绘制列表剩余容量不足", "绘制列表剩余容量不足");
            return SuppressRadar(false, false, cfg.WantsTacticalMinimap, crystal, pause != null);
        }
        // The large overlay belongs to AreaMap. In particular, it must not
        // cover a raised native minimap, even when that disk is not replaced.
        if (large) large = areaLayers.Begin(draw, area.Min, area.Max, false);
        if (large)
        {
            try { DrawArea(draw, combat, terrain, frame, area, cfg, unit); }
            finally { areaLayers.End(draw); }
            if (sheet.IsLargeBattle) combat.ReportFieldDraw(frame, false);
            if (loggedAreaZone != zone)
            {
                combat.ReportMapDraw(zone, true);
                loggedAreaZone = zone;
            }
        }
        if (!offsets && draw.VtxCurrentIdx > 39000)
        {
            Report("已绘制", "绘制列表剩余容量不足");
            return true;
        }
        var drawn = false;
        if (small)
        {
            var axes = RadarAxes.From(cfg.PvpRadarAngle, cfg.PvpRadarFollowCamera ? frame.Look : default);
            var view = combat.Awareness.Active && combat.TacticalMapCenter.Zone == zone ? combat.Awareness : null;
            drawn = RenderMinimap(draw, terrain, frame, cfg.PvpMap, cfg.PvpRadarColors, mini, axes, unit,
                RetreatHeading(cfg, view, axes), miniLayers, combat);
            combat.ObserveMiniDraw(zone, drawn ? null : miniLayers.SkipReason ?? "未通过裁剪", miniLayers.MaskCount);
            if (drawn && sheet.IsLargeBattle) combat.ReportFieldDraw(frame, true);
            if (drawn && !large)
                DrawMiniLabels(draw, frame, cfg, mini, view, unit, viewport.WorkPos, viewport.WorkSize, miniLayers, combat);
            if (drawn && crystal && !large)
                DrawCrystalControls(combat.Preferences, mini, unit, viewport.Pos, viewport.Size);
            // The global viewer blocks native replacement, but a standalone
            // crystal disk remains visible. Only a drawn AreaMap takes precedence.
            if (sheet.IsCrystal && !large)
            {
                if (drawn) CrystalAreaInput(zone, cfg, mini);
                if (crystalAreaOpen && crystalAreaZone == zone)
                    DrawCrystalArea(combat, cfg, sheet, terrain, frame, unit);
            }
            if (drawn && loggedMiniZone != zone)
            {
                combat.ReportMapDraw(zone, false);
                loggedMiniZone = zone;
            }
        }
        Report("已绘制", drawn ? "已绘制" : miniLayers.SkipReason ?? "未通过裁剪");
        return SuppressRadar(large, drawn, cfg.WantsTacticalMinimap, crystal, pause != null || miniLayers.Suppressed);
    }

    // Do not paint a foreground fallback over a deliberately hidden or fully
    // covered disk. A missing frame or terrain, on the other hand, can recover.
    internal static bool SuppressRadar(bool large, bool drawn, bool requested, bool crystal, bool hidden) =>
        large || drawn || requested && (!crystal || hidden);

    private static Vector2 RetreatHeading(Configuration cfg, PvpAwareness? view, RadarAxes axes) =>
        cfg.PvpRetreat && view is { Retreat: true } && float.IsFinite(view.SafeAngle)
            ? axes.Heading(view.SafeAngle) : Vector2.Zero;

    private static void DrawArea(ImDrawListPtr draw, PvpCombatModule? combat, PvpTerrain terrain,
        PvpMapFrame frame, PvpNativeArea area, Configuration cfg, float unit)
    {
        var start = area.Min;
        var end = area.Max;
        // Native inputs still use the original north-up projection. Never feed
        // rotated pixels into the marker reader or the game's flag coordinates.
        var colors = cfg.PvpRadarColors;
        var placingFlag = cfg.PvpMap.LargeFollowCamera && ShortcutKeys.Held(cfg.NorthUpKey);
        var axes = LargeAxes(cfg.PvpMap, frame, placingFlag);
        draw.PushClipRect(start, end, true);
        try
        {
            var camera = LargeProjection(area.Projection, frame, draw.CmdHeader.ClipRect,
                cfg.PvpMap.LargeFollowCamera && !placingFlag);
            draw.AddRectFilled(start, end, colors.Canvas | 0xFF000000u);
            terrain.Draw(draw, camera, cfg.PvpMap, axes, 0, colors);
            var counts = DrawBattlefield(draw, combat, frame, camera, start, end, unit, cfg.PvpRadarColors,
                default, false, out _, axes);
            if (area.Flag is { } flag)
            {
                var pole = FieldPoint(flag, camera, axes);
                var top = pole - Vector2.UnitY * unit * 1.3f;
                draw.AddLine(pole, top, 0xFF191919, 4f);
                draw.AddLine(pole, top, 0xFFFFFFFF, 1.6f);
                draw.AddTriangleFilled(top, top + new Vector2(.85f, .3f) * unit,
                    top + Vector2.UnitY * unit * .64f, colors.Flag);
            }
            DrawScale(draw, start, end, camera.PixelsPerMeter, unit, axes, colors);
            var info = $"小图 {ViewRadius(frame, cfg.PvpMap.MinimapRange):0.#} m   射程 {frame.Range} m   敌 {counts.CloseEnemies}   友 {counts.CloseAllies}";
            if (end.X - start.X > 29 * unit)
                info = $"已加载  敌 {counts.Enemies}   友 {counts.Allies}    /    " + info;
            var text = ImGui.CalcTextSize(info);
            if (text.X + 9 * unit < end.X - start.X)
            {
                var label = end - text - new Vector2(unit * .65f);
                draw.AddRectFilled(label - new Vector2(unit * .28f), end, PvpRadarColors.Opacity(colors.HudBack, 220));
                DredgenTheme.Label(draw, label, colors.HudText, info);
            }
            var width = end.X - start.X;
            if (width > 20 * unit)
            {
                var original = $"{cfg.OriginalMapKey.Label} 原图";
                var hint = axes.HasValue && width > 32 * unit ? $"{cfg.NorthUpKey.Label} 回正插旗   {original}" : original;
                var hintWidth = ImGui.CalcTextSize(hint).X;
                if (hintWidth + 14 * unit > width) hintWidth = ImGui.CalcTextSize(hint = original).X;
                if (hintWidth + 14 * unit <= width)
                    DredgenTheme.Label(draw, new Vector2(end.X - hintWidth - 3.1f * unit, start.Y + .75f * unit), colors.HudSecondary, hint);
            }
        }
        finally { draw.PopClipRect(); }
    }

    // Terrain, radar rings and player positions share a single scale and orientation.
    // Only the positions rotate. Elevation triangles remain screen-relative.
    internal static void DrawMinimap(ImDrawListPtr draw, PvpTerrain terrain, PvpMapFrame frame,
        PvpMapSettings settings, PvpRadarColors colors, PvpNativeMini mini, RadarAxes axes, float unit, Vector2 retreat)
        => RenderMinimap(draw, terrain, frame, settings, colors, mini, axes, unit, retreat, null);

    private static bool RenderMinimap(ImDrawListPtr draw, PvpTerrain terrain, PvpMapFrame frame,
        PvpMapSettings settings, PvpRadarColors colors, PvpNativeMini mini, RadarAxes axes, float unit,
        Vector2 retreat, PvpMiniLayers? layers, PvpCombatModule? combat = null)
    {
        var center = mini.Center;
        var radius = mini.Radius;
        var square = settings.SquareMinimap;
        var half = new Vector2(radius);
        var reach = ViewRadius(frame, settings.MinimapRange);
        var scale = radius / reach;
        var me = new Vector2(frame.Self.X, frame.Self.Z);
        var counts = CountPlayers(frame);
        var rings = colors.DistanceRings(counts.Nearest, frame.Range);
        var outerInk = counts.Nearest <= reach * reach ? colors.OuterAlert : colors.OuterClear;
        var em = Math.Clamp(radius / 6, Math.Min(9, unit), unit * 1.15f);
        var pen = Math.Clamp(unit * .09f, 1.2f, 2.2f);
        if (layers == null) draw.PushClipRect(center - half, center + half, true);
        else if (square ? !layers.Begin(draw, center - half, center + half) :
                 !layers.BeginDisk(draw, center, radius)) return false;
        try
        {
            if (square) draw.AddRectFilled(center - half, center + half, colors.Canvas | 0xFF000000u);
            else draw.AddCircleFilled(center, radius, colors.Canvas | 0xFF000000u, 96);
            terrain.Draw(draw, new(me, center, scale), settings, axes, square ? 0 : radius, colors);
            var rim = new Vector2(radius - pen * .5f);
            if (square) draw.AddRect(center - rim, center + rim, outerInk, 0, ImDrawFlags.None, pen);
            else draw.AddCircle(center, rim.X, outerInk, 96, pen);
            var inner = Math.Max(1, Math.Min(radius - pen * 2, frame.Range * scale));
            if (frame.Range <= reach)
            {
                draw.AddCircle(center, inner, 0xCA000000, 64, pen + 1.7f);
                draw.AddCircle(center, inner, rings.Inner, 64, pen);
            }
            DrawCourse(draw, frame, new(me, center, scale), center - half, center + half, em, colors,
                axes, square ? 0 : radius);
            if (settings.FieldMarkers && frame.HasField)
                DrawField(draw, frame, new(me, center, scale), center - half, center + half, MiniFieldUnit(em), colors,
                    axes, square ? 0 : radius);
            DrawThreatLinks(draw, combat, frame.Zone, frame.Players, center, scale, axes, center - half, center + half,
                em, colors, square ? 0 : radius, layers);
            // The view radius can be shorter than a job's search range. Never draw a false
            // inner ring at the edge; the count label still shows the true range.
            for (var pass = 0; pass < 3; ++pass)
            foreach (ref readonly var actor in frame.Players.AsSpan())
            {
                if (actor.Hp <= 0 || PvpRadarColors.Layer(actor, frame.Range) != pass) continue;
                var local = axes.Screen(new(actor.X, actor.Z));
                if (!InMiniView(local, reach, square)) continue;
                var pos = center + local * scale;
                MaintenancePanel.DrawRadarContact(draw, pos, em, colors, actor, frame.Range, settings);
            }
            DrawSelf(draw, center, em, axes.Heading(frame.Rotation),
                frame.Range <= reach ? inner : Math.Max(1, radius - .5f * em), default, 0, colors);
            if (retreat != Vector2.Zero)
                MaintenancePanel.DrawRetreatDirection(draw, center, radius, em * .85f, retreat,
                    frame.Range <= reach ? inner : 0, colors.RetreatGreen);
            var north = axes.Screen(-Vector2.UnitY);
            var offset = Vector2.Dot(north, retreat) > .74f ? 2.05f : .85f;
            var n = center + north * Math.Max(0, radius - unit * offset) - ImGui.CalcTextSize("N") * .5f;
            draw.AddCircleFilled(n + ImGui.CalcTextSize("N") * .5f, unit * .58f, 0xBB090807, 16);
            DredgenTheme.Label(draw, n, colors.North, "N");
            return true;
        }
        finally
        {
            if (layers == null) draw.PopClipRect();
            else layers.End(draw);
        }
    }

    private static void DrawMiniLabels(ImDrawListPtr draw, PvpMapFrame frame, Configuration cfg,
        PvpNativeMini mini, PvpAwareness? view, float unit, Vector2 screen, Vector2 size, PvpMiniLayers layers,
        PvpCombatModule combat)
    {
        var slots = 1 + (cfg.PvpEnemyWatch ? 1 : 0) + (cfg.PvpPredictGuard ? 1 : 0) + (cfg.PvpRetreat ? 1 : 0);
        // Reserve a single line independently of per-frame activity. Preserve the
        // old labels if the chosen side cannot accommodate an extra cell.
        var reserve = cfg.PvpTacticalHud && (cfg.PvpCooldownWatch || cfg.PvpBurstWatch);
        var expanded = reserve ? PlaceMiniInfo(mini, cfg.PvpMap, slots + 1, unit, screen, size) : null;
        if ((expanded ?? PlaceMiniInfo(mini, cfg.PvpMap, slots, unit, screen, size)) is not { } layout) return;
        var counts = CountPlayers(frame);
        var index = 0;
        void Row(string label, uint ink)
        {
            var top = layout.At(index++);
            // Keep all values and the native font. Tighten only the gaps if necessary.
            var width = layout.Cell.X - .56f * unit;
            if (ImGui.CalcTextSize(label).X > width)
                label = label.Replace("   ", " ").Replace("  ", " ");
            if (ImGui.CalcTextSize(label).X > width)
                label = label.Replace(" ", "");
            if (!layers.Begin(draw, top, top + layout.Cell)) return;
            try
            {
                draw.AddRectFilled(top, top + layout.Cell, PvpRadarColors.Opacity(cfg.PvpRadarColors.HudBack, 217), .16f * unit);
                DredgenTheme.Label(draw, top + new Vector2(unit * .28f, (layout.Cell.Y - ImGui.GetFontSize()) * .5f), ink, label);
            }
            finally { layers.End(draw); }
        }
        Row($"敌 {counts.CloseEnemies}   {frame.Range}m   友 {counts.CloseAllies}  ·  {ViewRadius(frame, cfg.PvpMap.MinimapRange):0.#}m", cfg.PvpRadarColors.HudText);
        if (cfg.PvpEnemyWatch && view != null)
        {
            var (guard, purify, limit) = MaintenancePanel.LastEnemyActions(view);
            static string Age(float value) => value < 0 ? "—" : $"{(int)value}s";
            Row($"敌防 {Age(guard)}  净 {Age(purify)}  极 {Age(limit)}", cfg.PvpRadarColors.HudSecondary);
        }
        if (cfg.PvpPredictGuard && view is { Danger: true })
            Row($"{(view.ShouldGuard ? "防御" : "警戒")}  锁定 {view.Targeting}  来袭 {view.Attackers}", cfg.PvpRadarColors.Warning);
        if (cfg.PvpRetreat && view is { Retreat: true })
            Row(float.IsFinite(view.SafeAngle) ? "建议撤退 · " + MaintenancePanel.RetreatBearing(view.SafeAngle) :
                "建议撤退 · 留意退路", cfg.PvpRadarColors.RetreatGreen);
        if (expanded == null || combat.Threats == null || combat.ThreatZone != frame.Zone ||
            !MaintenancePanel.HasThreatStrip(combat)) return;
        var corner = layout.At(index);
        if (!layers.Begin(draw, corner, corner + layout.Cell)) return;
        try { MaintenancePanel.DrawThreatStrip(draw, combat, cfg.PvpRadarColors, corner, corner + layout.Cell, unit); }
        finally { layers.End(draw); }
    }
}
