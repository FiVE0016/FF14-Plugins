using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class PvpTerrain
{
    // UI-thread caches. Rebuild only after leaving the padded window, not when
    // the actor takes a step or the camera rotates. Keep importance order intact.
    private sealed class TerrainWindow
    {
        private Strip[]? source;
        private Vector2 min, max;
        private readonly List<Strip> nearby = [];
        internal volatile int BufferSlots;

        internal ReadOnlySpan<Strip> Select(Strip[] all, Vector2 low, Vector2 high)
        {
            var span = high - low;
            if (all.Length < 450 || Math.Min(span.X, span.Y) > 510) return all;
            if (all != source || low.X < min.X || low.Y < min.Y || high.X > max.X || high.Y > max.Y ||
                max.X - min.X > span.X * 2 + 48 || max.Y - min.Y > span.Y * 2 + 48)
            {
                var buffer = Vector2.Clamp(span * .14f, new(15), new(45));
                min = low - buffer;
                max = high + buffer;
                nearby.Clear();
                foreach (ref readonly var strip in all.AsSpan())
                    if (strip.High.X >= min.X && strip.High.Y >= min.Y && strip.Low.X <= max.X && strip.Low.Y <= max.Y)
                        nearby.Add(strip);
                BufferSlots = nearby.Capacity;
                source = all;
            }
            return CollectionsMarshal.AsSpan(nearby);
        }
    }

    private readonly TerrainWindow[] windows = Enumerable.Range(0, 10).Select(_ => new TerrainWindow()).ToArray();

    // A sheet owns one fixed-view cache. Never retain ImGui pointers or buffers.
    // Include the starting vertex only when it affects our 16-bit budget.
    private const int VertexLimit = 49000;
    private readonly record struct ViewKey(PvpMapProjection Camera, Vector4 Clip, PvpMapSettings Settings, PvpRadarColors Colors,
        ImDrawListFlags Flags, float FringeScale, uint StartVertex);
    private ViewKey previousView;
    private ProjectedLines? projected;

    private sealed class ProjectedLines
    {
        // Count == 0 represents a pair of endpoints for AddLine. Preserve that
        // call for dashes because ImGui aligns them differently from polylines.
        private readonly record struct Path(int Count, uint Ink, float Width);
        private readonly List<Path> paths = [];
        private readonly List<Vector2> points = [];
        internal bool Ready;
        internal volatile int BufferBytes;

        internal void Complete()
        {
            BufferBytes = paths.Capacity * Unsafe.SizeOf<Path>() + points.Capacity * Unsafe.SizeOf<Vector2>();
            Ready = true;
        }

        internal void Begin()
        {
            paths.Clear();
            points.Clear();
            Ready = false;
        }

        internal void Polyline(ReadOnlySpan<Vector2> vertices, uint ink, float width)
        {
            points.AddRange(vertices);
            paths.Add(new(vertices.Length, ink, width));
        }

        internal void Dash(Vector2 from, Vector2 to, uint ink, float width)
        {
            points.Add(from);
            points.Add(to);
            paths.Add(new(0, ink, width));
        }

        internal void Replay(ImDrawListPtr draw, bool offsets)
        {
            var i = 0;
            var data = CollectionsMarshal.AsSpan(points);
            foreach (ref readonly var path in CollectionsMarshal.AsSpan(paths))
            {
                if (!offsets && draw.VtxCurrentIdx > VertexLimit) break;
                if (path.Count == 0)
                {
                    draw.AddLine(data[i], data[i + 1], path.Ink, path.Width);
                    i += 2;
                }
                else
                {
                    draw.AddPolyline(ref data[i], path.Count, path.Ink, ImDrawFlags.None, path.Width);
                    i += path.Count;
                }
            }
        }
    }

    // Width is specified in screen pixels. Subpixel widths use partial coverage because
    // the ImGui line rasterizer clamps anti-aliased strokes to a minimum of one pixel.
    private static (float Width, uint Ink) Stroke(float pixels, uint alpha, uint tint)
    {
        var opacity = Math.Clamp((int)MathF.Round(Math.Min(1, pixels) * alpha), 1, 255);
        return (Math.Max(1, pixels), PvpRadarColors.Opacity(tint, (byte)opacity));
    }

    internal void Draw(ImDrawListPtr draw, PvpMapProjection camera, PvpMapSettings settings,
        RadarAxes? rotation, float circle, PvpRadarColors colors)
    {
        var clip = draw.CmdHeader.ClipRect;
        var scale = camera.PixelsPerMeter;
        if (!(scale > 0 && scale < 8192 && clip.X < clip.Z && clip.Y < clip.W)) return;
        var offsets = (draw.Flags & ImDrawListFlags.AllowVtxOffset) != 0;
        ProjectedLines? capture = null;
        if (!rotation.HasValue && circle == 0)
        {
            var key = new ViewKey(camera, clip, settings, colors, draw.Flags, draw.FringeScale, offsets ? 0 : draw.VtxCurrentIdx);
            if (previousView != key)
            {
                // Wait for a second identical view before recording. Following
                // a player, dragging, and zooming should not rebuild a cache.
                previousView = key;
                if (projected != null) projected.Ready = false;
            }
            else if (projected is { Ready: true })
            {
                projected.Replay(draw, offsets);
                return;
            }
            else
            {
                capture = projected ??= new();
                capture.Begin();
            }
        }
        var axes = rotation ?? RadarAxes.From(0, default);
        var a = new Vector2(clip.X, clip.Y);
        var b = new Vector2(clip.Z, clip.W);
        var half = (b - a) * .5f;
        var invX = new Vector2(-axes.Forward.Y, axes.Forward.X);
        var invY = -axes.Forward;
        var delta = (a + half - camera.Midpoint) / scale;
        var center = camera.Center + invX * delta.X + invY * delta.Y;
        var margin = (Vector2.Abs(invX) * half.X + Vector2.Abs(invY) * half.Y + new Vector2(4)) / scale;
        var disk = circle / scale;
        if (circle > 0)
        {
            center = camera.Center;
            margin = new Vector2(disk);
        }
        var low = center - margin;
        var high = center + margin;
        var level = scale switch { < .65f => 3, < 1.75f => 2, < 5 => 1, _ => 0 };
        var interval = Spacing(scale, settings.ContourInterval);
        var major = Stroke(settings.MajorWidth, 232, colors.MajorLine);
        var minor = Stroke(settings.LineWidth, 194, colors.MinorLine);
        var edge = ReferenceEquals(this, CoordinateGrid) ? Stroke(1, 42, colors.Grid) : Stroke(settings.BoundaryWidth, 255, colors.BoundaryLine);
        var cliff = Stroke(settings.CliffWidth, 237, colors.CliffLine);
        var lower = Stroke(settings.LineWidth, 153, colors.LowerLine);
        bool Visible(in Strip strip)
        {
            if (strip.High.X < low.X || strip.High.Y < low.Y || strip.Low.X > high.X || strip.Low.Y > high.Y)
                return false;
            var size = (strip.High - strip.Low) * scale;
            if (size.LengthSquared() < 1.4f) return false;
            if (circle > 0 && Vector2.DistanceSquared(center, Vector2.Clamp(center, strip.Low, strip.High)) > disk * disk)
                return false;
            return strip.Type switch
            {
                Kind.Contour => settings.ShowContours && strip.Height % interval == 0,
                Kind.Boundary => settings.ShowBoundaries || ReferenceEquals(this, CoordinateGrid),
                Kind.Cliff => settings.ShowCliffs,
                _ => settings.ShowLower && level < 3,
            };
        }
        // Without base-vertex offsets the whole list shares 65,535 indices.
        // Coarsen the entire visible scene before emitting any vertices. Reserve
        // space for radar marks, lettering and a second map in the same list.
        var view = rotation.HasValue || circle > 0 ? detail.Length : 0;
        var candidates = windows[view + level].Select(detail[level], low, high);
        if (!offsets)
        {
            var budget = Math.Min(41000, VertexLimit - (int)draw.VtxCurrentIdx);
            while (level + 1 < detail.Length)
            {
                var cost = 0;
                foreach (ref readonly var strip in candidates)
                {
                    if (!Visible(strip)) continue;
                    cost += strip.Points.Length * (strip.Type == Kind.Lower ? 8 : 4);
                    if (cost > budget) break;
                }
                if (cost <= budget) break;
                ++level;
                candidates = windows[view + level].Select(detail[level], low, high);
            }
        }
        Span<Vector2> pixels = stackalloc Vector2[MaxChunk];
        foreach (ref readonly var strip in candidates)
        {
            if (!Visible(strip)) continue;
            if (!offsets && draw.VtxCurrentIdx > VertexLimit) break;
            var pen = strip.Type switch
            {
                Kind.Contour => strip.Height % (5 * interval) == 0 ? major : minor,
                Kind.Boundary => edge,
                Kind.Cliff => cliff,
                _ => lower,
            };
            var points = strip.Points;
            var r = Math.Max(0, circle - pen.Width * .5f - 1f);
            var inside = true;
            for (var i = 0; i < points.Length; i++)
            {
                var p = axes.Screen(points[i] - camera.Center) * scale;
                pixels[i] = camera.Midpoint + p;
                if (circle > 0 && p.LengthSquared() > r * r) inside = false;
            }
            if (inside && strip.Type != Kind.Lower)
            {
                draw.AddPolyline(ref pixels[0], points.Length, pen.Ink, ImDrawFlags.None, pen.Width);
                capture?.Polyline(pixels[..points.Length], pen.Ink, pen.Width);
                continue;
            }
            var phase = 0f;
            for (var i = 1; i < points.Length; i++)
            {
                var from = pixels[i - 1];
                var to = pixels[i];
                if (!inside && !ClipDisk(ref from, ref to, camera.Midpoint, r)) continue;
                if (strip.Type != Kind.Lower)
                {
                    draw.AddLine(from, to, pen.Ink, pen.Width);
                    continue;
                }
                // Dashed lines for a lower passage. Clip long segments before expanding
                // dashes, otherwise the work grows with zoom even far outside the view.
                if (!ClipBox(ref from, ref to, a, b)) continue;
                var length = Vector2.Distance(from, to);
                if (length < .01f) continue;
                var direction = (to - from) / length;
                for (var d = -phase; d < length; d += 8)
                {
                    if (d + 4 <= 0) continue;
                    if (!offsets && draw.VtxCurrentIdx > VertexLimit) break;
                    var start = from + direction * Math.Max(0, d);
                    var end = from + direction * Math.Min(length, d + 4);
                    draw.AddLine(start, end, pen.Ink, pen.Width);
                    capture?.Dash(start, end, pen.Ink, pen.Width);
                }
                phase = (phase + length) % 8;
            }
        }
        capture?.Complete();
    }

    internal static bool ClipDisk(ref Vector2 a, ref Vector2 b, Vector2 center, float r)
    {
        var v = b - a;
        var p = a - center;
        var length2 = v.LengthSquared();
        if (length2 < 1e-8f || r <= 0) return false;
        var t = -Vector2.Dot(p, v) / length2;
        var distance2 = (p + t * v).LengthSquared();
        if (distance2 >= r * r) return false;
        var reach = MathF.Sqrt((r * r - distance2) / length2);
        var lo = Math.Max(t - reach, 0);
        var hi = Math.Min(t + reach, 1);
        if (lo >= hi) return false;
        b = a + hi * v;
        a += lo * v;
        return true;
    }

    private static bool ClipBox(ref Vector2 a, ref Vector2 b, Vector2 min, Vector2 max)
    {
        var delta = b - a;
        var lo = 0f;
        var hi = 1f;
        for (var i = 0; i < 2; i++)
        {
            var d = delta[i];
            if (MathF.Abs(d) < 1e-6f)
            {
                if (a[i] < min[i] || a[i] > max[i]) return false;
                continue;
            }
            var u = (min[i] - a[i]) / d;
            var v = (max[i] - a[i]) / d;
            lo = Math.Max(lo, Math.Min(u, v));
            hi = Math.Min(hi, Math.Max(u, v));
            if (hi <= lo) return false;
        }
        b = a + hi * delta;
        a += lo * delta;
        return true;
    }
}
