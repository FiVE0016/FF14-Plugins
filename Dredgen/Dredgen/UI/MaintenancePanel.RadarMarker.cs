using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    internal static void DrawRadarContact(ImDrawListPtr draw, Vector2 center, float em, PvpRadarColors colors,
        in PvpAwareness.Contact contact, int range, PvpMapSettings display)
    {
        var (color, threat, outline) = colors.Marker(contact, range);
        var direction = PvpAwareness.ElevationFor(contact.HeightDelta, display.TriangleAbove, display.TriangleBelow);
        DrawRadarMarker(draw, center, em * (threat ? .21f : .15f), MathF.Max(1.5f, em * .095f),
            direction, color, threat, outline, contact.Dashed, colors,
            contact.Enemy && contact.Hp > 0 && contact.DrinkingElixir, colors.DistanceBars(contact, range));
    }

    // Callers transform the anchor only. A high player's triangle always points towards
    // screen top regardless of the camera, world heading or a manually rotated map.
    internal static void DrawRadarMarker(ImDrawListPtr draw, Vector2 center, float radius, float stroke,
        int direction, uint color, bool threat, uint? outline, bool dashed, PvpRadarColors colors, bool elixir = false,
        PvpRadarColors.Bars? bars = null)
    {
        // Equal bounding boxes for up/down. Keep both the fill and its rim centred on
        // the player's position, with winding preserved for ImGui's anti-aliasing.
        void Triangle(float size, out Vector2 tip, out Vector2 right, out Vector2 left)
        {
            var extent = new Vector2(1.32f, 1.2f) * (direction * size);
            tip = center - new Vector2(0, extent.Y);
            right = center + extent;
            left = center + new Vector2(-extent.X, extent.Y);
        }

        void Fill(float size, uint tint)
        {
            if (direction == 0) draw.AddCircleFilled(center, size, tint, 12);
            else
            {
                Triangle(size, out var tip, out var right, out var left);
                draw.AddTriangleFilled(tip, right, left, tint);
            }
        }

        var border = radius + 1;
        if (outline is { } rim)
        {
            if (!dashed) Fill(border + stroke, rim);
            else if (direction == 0)
            {
                var r = border + stroke * .5f;
                var segments = r < 5 ? 4 : r < 8 ? 6 : 8;
                var step = MathF.Tau / segments;
                for (var i = 0; i < segments; ++i)
                {
                    draw.PathArcTo(center, r, (i - .3f) * step, (i + .3f) * step, 4);
                    draw.PathStroke(rim, ImDrawFlags.None, stroke);
                }
            }
            else
            {
                Triangle(border + stroke * .5f, out var tip, out var right, out var left);
                // Preserve all three corners. At HUD scale the break in each side
                // must remain visible even when the marker is only a few pixels wide.
                void Corner(Vector2 from, Vector2 corner, Vector2 to)
                {
                    draw.PathLineTo(Vector2.Lerp(corner, from, .32f));
                    draw.PathLineTo(corner);
                    draw.PathLineTo(Vector2.Lerp(corner, to, .32f));
                    draw.PathStroke(rim, ImDrawFlags.None, stroke);
                }
                Corner(left, tip, right);
                Corner(tip, right, left);
                Corner(right, left, tip);
            }
            // Separate the rim from a similarly coloured fill (e.g. allied Guard).
            Fill(border, colors.StatusRim);
        }
        else Fill(border, threat ? colors.ThreatRim : PvpRadarColors.Opacity(colors.ContactRim, 190));
        Fill(radius, color);
        if (!elixir && bars == null) return;

        // Stroke outside the existing rim. A filled backing would close the gaps in the terrain dashes.
        var edge = border + (outline.HasValue ? stroke : 0);
        var offset = stroke * .5f + .45f;
        if (elixir)
        {
            // A sloping edge lies 1.32 * 1.2 / hypot(1.32, 2.4) times size from the centre.
            edge += direction == 0 ? offset + .5f : offset / .578f;
            if (direction == 0) draw.AddCircle(center, edge, colors.ElixirOutline, 20, stroke);
            else
            {
                Triangle(edge, out var tip, out var right, out var left);
                draw.AddTriangle(tip, right, left, colors.ElixirOutline, stroke);
            }
        }
        if (bars is not { } pair) return;
        // Keep a gap outside the silhouette and any elixir rim. Axis and
        // position convey the reason even if both colors are customised alike.
        var breadth = MathF.Max(2, radius * .83f);
        var depth = stroke * .5f;
        var axis = pair.Horizontal ? Vector2.UnitY : Vector2.UnitX;
        var half = pair.Horizontal ? new Vector2(breadth, depth) : new Vector2(depth, breadth);
        var extent = direction == 0 ? edge : edge * (pair.Horizontal ? 1.2f : 1.32f);
        // The triangle's mitred tip projects farther than half the stroke.
        var rimDepth = !elixir ? 0 : direction == 0 ? depth : stroke * 1.05f;
        var gap = axis * (extent + rimDepth + depth + 1);
        draw.AddRectFilled(center - gap - half, center - gap + half, pair.Color);
        draw.AddRectFilled(center + gap - half, center + gap + half, pair.Color);
    }
}
