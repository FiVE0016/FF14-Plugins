using System.Numerics;
using Dalamud.Bindings.ImGui;
using State = LocalToolkit.PvpCrystalCourse.Side;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    // Draw behind players, using the exact terrain projection and the radar disk.
    internal static void DrawCourse(ImDrawListPtr draw, PvpMapFrame frame, PvpMapProjection camera,
        Vector2 min, Vector2 max, float size, PvpRadarColors colors, RadarAxes? axes, float disk = 0)
    {
        if (PvpCrystalCourse.Find(frame.Zone) is not { } course || !(camera.PixelsPerMeter > 0)) return;
        var mid = camera.Midpoint;
        if (frame.Display.CrystalRoute)
        {
            var path = course.Points;
            var ink = PvpRadarColors.Opacity(colors.EventLabel, 177);
            var stroke = Math.Clamp(size * .081f, 1.1f, 1.9f);
            var dot = Math.Clamp(size * .33f, 3.4f, 6.6f);
            var previous = FieldPoint(path[0], camera, axes);
            for (var i = 1; i < path.Length; ++i)
            {
                var next = FieldPoint(path[i], camera, axes);
                SiteEdge(draw, previous, next, ink, mid, disk, stroke);
                previous = next;
            }
            for (var i = 0; i < path.Length; ++i)
            {
                var end = i == 0 || i == path.Length - 1;
                if (!end && !course.Checkpoint(i)) continue;
                var p = FieldPoint(path[i], camera, axes);
                if (!Within(p, min, max, mid, disk) ||
                    disk > 0 && Vector2.Distance(mid, p) + dot * 1.6f + stroke > disk) continue;
                var rim = colors.Canvas | 0xFF000000u;
                if (end)
                {
                    var d = new Vector2(dot);
                    draw.AddRectFilled(p - d, p + d, rim);
                    draw.AddRect(p - d, p + d, colors.EventLabel, 0, ImDrawFlags.None, stroke);
                    draw.AddRect(p - d * .45f, p + d * .45f, colors.EventLabel);
                }
                else
                {
                    var h = new Vector2(dot * 1.15f, 0);
                    var v = new Vector2(0, h.X);
                    draw.AddQuadFilled(p - h, p - v, p + h, p + v, rim);
                    draw.AddQuad(p - h, p - v, p + h, p + v, colors.EventLabel, stroke);
                }
            }
        }

        if (!frame.Display.CrystalCapture || frame.Crystal is not { } sample) return;
        var at = FieldPoint(sample.Center, camera, axes);
        var r = camera.PixelsPerMeter * PvpCrystalCourse.Radius;
        if (!float.IsFinite(r) || r <= 0 || !Overlaps(at, r + 3, min, max)) return;
        var color = sample.State switch
        {
            State.Friendly => colors.Ally, State.Hostile => colors.Enemy, _ => colors.NeutralSite
        };
        var width = Math.Clamp(size * .135f, 1.7f, 2.6f);
        if (disk > 0 && MathF.Abs(Vector2.Distance(mid, at) - r) > disk + width) return;
        if (sample.State == State.Contested)
        {
            DottedArc(draw, at, r, 0, 1, color, width, mid, disk);
            return;
        }
        if (disk <= 0 || Vector2.Distance(mid, at) + r + width < disk)
        {
            draw.AddCircle(at, r, 0xDD000000u, 0, width + 1.8f);
            draw.AddCircle(at, r, color, 0, width);
            return;
        }

        // Clip the solid rim even when the crystal center is outside the radar.
        var steps = Math.Clamp((int)(r * 1.25f), 48, 180);
        var start = at + Vector2.UnitX * r;
        for (var i = 1; i <= steps; ++i)
        {
            var angle = MathF.Tau * i / steps;
            var point = at + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * r;
            SiteEdge(draw, start, point, color, mid, disk, width);
            start = point;
        }
    }
}
