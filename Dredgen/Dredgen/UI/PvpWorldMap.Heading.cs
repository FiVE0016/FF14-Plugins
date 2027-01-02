using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    internal static RadarAxes? LargeAxes(PvpMapSettings settings, PvpMapFrame? frame, bool placingFlag = false)
    {
        if (placingFlag || !settings.LargeFollowCamera || frame == null ||
            frame.Look.LengthSquared() is not (> .000001f and < float.PositiveInfinity)) return null;
        return RadarAxes.From(0, frame.Look);
    }

    // Use the rectangle after PushClipRect intersects the map with its parent
    // and viewport. The native map's panned origin remains untouched for pins
    // and for converting the game's published markers to world coordinates.
    internal static PvpMapProjection LargeProjection(PvpMapProjection original, PvpMapFrame? frame,
        Vector4 clip, bool centerPlayer)
    {
        if (!centerPlayer || frame == null || !(clip.X < clip.Z && clip.Y < clip.W)) return original;
        var player = new Vector2(frame.Self.X, frame.Self.Z);
        var midpoint = new Vector2(clip.X + clip.Z, clip.Y + clip.W) * .5f;
        return float.IsFinite(player.LengthSquared()) && float.IsFinite(midpoint.LengthSquared())
            ? new(player, midpoint, original.PixelsPerMeter) : original;
    }

    internal static Vector2 WorldDelta(Vector2 pixels, float scale, RadarAxes? axes) =>
        (axes?.World(pixels) ?? pixels) / scale;

    internal static Vector2 ZoomAt(PvpMapProjection camera, Vector2 cursor, float ratio, RadarAxes? axes) =>
        camera.Center + WorldDelta(cursor - camera.Midpoint, camera.PixelsPerMeter, axes) * (1 - 1 / ratio);

    // Keep north perceptible even when it points straight down. The glyph
    // stays upright and the nearby arrow uses the same axes as the terrain.
    private static void DrawNorth(ImDrawListPtr draw, Vector2 pivot, float unit, RadarAxes? axes, uint ink)
    {
        if (!axes.HasValue)
        {
            DredgenTheme.Label(draw, pivot - ImGui.CalcTextSize("N") * .5f, ink, "N");
            return;
        }
        var dir = axes.Value.Screen(-Vector2.UnitY);
        var side = new Vector2(-dir.Y, dir.X) * (.23f * unit);
        var tip = pivot + dir * (1.15f * unit);
        var back = pivot + dir * (.58f * unit);
        draw.AddCircleFilled(pivot, unit * 1.21f, 0xCD050508, 24);
        draw.AddTriangleFilled(tip, back + side, back - side, ink);
        DredgenTheme.Label(draw, pivot - ImGui.CalcTextSize("N") * .5f, ink, "N");
    }

    internal static float ViewRadius(PvpMapFrame frame, float fallback) =>
        frame.MiniRange > 0 && float.IsFinite(frame.MiniRange) ? frame.MiniRange : fallback;

    // A fixed dot marks the player. Bearings are on the relevant circumference,
    // so moving the camera never turns the marker at the player's feet.
    internal static void DrawSelf(ImDrawListPtr draw, Vector2 center, float unit, Vector2 heading,
        float reach, Vector2 look, float outer, PvpRadarColors colors)
    {
        var dot = Math.Clamp(unit * .16f, 1.65f, 3.5f);
        var width = Math.Clamp(unit * .115f, 1.4f, 3);
        var size = Math.Clamp(unit * .26f, 2.6f, 6f);
        if (outer > 0 && look.LengthSquared() is > .99f and < 1.01f)
        {
            // Constant apparent width, even when the two circles coincide.
            var angle = MathF.Atan2(look.Y, look.X);
            var arc = Math.Clamp(1.9f * size / outer, .045f, .52f);
            draw.PathArcTo(center, outer, angle - arc, angle + arc, 12);
            draw.PathStroke(0xFF050509, ImDrawFlags.None, width + 3);
            draw.PathArcTo(center, outer, angle - arc, angle + arc, 12);
            draw.PathStroke(colors.Sight, ImDrawFlags.None, width + 1);
            var mark = center + look * outer;
            draw.AddLine(mark, mark + look * (size * 1.4f), 0xFF050509, width + 2.6f);
            draw.AddLine(mark, mark + look * (size * 1.4f), colors.Sight, width);
        }
        if (reach > 0 && heading.LengthSquared() is > .99f and < 1.01f)
        {
            // When zoomed far out the range can be smaller than a single dot.
            // Keep the chevron outside the dot while retaining the true circle.
            var point = center + heading * Math.Max(reach, dot + 1.5f);
            var side = new Vector2(-heading.Y, heading.X);
            var tip = point + heading * (size * .93f);
            var tail = point - heading * Math.Min(size * .42f, Math.Max(0, reach - dot - 2));
            draw.AddTriangleFilled(tip + heading, tail + side * (size + 1) - heading,
                tail - side * (size + 1) - heading, 0xFF030305);
            draw.AddTriangleFilled(tip, tail + side * size, tail - side * size, colors.Facing);
        }
        draw.AddCircleFilled(center, dot + 1.25f, 0xFF000000, 16);
        draw.AddCircleFilled(center, dot, colors.You, 16);
    }

    private static void DrawMapSelf(ImDrawListPtr draw, Vector2 center, PvpMapFrame frame, float scale, float unit,
        RadarAxes? axes, PvpRadarColors colors)
    {
        var heading = new Vector2(MathF.Sin(frame.Rotation), MathF.Cos(frame.Rotation));
        DrawSelf(draw, center, unit, axes?.Screen(heading) ?? heading, frame.Range * scale,
            axes?.Screen(frame.Look) ?? frame.Look,
            frame.Display.ShowFootprint ? ViewRadius(frame, PvpAwareness.Radius) * scale : 0, colors);
    }
}
