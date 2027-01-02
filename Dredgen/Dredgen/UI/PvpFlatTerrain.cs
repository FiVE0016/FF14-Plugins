using System.Numerics;

namespace LocalToolkit;

internal sealed partial class PvpTerrain
{
    // Large fields keep drawing tactical information during a cold vector
    // load, or if a bundle is unreadable. Never substitute a map texture.
    internal static readonly PvpTerrain CoordinateGrid = CreateGrid();

    private static PvpTerrain CreateGrid()
    {
        var lines = new List<Strip>();
        for (var pos = -1000; pos <= 1000; pos += 100)
        {
            var a = new Vector2(-1024, pos);
            var b = new Vector2(1024, pos);
            lines.Add(new(Kind.Boundary, 0, a, b, [a, b]));
            a = new Vector2(pos, -1024);
            b = new Vector2(pos, 1024);
            lines.Add(new(Kind.Boundary, 0, a, b, [a, b]));
        }
        return new(lines);
    }
}
