using System.Numerics;

namespace LocalToolkit;

// Coordinates in these ground samples are world X and Z, not flag coordinates.
// Rival Wings and the legacy training map have no local elevation samples.
internal sealed record PvpMapSheet(uint Zone, string Name, string Code, Vector2 Center, float Span, int Interval)
{
    internal string Tile { get; } = Interval > 0 ? $"Dredgen.Maps.{Code}.png" : $"ui/map/{Code}/00/{Code}00_m.tex";
    // Coarse world-space outlines for the three fields without an elevation
    // survey. No native texture or elevation estimate is required to draw them.
    internal string? Vectors { get; } = Interval > 0 ? $"Dredgen.Maps.{Code}.dmap" :
        Zone is 376 or 729 or 791 ? $"Dredgen.Maps.field{Zone}.dmap" : null;
    internal bool IsLargeBattle => Zone is 376 or 431 or 554 or 729 or 791 or 888 or 1273 or 1313;
    internal bool SupportsNative => IsLargeBattle || Vectors != null;
    internal uint BattlefieldMapId => Zone switch
    {
        376 or 1273 => 167, 431 => 242, 554 => 296, 729 => 412,
        791 => 488, 888 => 568, 1313 => 1119, _ => 0,
    };
    internal string BackgroundPath { get; } = $"ui/map/{Code}/00/{Code}00_m.tex";
    internal bool IsCrystal => Zone is 1032 or 1033 or 1034 or 1116 or 1138 or 1293 or 1357;
    internal static readonly PvpMapSheet[] All =
    [
        new(888, "昂萨哈凯尔", "e3p1", new(-20, 20), 555, 3),
        new(431, "尘封秘岩", "s2p1", new(-10, 10), 790, 4),
        new(554, "荣誉野", "r2p1", new(0, 16), 724, 4),
        new(1273, "加尔提诺平原周边遗迹群", "l1p3", new(0, 0), 762, 4),
        new(1313, "沃刻其特", "y6p1", new(0, 0), 726, 5),
        new(1032, "角力学校", "s5p1", new(0, 0), 204, 1),
        new(1033, "火山之心", "s5p2", new(0, -4), 165, 1),
        new(1034, "九霄云上", "s5p3", new(0, 0), 220, 1),
        new(1116, "机关大殿", "s5p4", new(0, 0), 188, 1),
        new(1138, "赤土红沙", "s5p5", new(0, 0), 252, 1),
        new(1293, "海岸斗场", "s5p6", new(100, 100), 212, 1),
        new(1357, "休兵书库", "s5p7", new(100, 100), 191, 1),
        new(250, "狼狱停船场", "s1p1", new(55, -23), 257, 2),
        new(791, "隐塞", "w1p1", new(0, 0), 2048, 0),
        new(729, "距骨研究所", "d2p1", new(0, 0), 2048, 0),
        new(149, "狼狱演习场", "s1p5", new(0, 0), 1024, 0),
    ];

    internal static PvpMapSheet? Find(uint zone)
    {
        // The two duty variants of each CC arena use the same terrain. Territory 376
        // has its own older layout, so do not apply 1273's height field to it.
        var id = zone switch
        {
            1058 => 1032u, 1059 => 1033u, 1060 => 1034u, 1117 => 1116u,
            1139 => 1138u, 1294 => 1293u, 1358 => 1357u, _ => zone,
        };
        foreach (var layer in All)
            if (layer.Zone == id) return layer;
        return zone == 376 ? OldFrontline : null;
    }

    private static readonly PvpMapSheet OldFrontline = new(376, "加尔提诺平原周边遗迹群（旧）", "l1p3", Vector2.Zero, 2048, 0);
}

// Terrain and all markers share one transform. Zoom about the cursor, even
// on a non-square canvas. Native pin data always uses north up (+Z points down).
internal readonly record struct PvpMapProjection(Vector2 Center, Vector2 Midpoint, float PixelsPerMeter)
{
    internal const int MaxZoom = 50;
    internal Vector2 Project(Vector2 world) => Midpoint + (world - Center) * PixelsPerMeter;
    internal Vector2 World(Vector2 screen) => Center + (screen - Midpoint) / PixelsPerMeter;
    internal Vector2 ZoomCenter(Vector2 pointer, float ratio) =>
        World(pointer) - (pointer - Midpoint) / (PixelsPerMeter * ratio);

    internal static PvpMapProjection Fit(Vector2 topLeft, Vector2 size, Vector2 center, float span, float zoom) =>
        new(center, topLeft + size * .5f, MathF.Min(size.X, size.Y) / span * zoom);

    // The northernmost edge of l1p3 is exactly at the sheet boundary. Leave
    // room on both sides for the widest pen and its anti-aliasing fringe.
    internal static PvpMapProjection FitCanvas(Vector2 topLeft, Vector2 size, Vector2 center, float span, float zoom)
    {
        var inset = new Vector2(Math.Clamp(Math.Min(size.X, size.Y) * .05f, 0, 4));
        return Fit(topLeft + inset, size - 2 * inset, center, span, zoom);
    }
}
