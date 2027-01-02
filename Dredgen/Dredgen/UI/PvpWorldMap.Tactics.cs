using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    private static readonly Dictionary<string, long> RetryTexture = new();
    internal static int TextureRetryCount => Volatile.Read(ref textureRetryCount);
    private static int textureRetryCount;
    internal readonly record struct MapCounts(int Allies, int Enemies, int Dead, int CloseAllies, int CloseEnemies, float Nearest);

    internal static MapCounts CountPlayers(PvpMapFrame frame)
    {
        int allies = 0, enemies = 0, dead = 0, closeAllies = 0, closeEnemies = 0;
        var nearest = float.PositiveInfinity;
        foreach (ref readonly var actor in frame.Players.AsSpan())
        {
            if (actor.Id == 0) continue;
            if (actor.Hp <= 0) { ++dead; continue; }
            var close = actor.DistanceSquared <= frame.Range * frame.Range;
            if (actor.Enemy)
            {
                ++enemies;
                nearest = MathF.Min(nearest, actor.DistanceSquared);
                if (close) ++closeEnemies;
            }
            else
            {
                ++allies;
                if (close) ++closeAllies;
            }
        }
        return new(allies, enemies, dead, closeAllies, closeEnemies, nearest);
    }

    private static bool DrawTerrain(ImDrawListPtr draw, ITextureProvider? textures, PvpMapProjection camera,
        PvpMapSheet layer, PvpMapSettings settings, PvpRadarColors colors, RadarAxes? axes = null)
    {
        var vectors = PvpTerrain.Ready(layer) ?? (layer.IsLargeBattle ? PvpTerrain.CoordinateGrid : null);
        if (vectors is { } terrain)
        {
            terrain.Draw(draw, camera, settings, axes, 0, colors);
            return true;
        }
        // Flat maps and a corrupt vector bundle may still be previewed. Do not stretch a
        // bitmap over the game map or flash one while an asynchronous load is in progress.
        return (layer.Vectors == null || PvpTerrain.Failed(layer)) && DrawLayer(draw, textures, camera, layer, axes);
    }

    private static bool DrawLayer(ImDrawListPtr draw, ITextureProvider? textures, PvpMapProjection camera,
        PvpMapSheet layer, RadarAxes? axes = null)
    {
        if (layer.IsLargeBattle || textures == null || Environment.TickCount64 < RetryTexture.GetValueOrDefault(layer.Tile)) return false;
        try
        {
            var texture = layer.Interval > 0 ? textures.GetFromManifestResource(typeof(PvpWorldMap).Assembly, layer.Tile)
                : textures.GetFromGame(layer.Tile);
            if (texture.GetWrapOrDefault() is not { } tile) return false;
            var half = new Vector2(layer.Span * .5f);
            var offset = new Vector2(half.X, -half.Y);
            var tint = layer.Interval > 0 ? 0xFFFFFFFFu : 0xFF737373u;
            if (axes is { } orientation)
            {
                // Rotate the actual sheet about the player using the very same axes as
                // the contacts. Clipping geometry avoids sampling or tiling past the edges.
                Vector2 Corner(Vector2 v) => camera.Midpoint + orientation.Screen(layer.Center + v - camera.Center) * camera.PixelsPerMeter;
                draw.AddImageQuad(tile.Handle, Corner(-half), Corner(offset), Corner(half), Corner(-offset),
                    Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY, tint);
            }
            else draw.AddImage(tile.Handle, camera.Project(layer.Center - half), camera.Project(layer.Center + half),
                Vector2.Zero, Vector2.One, tint);
            return true;
        }
        catch (Exception)
        {
            RetryTexture[layer.Tile] = Environment.TickCount64 + 5000;
            Volatile.Write(ref textureRetryCount, RetryTexture.Count);
            return false;
        }
    }

    internal static void DrawLocalTerrain(ImDrawListPtr draw, ITextureProvider textures, PvpMapSheet layer,
        Vector2 me, Vector2 center, float radius, RadarAxes axes, PvpMapSettings settings, float meters, PvpRadarColors colors)
    {
        var edge = new Vector2(radius);
        draw.PushClipRect(center - edge, center + edge, true);
        try
        {
            draw.AddRectFilled(center - edge, center + edge, colors.Canvas | 0xFF000000u);
            DrawTerrain(draw, textures, new(me, center, radius / meters), layer, settings, colors, axes);
        }
        finally { draw.PopClipRect(); }
    }

    private static void DrawReach(ImDrawListPtr draw, Vector2 me, float scale, PvpMapFrame frame, PvpRadarColors colors,
        MapCounts counts, float unit)
    {
        var rings = colors.DistanceRings(counts.Nearest, frame.Range);
        var meters = ViewRadius(frame, PvpAwareness.Radius);
        var outer = scale * meters;
        var outerInk = counts.Nearest <= meters * meters ? colors.OuterAlert : colors.OuterClear;
        var width = Math.Max(1.25f, unit * .084f);
        var inner = Math.Max(1, frame.Range * scale);
        if (frame.Display.ShowFootprint)
        {
            draw.AddCircle(me, outer, 0xCF050505, 128, width + 2);
            draw.AddCircle(me, outer, outerInk, 128, width);
        }
        draw.AddCircle(me, inner, 0xCF050505, 96, width + 2);
        draw.AddCircle(me, inner, rings.Inner, 96, width);
    }

    // An overview uses the same world snapshot as the main map, including players beyond 100 m.
    internal static void DrawOverview(ImDrawListPtr draw, ITextureProvider? textures, PvpMapFrame frame,
        PvpMapSheet layer, Vector2 center, float radius, float unit, PvpRadarColors colors, Vector2 retreat,
        PvpMapSettings settings) =>
        RenderOverview(draw, textures, frame, layer, center, radius, unit, colors, retreat, settings, null);

    internal static void RenderOverview(ImDrawListPtr draw, ITextureProvider? textures, PvpMapFrame frame,
        PvpMapSheet layer, Vector2 center, float radius, float unit, PvpRadarColors colors, Vector2 retreat,
        PvpMapSettings settings, PvpCombatModule? combat)
    {
        var size = new Vector2(radius);
        var canvas = PvpMapProjection.FitCanvas(center - size, size * 2, layer.Center, layer.Span, 1);
        var origin = new Vector2(frame.Self.X, frame.Self.Z);
        var axes = LargeAxes(settings, frame);
        draw.PushClipRect(center - size, center + size, true);
        try
        {
            var camera = LargeProjection(canvas, frame, draw.CmdHeader.ClipRect, settings.LargeFollowCamera);
            var me = FieldPoint(origin, camera, axes);
            draw.AddRectFilled(center - size, center + size, colors.Canvas | 0xFF000000u);
            if (!DrawTerrain(draw, textures, camera, layer, settings, colors, axes))
                DrawGrid(draw, center - size, center + size, camera, layer.Span, axes, colors);
            var counts = CountPlayers(frame);
            DrawReach(draw, me, camera.PixelsPerMeter, frame, colors, counts, unit);
            var em = Math.Clamp(.065f * radius, .6f * unit, unit);
            DrawCourse(draw, frame, camera, center - size, center + size, em, colors, axes);
            if (settings.FieldMarkers && frame.HasField)
                DrawField(draw, frame, camera, center - size, center + size, em, colors, axes);
            DrawThreatLinks(draw, combat, frame.Zone, frame.Players, me, camera.PixelsPerMeter, axes,
                center - size, center + size, em, colors);
            for (var pass = 0; pass <= 2; ++pass)
            foreach (ref readonly var actor in frame.Players.AsSpan())
            {
                if (actor.Hp <= 0 || PvpRadarColors.Layer(actor, frame.Range) != pass) continue;
                MaintenancePanel.DrawRadarContact(draw, FieldPoint(origin + new Vector2(actor.X, actor.Z), camera, axes), em, colors, actor, frame.Range, settings);
            }
            DrawMapSelf(draw, me, frame, camera.PixelsPerMeter, em, axes, colors);
            if (retreat != Vector2.Zero)
                MaintenancePanel.DrawRetreatDirection(draw, me,
                    Math.Clamp(camera.PixelsPerMeter * ViewRadius(frame, settings.MinimapRange), 2 * em, radius * .7f),
                    em * .64f, retreat, Math.Max(1, frame.Range * camera.PixelsPerMeter), colors.RetreatGreen);
            DrawNorth(draw, center + new Vector2(1, -1) * (radius - 1.23f * em), em * .85f, axes, colors.North);
        }
        finally { draw.PopClipRect(); }
    }

    private static void DrawTacticalInfo(ImDrawListPtr draw, PvpCombatModule combat, PvpMapFrame frame,
        Vector2 start, Vector2 end, Vector2 me, float scale, float unit, RadarAxes? axes = null)
    {
        var cfg = combat.Preferences.Current;
        var view = combat.Awareness;
        if (!cfg.PvpTacticalHud) return;
        var monitored = view.Active && combat.TacticalMapCenter.Zone == frame.Zone;
        var top = start + new Vector2(unit * .6f);
        void Row(string text, uint color)
        {
            var w = ImGui.CalcTextSize(text).X;
            draw.AddRectFilled(top - new Vector2(.25f * unit), top + new Vector2(w + .3f * unit, 1.13f * unit), PvpRadarColors.Opacity(cfg.PvpRadarColors.HudBack, 227));
            DredgenTheme.Label(draw, top, color, text);
            top.Y += 1.43f * unit;
        }
        if (monitored && cfg.PvpPredictGuard && view.Danger)
            Row($"{(view.ShouldGuard ? "防御" : "警戒")}   锁定 {view.Targeting}   来袭 {view.Attackers}", cfg.PvpRadarColors.Warning);
        if (monitored && cfg.PvpRetreat && view.Retreat)
        {
            var text = "建议撤退 · 留意退路";
            if (float.IsFinite(view.SafeAngle))
            {
                var heading = RetreatHeading(cfg, view, axes ?? RadarAxes.From(0, default));
                var distance = MathF.Min(Math.Min(end.X - start.X, end.Y - start.Y) * .39f, scale * ViewRadius(frame, cfg.PvpMap.MinimapRange));
                MaintenancePanel.DrawRetreatDirection(draw, me, Math.Max(2 * unit, distance), unit, heading,
                    Math.Max(1, frame.Range * scale), cfg.PvpRadarColors.RetreatGreen);
                text = "建议撤退 · " + MaintenancePanel.RetreatBearing(view.SafeAngle);
            }
            Row(text, cfg.PvpRadarColors.RetreatGreen);
        }
        if (monitored && cfg.PvpEnemyWatch)
        {
            var (guard, purify, limit) = MaintenancePanel.LastEnemyActions(view);
            static string Age(float value) => value < 0 ? "—" : $"{(int)value}s";
            Row($"敌防 {Age(guard)}   净 {Age(purify)}   极 {Age(limit)}", cfg.PvpRadarColors.HudText);
        }
        if (combat.Threats == null || combat.ThreatZone != frame.Zone || !MaintenancePanel.HasThreatStrip(combat)) return;
        // The original-map shortcut occupies the right side of the first row.
        var space = MathF.Min(end.X - top.X - unit, unit * (top.Y < start.Y + unit ? 13 : 19));
        if (space < 8 * unit || top.Y + 3 * unit > end.Y) return;
        var at = top - new Vector2(.25f, .16f) * unit;
        MaintenancePanel.DrawThreatStrip(draw, combat, cfg.PvpRadarColors, at, at + new Vector2(space, 1.24f * unit), unit);
    }
}
