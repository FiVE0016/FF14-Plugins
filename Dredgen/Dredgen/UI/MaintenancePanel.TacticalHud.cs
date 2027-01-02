using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static readonly PvpMiniLayers radarLayers = new();

    private readonly ref struct RadarClip(PvpMiniLayers? layers, ImDrawListPtr draw)
    {
        public void Dispose() => layers?.End(draw);
    }

    private static uint RetreatContrast(uint tint) =>
        (tint & 255) * 299 + (tint >> 8 & 255) * 587 + (tint >> 16 & 255) * 114 >= 128000
            ? 0xFF181C09u : 0xFFFFFFFFu;

    internal static void DrawTacticalHud(PvpCombatModule combat, Dalamud.Plugin.Services.ITextureProvider? textures)
    {
        var view = combat.Awareness;
        var cfg = combat.Preferences.Current;
        var radar = cfg.PvpRadar;
        var preview = !view.Active && radar && RadarPreviewRequested;
        if ((!view.Active && !preview) || !cfg.PvpTacticalHud) return;
        if (!preview && PvpWorldMap.DisplayingLiveMap) return;

        var reach = radar ? RadarDisplayRange(combat, preview) : 0;
        var outer = combat.DistanceFor(cfg.PvpDistances.RadarMode, cfg.PvpDistances.Radar);
        if (preview) view = RadarSample(reach, cfg.PvpMapView == 1 ? cfg.PvpMap.MinimapRange : outer, cfg.PvpShowElixirOutline);
        var watch = cfg.PvpEnemyWatch;
        var warning = !preview && cfg.PvpPredictGuard && view.Danger;
        var retreat = cfg.PvpRetreat && view.Retreat;
        var strip = !preview && combat.Threats != null && HasThreatStrip(combat);
        if (!(radar || watch || warning || retreat || strip)) return;

        var viewport = ImGui.GetMainViewport();
        var em = ImGui.GetFontSize();
        var editing = RadarOptionsVisible;
        var size = editing ? radarSizeDraft ?? cfg.PvpRadarSize : cfg.PvpRadarSize;
        if (!PvpRadarLayout.Create(viewport.WorkPos, viewport.WorkSize, em, size, radar, watch,
            cfg.PvpPredictGuard, cfg.PvpRetreat, out var layout, cfg.PvpRadarStyle)) return;
        var width = layout.Width;
        var line = layout.Line;
        var radius = layout.Radius;
        var height = layout.Height(warning, retreat);
        var movable = radar && !cfg.PvpRadarLocked;
        var percent = new Vector2(cfg.PvpRadarX, cfg.PvpRadarY);
        if (editing && movable) percent = new(radarXDraft ?? percent.X, radarYDraft ?? percent.Y);
        // The CC fallback and the independent radar share the live minimap policy.
        // Keep previews and standalone text alerts independent of the game HUD.
        var layers = radar && !preview && combat.PvPMapZone != 0 && MinimapLayerLink.Current is 3 or 4 or 5 or 6
            ? radarLayers : null;
        if (layers != null && !layers.CaptureRadar()) return;
        // Continue an existing drag even past the screen edge, but don't start a
        // new one until the radar is known to have a drawable region this frame.
        var moving = movable && radarDrag.HasValue && ImGui.GetFrameCount() - radarGrabFrame == 1;
        var origin = moving ? DragRadar(combat.Preferences, layout, percent, height, layers) :
            layout.Origin(percent.X, percent.Y);
        var extent = new Vector2(width, height);
        if (!RadarIntersectsViewport(origin, extent)) return;
        var draw = layers == null ? ImGui.GetForegroundDrawList(viewport) : ImGui.GetBackgroundDrawList(viewport);
        if (layers != null)
        {
            if ((draw.Flags & ImDrawListFlags.AllowVtxOffset) == 0 && draw.VtxCurrentIdx > 39000) return;
            // The threat strip can sit above or below the drag rectangle.
            var margin = new Vector2(em, strip ? line + em : em);
            if (!layers.Begin(draw, origin - margin, origin + extent + margin)) return;
        }
        using var clip = new RadarClip(layers, draw);
        if (movable && !moving) DragRadar(combat.Preferences, layout, percent, height, layers);
        var colors = editing && radarColorDraft != null ? radarColorDraft : cfg.PvpRadarColors;
        if (!(radar || watch || warning || retreat))
        {
            DrawThreatStrip(draw, combat, colors, origin, origin + new Vector2(width, line), em);
            return;
        }
        uint white = colors.HudText, muted = colors.HudSecondary, amber = colors.Warning, mint = colors.HudMove;
        var panel = ToolboxUi.Backdrop(PvpRadarColors.Opacity(colors.HudBack, 176));
        var compact = layout.Style == RadarStyle.Compact;
        var columnX = origin.X;
        var columnWidth = 2 * layout.Center.X;
        if (compact)
        {
            draw.AddRectFilled(origin, origin + new Vector2(width, line + .45f * em), panel, .5f * em);
            if (watch || warning || retreat)
                draw.AddRectFilled(origin + new Vector2(0, layout.InfoY - .26f * em),
                    origin + new Vector2(width, height), panel, .5f * em);
        }
        else if (layout.Style == RadarStyle.Side)
        {
            draw.AddRectFilled(origin, origin + new Vector2(columnWidth, height), panel, .5f * em);
            var rows = (watch ? 2 : 0) + (warning ? 1 : 0) + (retreat ? 1 : 0);
            if (rows > 0)
                draw.AddRectFilled(origin + new Vector2(layout.InfoX, layout.InfoY - .45f * em),
                    origin + new Vector2(width, layout.InfoY + rows * line + .5f * em), panel, .5f * em);
        }
        else draw.AddRectFilled(origin, origin + new Vector2(width, height), panel, .5f * em);
        if (movable) draw.AddRect(origin, origin + new Vector2(width, height), mint, .5f * em);
        var y = origin.Y + .45f * em;
        void Label(float fraction, string text, uint color)
        {
            var x = columnX + columnWidth * fraction - ImGui.CalcTextSize(text).X * .5f;
            DredgenTheme.Label(draw, new Vector2(x, y), color, text);
        }

        static Vector2 RightAngle(Vector2 v) => new(-v.Y, v.X);
        var retreatDirection = Vector2.Zero;
        if (radar)
        {
            var camera = Vector2.Zero;
            if (cfg.PvpRadarFollowCamera) combat.TryRadarCamera(out camera);
            var angle = editing ? radarAngleDraft ?? cfg.PvpRadarAngle : cfg.PvpRadarAngle;
            var axes = RadarAxes.From(angle, camera);
            if (retreat && float.IsFinite(view.SafeAngle)) retreatDirection = axes.Heading(view.SafeAngle);
            var frame = preview ? null : combat.RequestMapFrame();
            if (frame != null && frame.Zone != combat.TacticalMapCenter.Zone) frame = null;
            if (preview && cfg.PvpMapView == 1)
                frame = PreviewMapFrame(view, PvpMapSheet.All[0], reach, cfg.PvpMap.MinimapRange);
            // Rendering and skill history have independent radii. Prefer live world positions.
            ReadOnlySpan<PvpAwareness.Contact> contacts = frame == null ? view.Contacts : frame.Players;
            var liveCounts = frame == null ? default : PvpWorldMap.CountPlayers(frame);
            (int Enemies, int Allies) counts = frame == null ? view.RadarCounts(reach) :
                (liveCounts.CloseEnemies, liveCounts.CloseAllies);
            Label(.18f, preview ? "预览" : $"敌 {counts.Enemies}", colors.Enemy);
            Label(.5f, $"{reach}m", white);
            Label(.82f, preview ? $"{outer:0.#}m" : $"友 {counts.Allies}", colors.Ally);
            y += line;
            var center = origin + layout.Center;
            if (cfg.PvpMapView == 1 && frame != null &&
                PvpMapSheet.Find(frame.Zone) is { } overview)
            {
                if (!preview) combat.UpdateLens(frame);
                var largeAxes = PvpWorldMap.LargeAxes(cfg.PvpMap, frame) ?? RadarAxes.From(0, default);
                retreatDirection = retreat && float.IsFinite(view.SafeAngle)
                    ? largeAxes.Heading(view.SafeAngle) : Vector2.Zero;
                PvpWorldMap.RenderOverview(draw, textures, frame, overview, center, radius, em, colors,
                    retreatDirection, cfg.PvpMap, preview ? null : combat);
            }
            else
            {
                var scale = radius / outer;
                var (zone, originXZ) = combat.TacticalMapCenter;
                var layerMap = preview ? PvpMapSheet.All[0] : PvpMapSheet.Find(zone);
                if (preview) originXZ = layerMap!.Center;
                else if (frame != null) originXZ = new(frame.Self.X, frame.Self.Z);
                if (cfg.PvpMapView == 0 && layerMap != null && textures != null)
                    PvpWorldMap.DrawLocalTerrain(draw, textures, layerMap, originXZ, center, radius, axes, cfg.PvpMap, outer, colors);
                else draw.AddCircleFilled(center, radius, PvpRadarColors.Opacity(colors.Canvas, compact ? (byte)186 : (byte)114));
                var rings = colors.DistanceRings(frame == null ? view.NearestEnemySquared : liveCounts.Nearest, reach, outer);
                var stroke = MathF.Max(1.5f, em * .095f);
                draw.AddCircle(center, radius, rings.Outer, 0, stroke);
                var ringRadius = reach * scale;
                draw.AddLine(center - Vector2.UnitY * radius, center + Vector2.UnitY * radius, PvpRadarColors.Opacity(colors.Grid, 64));
                draw.AddLine(center - Vector2.UnitX * radius, center + Vector2.UnitX * radius, PvpRadarColors.Opacity(colors.Grid, 64));
                var markerSize = MathF.Min(.32f * radius, .7f * em + .095f * radius);
                var northDirection = axes.Screen(-Vector2.UnitY);
                var nearNorth = Vector2.Dot(northDirection, retreatDirection) > .78f;
                var northInset = nearNorth ? 1.32f * markerSize + .5f * em : .5f * em;
                var north = center + northDirection * MathF.Max(.72f * em, radius - northInset);
                DredgenTheme.Label(draw, north - ImGui.CalcTextSize("北") * .5f, colors.North, "北");
                if (!preview && layout.Style == RadarStyle.Classic) Label(.85f, $"{outer:0.#}m", muted);

                // When the rings coincide, leave the outer stroke visible around the inner one.
                var inner = MathF.Min(ringRadius, radius - stroke * 1.4f);
                if (reach <= outer) draw.AddCircle(center, MathF.Max(1, inner), rings.Inner, 0, stroke);
                if (frame != null && (cfg.PvpMap.FieldMarkers && frame.HasField ||
                    PvpCrystalCourse.Find(frame.Zone) != null))
                {
                    var edge = new Vector2(radius);
                    draw.PushClipRect(center - edge, center + edge, true);
                    try
                    {
                        PvpWorldMap.DrawCourse(draw, frame, new(originXZ, center, scale), center - edge, center + edge,
                            em, colors, axes, radius);
                        if (cfg.PvpMap.FieldMarkers && frame.HasField)
                            PvpWorldMap.DrawField(draw, frame, new(originXZ, center, scale), center - edge, center + edge,
                            PvpWorldMap.MiniFieldUnit(em), colors, axes, radius);
                    }
                    finally { draw.PopClipRect(); }
                }
                if (!preview)
                {
                    var bounds = new Vector2(radius);
                    PvpWorldMap.DrawThreatLinks(draw, combat, zone, contacts, center, scale, axes,
                        center - bounds, center + bounds, em, colors, radius, layers);
                }
                // Crowds often overlap. Paint ordinary contacts first, then in-range enemies and threats.
                for (var layer = 0; layer < 3; ++layer)
                foreach (ref readonly var c in contacts)
                {
                    if (c.Hp <= 0 || c.DistanceSquared > outer * outer || PvpRadarColors.Layer(c, reach) != layer) continue;
                    var p = center + axes.Screen(new(c.X, c.Z)) * scale;
                    DrawRadarContact(draw, p, em, colors, c, reach, cfg.PvpMap);
                }
                PvpWorldMap.DrawSelf(draw, center, em, axes.Heading(frame?.Rotation ?? view.Heading), Math.Max(1, inner), default, 0, colors);
                if (retreatDirection != Vector2.Zero)
                    DrawRetreatDirection(draw, center, radius, markerSize, retreatDirection,
                        reach <= outer ? MathF.Max(1, inner) : 0, colors.RetreatGreen);
            }
        }

        columnX = origin.X + layout.InfoX;
        columnWidth = layout.InfoWidth;
        y = origin.Y + layout.InfoY;
        if (watch)
        {
            // Each column is the most recent observed use among visible enemies, never a cooldown estimate.
            var (guard, purify, limit) = LastEnemyActions(view);
            static string Age(float seconds) => seconds < 0 ? "—" : $"{(int)seconds}秒前";
            if (compact)
            {
                static string ShortAge(float seconds) => seconds < 0 ? "—" : $"{(int)seconds}s";
                Label(.17f, $"防 {ShortAge(guard)}", white);
                Label(.5f, $"净 {ShortAge(purify)}", white);
                Label(.83f, $"极 {ShortAge(limit)}", white);
            }
            else
            {
                Label(.18f, "敌防御", muted);
                Label(.5f, "敌净化", muted);
                Label(.82f, "敌极限技", muted);
                y += line;
                Label(.18f, Age(guard), white);
                Label(.5f, Age(purify), white);
                Label(.82f, Age(limit), white);
            }
            y += line;
        }
        if (warning)
        {
            Label(.5f, $"{(view.ShouldGuard ? "防御" : "警戒")}  锁定 {view.Targeting}  来袭 {view.Attackers}", amber);
            y += line;
        }
        if (retreat)
        {
            var hint = "建议撤退  ·  留意退路";
            if (float.IsFinite(view.SafeAngle))
            {
                hint = $"建议撤退  ·  {RetreatBearing(view.SafeAngle)}";
            }
            // Reuse the reserved text row so entering and leaving danger never moves the dial.
            var middle = new Vector2(columnX + columnWidth / 2, y + .5f * em);
            var half = new Vector2(columnWidth / 2 - .3f * em, .63f * em);
            var ink = RetreatContrast(colors.RetreatGreen);
            draw.AddRectFilled(middle - half, middle + half, colors.RetreatGreen, .24f * em);
            var textWidth = ImGui.CalcTextSize(hint).X;
            var shift = retreatDirection != Vector2.Zero && textWidth + 1.6f * em < 2 * half.X ? .65f * em : 0;
            if (shift > 0)
            {
                var icon = middle - Vector2.UnitX * (textWidth / 2 + shift);
                var back = icon - retreatDirection * (.32f * em);
                var wing = RightAngle(retreatDirection) * (.36f * em);
                draw.AddTriangleFilled(icon + retreatDirection * (.47f * em), back + wing, back - wing, ink);
            }
            DredgenTheme.Label(draw, new Vector2(middle.X - textWidth / 2 + shift, y), ink, hint);
            y += line;
        }
        if (strip)
        {
            // Keep the drag surface and original dial anchored even when observations change.
            var top = new Vector2(columnX, y + .16f * em);
            if (top.Y + line > viewport.WorkPos.Y + viewport.WorkSize.Y)
                top.Y = origin.Y - line - .12f * em;
            if (top.Y >= viewport.WorkPos.Y)
                DrawThreatStrip(draw, combat, colors, top, top + new Vector2(columnWidth, line), em);
        }
    }

    internal static (float Guard, float Purify, float Limit) LastEnemyActions(PvpAwareness view)
    {
        float guard = -1, purify = -1, limit = -1;
        static float Latest(float last, float age) => age >= 0 && (last < 0 || age < last) ? age : last;
        foreach (ref readonly var c in view.Contacts)
        {
            if (!c.Enemy) continue;
            guard = Latest(guard, c.GuardAgo);
            purify = Latest(purify, c.PurifyAgo);
            limit = Latest(limit, c.LimitAgo);
        }
        return (guard, purify, limit);
    }

    internal static string RetreatBearing(float angle) => ((int)MathF.Round(angle * (4 / MathF.PI)) & 7) switch
    {
        0 => "南", 1 => "东南", 2 => "东", 3 => "东北",
        4 => "北", 5 => "西北", 6 => "西", _ => "西南"
    };

    internal static void DrawRetreatDirection(ImDrawListPtr draw, Vector2 center, float radius, float size,
        Vector2 d, float reach, uint tint)
    {
        if (d.LengthSquared() is not (>= .99f and <= 1.01f) || !(radius > 0 && size > 0)) return;
        var ink = RetreatContrast(tint);
        var angle = MathF.Atan2(d.Y, d.X);
        if (reach > 0 && float.IsFinite(reach))
        {
            // The short arc sits on the actual attack ring. If the rings meet,
            // the existing outer chevrons already indicate its direction.
            var width = Math.Clamp(.43f * size, 2.7f, 7f);
            var spread = Math.Clamp(1.6f * width / reach, .012f, .48f);
            var notch = center + d * reach;
            var wing = new Vector2(-d.Y, d.X) * width;
            void Tick(uint color, float thickness)
            {
                draw.PathArcTo(center, reach, angle - spread, angle + spread, 10);
                draw.PathStroke(color, ImDrawFlags.None, thickness);
                if (radius >= reach && radius - reach <= 1.32f * size + 1.45f * width) return;
                if (radius < reach && reach - radius <= .45f * size) return;
                draw.PathLineTo(notch - wing);
                draw.PathLineTo(notch + d * (width * 1.26f));
                draw.PathLineTo(notch + wing);
                draw.PathStroke(color, ImDrawFlags.None, thickness);
            }
            Tick(ink, .36f * width + 1.85f);
            Tick(tint, Math.Max(1.4f, .36f * width));
        }
        var side = new Vector2(-d.Y, d.X) * (.78f * size);
        var tip = center + d * (radius - .09f * size);
        // Bracket the two chevrons with short arcs just inside the outer ring.
        var gap = 1.12f * size / radius;
        var span = gap + .32f;
        void Stroke(uint color, float thickness)
        {
            var r = radius - .28f * size;
            draw.PathArcTo(center, r, angle - span, angle - gap, 10);
            draw.PathStroke(color, ImDrawFlags.None, thickness);
            draw.PathArcTo(center, r, angle + gap, angle + span, 10);
            draw.PathStroke(color, ImDrawFlags.None, thickness);
            for (var i = 0; i < 2; ++i)
            {
                var head = tip - d * (i * .51f * size);
                var back = head - d * (.51f * size);
                draw.PathLineTo(back + side);
                draw.PathLineTo(head);
                draw.PathLineTo(back - side);
                draw.PathStroke(color, ImDrawFlags.None, thickness);
            }
        }
        Stroke(ink, .40f * size);
        Stroke(tint, .22f * size);
    }
}
