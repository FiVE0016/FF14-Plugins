using System.Numerics;

namespace LocalToolkit;

internal sealed partial class PvpTerrain
{
    // The eight CN battlefields all have SizeFactor=100, OffsetX=OffsetY=0.
    // The native image covers the whole 2048m square, including its margins.
    internal const int NativeSide = 2048;
    private const int Middle = NativeSide / 2;
    internal static Vector2 TerrainPixel(Vector2 point) => point + new Vector2(Middle);

    internal static byte[] Rasterize(PvpMapSheet sheet, PvpMapSettings options, byte[]? source,
        CancellationToken stop = default)
    {
        if (!sheet.IsLargeBattle || sheet.BattlefieldMapId == 0) throw new ArgumentOutOfRangeException(nameof(sheet));
        var pixels = new byte[NativeSide * NativeSide * 4];
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        if (sheet.Vectors != null)
        {
            var terrain = Load(sheet);
            foreach (var strip in terrain.detail[0])
            {
                stop.ThrowIfCancellationRequested();
                var major = strip.Height % (5 * options.ContourInterval) == 0;
                var (width, ink) = strip.Type switch
                {
                    Kind.Contour when options.ShowContours && strip.Height % options.ContourInterval == 0 =>
                        major ? (options.MajorWidth, 220) : (options.LineWidth, 156),
                    Kind.Cliff when options.ShowCliffs => (options.CliffWidth, 237),
                    Kind.Boundary when options.ShowBoundaries => (options.BoundaryWidth, 250),
                    Kind.Lower when options.ShowLower => (options.LineWidth, 125),
                    _ => (0f, 0),
                };
                if (ink == 0) continue;
                var phase = 0f;
                var dashed = strip.Type == Kind.Lower;
                for (var i = 1; i < strip.Points.Length; i++)
                {
                    var a = TerrainPixel(strip.Points[i - 1]);
                    var b = TerrainPixel(strip.Points[i]);
                    Line(pixels, a, b, width, ink, dashed ? phase : -1);
                    if (dashed) phase = (phase + Vector2.Distance(a, b)) % 6;
                }
            }
        }

        // Bases are live team-coloured overlays, never baked into this layer.
        return pixels;
    }

    private static void Line(byte[] pixels, Vector2 a, Vector2 b, float width, int ink, float phase)
    {
        var edge = .5f * (width + 1);
        var min = Vector2.Max(Vector2.Zero, Vector2.Min(a, b) - new Vector2(edge));
        var max = Vector2.Min(new Vector2(NativeSide - 1), Vector2.Max(a, b) + new Vector2(edge));
        var d = b - a;
        var length = d.Length();
        if (length < .001f) return;
        var unit = d / length;
        for (var y = (int)min.Y; y <= max.Y; y++)
        for (var x = (int)min.X; x <= max.X; x++)
        {
            var p = new Vector2(x + .5f, y + .5f) - a;
            var t = Math.Clamp(Vector2.Dot(p, unit), 0, length);
            if (phase >= 0 && (t + phase) % 6 > 3.5f) continue;
            var cover = Math.Clamp(edge - (p - t * unit).Length(), 0, 1);
            var value = (byte)(ink * cover);
            var i = (y * NativeSide + x) * 4;
            if (pixels[i] < value) pixels[i] = pixels[i + 1] = pixels[i + 2] = value;
        }
    }
}
