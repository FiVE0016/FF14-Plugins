using System.Numerics;
using LocalToolkit;

internal static class PvpMapTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(PvpMapSheet.Find(0) == null && PvpMapSheet.Find(128) == null, "No stale PvP tile outside PvP");
        check(PvpMapSheet.Find(1357) == PvpMapSheet.Find(1358) && PvpMapSheet.Find(376) != PvpMapSheet.Find(1273),
            "shared CC arena and separate legacy terrain");
        foreach (var map in PvpMapSheet.All)
        foreach (var size in new Vector2[] { new(400, 260), new(800, 900), new(1000, 500) })
        {
            var offset = new Vector2(-1900, 52);
            var p = PvpMapProjection.Fit(offset, size, map.Center, map.Span, 1);
            var mid = offset + size / 2;
            check(p.Project(map.Center) == mid, $"world centre {map.Code}");
            var half = new Vector2(Math.Min(size.X, size.Y) / 2);
            var canvas = PvpMapProjection.FitCanvas(offset, size, map.Center, map.Span, 1);
            check(Vector2.Distance(canvas.Project(map.Center - new Vector2(map.Span / 2)),
                mid - half + new Vector2(4)) < .001f, $"outer strokes fit on canvas {map.Code}");
            check(Vector2.Distance(p.Project(map.Center - new Vector2(map.Span / 2)), mid - half) < .001f,
                $"north west corner {map.Code}");
            var point = map.Center + new Vector2(29, -51);
            var marker = p.Project(point);
            check(marker.X > mid.X && marker.Y < mid.Y && Vector2.Distance(p.World(marker), point) < .001f,
                $"north up and inverse {map.Code}");
            var zoom = PvpMapProjection.Fit(offset, size, p.ZoomCenter(marker, 3), map.Span, 3);
            check(Vector2.Distance(zoom.Project(point), marker) < .001f, $"zoom pivot {map.Code}");
            var highZoom = PvpMapProjection.Fit(offset, size, p.ZoomCenter(marker, 50), map.Span, PvpMapProjection.MaxZoom);
            check(Vector2.Distance(highZoom.Project(point), marker) < .01f, $"50x zoom pivot {map.Code}");
            check(Vector2.Distance(p.Project(map.Center + new Vector2(0, 140)), mid) > p.PixelsPerMeter * 100,
                "global coordinates do not clamp to radar radius");
        }
    }
}
