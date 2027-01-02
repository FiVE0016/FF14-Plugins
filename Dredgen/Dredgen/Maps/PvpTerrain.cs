using System.IO.Compression;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace LocalToolkit;

// Immutable world-space polylines. A sheet is inflated and simplified only on first
// use, off the game thread. No navigation plugin, game objects or GPU resources here.
internal sealed partial class PvpTerrain
{
    private enum Kind : byte { Contour, Boundary, Cliff, Lower }
    private const int MaxChunk = 65;
    private readonly record struct Strip(Kind Type, int Height, Vector2 Low, Vector2 High, Vector2[] Points);
    private readonly Strip[][] detail;
    private readonly long vectorBytes;
    internal float CrystalDiameter { get; private init; }
    // One UI writer. Publish a new, small index only on a first visit to a
    // sheet; the sampler can safely inspect completed tasks without a lock.
    private static Dictionary<string, Task<PvpTerrain?>> Pending = new(StringComparer.Ordinal);

    // Called on the draw thread only. A failed sheet leaves the native maps untouched.
    internal static PvpTerrain? Ready(PvpMapSheet sheet)
    {
        if (sheet.Vectors is not { } name) return null;
        if (!Pending.TryGetValue(name, out var task))
        {
            task = Task.Run(() =>
            {
                try { return Load(sheet); }
                catch (Exception) { return null; }
            });
            Volatile.Write(ref Pending, new Dictionary<string, Task<PvpTerrain?>>(Pending, StringComparer.Ordinal)
            {
                [name] = task
            });
        }
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    internal static bool Failed(PvpMapSheet sheet) => sheet.Vectors is { } name &&
        Pending.TryGetValue(name, out var task) && task.IsCompleted &&
        (!task.IsCompletedSuccessfully || task.Result == null);

    internal static PvpTerrain Load(PvpMapSheet sheet)
    {
        using var compressed = typeof(PvpTerrain).Assembly.GetManifestResourceStream(sheet.Vectors!)
            ?? throw new InvalidDataException(sheet.Code);
        using var stream = new GZipStream(compressed, CompressionMode.Decompress);
        return DecodeVectors(stream, sheet.IsCrystal ? sheet.Center : null);
    }

    internal static PvpTerrain Decode(Stream stream) => DecodeVectors(stream, null);

    private static PvpTerrain DecodeVectors(Stream stream, Vector2? crystalCenter)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, true);
        if (reader.ReadUInt32() != 0x50414D44 || reader.ReadInt32() != 1)
            throw new InvalidDataException("Invalid DMAP header");
        var count = reader.ReadInt32();
        if (count is < 1 or > 100_000) throw new InvalidDataException("Invalid DMAP path count");
        var paths = new List<Strip>(count);
        var remaining = 1_000_000;
        var radiusSquared = 0f;
        for (var i = 0; i < count; ++i)
        {
            var kind = (Kind)reader.ReadByte();
            var altitude = reader.ReadInt16();
            var n = reader.ReadInt32();
            if (kind > Kind.Lower || n < 2 || n > remaining) throw new InvalidDataException("Invalid DMAP strip");
            remaining -= n;
            var data = new Vector2[n];
            stream.ReadExactly(MemoryMarshal.AsBytes(data.AsSpan()));
            foreach (var point in data)
            {
                if (!(MathF.Abs(point.X) < 4096 && MathF.Abs(point.Y) < 4096))
                    throw new InvalidDataException("Invalid DMAP coordinate");
                // Measure the unsimplified arena once, around the same pivot used for rotation.
                if (crystalCenter is { } center)
                    radiusSquared = MathF.Max(radiusSquared, Vector2.DistanceSquared(point, center));
            }
            // Preserve the shared endpoint when splitting a long border into cullable sections.
            for (var j = 0; j < n - 1; j += MaxChunk - 1)
            {
                var last = Math.Min(n, j + MaxChunk);
                var lo = data[j];
                var hi = lo;
                for (var k = j + 1; k < last; ++k)
                {
                    lo = Vector2.Min(lo, data[k]);
                    hi = Vector2.Max(hi, data[k]);
                }
                if (lo == hi) continue;
                paths.Add(new(kind, altitude, lo, hi, n <= MaxChunk ? data : data[j..last]));
            }
        }
        if (paths.Count == 0 || stream.ReadByte() != -1) throw new InvalidDataException("Invalid DMAP length");
        return new(paths) { CrystalDiameter = 2 * MathF.Sqrt(radiusSquared) };
    }

    private PvpTerrain(List<Strip> raw)
    {
        // All ink is white. Prefer long silhouettes across the whole arena over
        // small details if a 16-bit draw list runs low on space.
        static float Importance(Strip s) => Vector2.DistanceSquared(s.Low, s.High) *
            (s.Type switch { Kind.Lower => .08f, Kind.Contour => 1f, _ => 2f });
        raw.Sort(static (a, b) => Importance(b).CompareTo(Importance(a)));
        ReadOnlySpan<float> tolerance = [0, .14f, .45f, 1.1f, 2.1f];
        detail = new Strip[tolerance.Length][];
        detail[0] = raw.ToArray();
        // Count retained array payloads during decoding, never each minute
        // on the game thread. Unchanged polylines reuse level zero points.
        long stripCount = raw.Count, pointCount = 0;
        Span<Vector2> scratch = stackalloc Vector2[MaxChunk];
        for (var level = 1; level < detail.Length; ++level)
        {
            var output = new List<Strip>(raw.Count);
            var epsilon = tolerance[level];
            foreach (var strip in raw)
            {
                if (level == 1) pointCount += strip.Points.Length;
                if (Vector2.DistanceSquared(strip.Low, strip.High) < epsilon * epsilon) continue;
                var points = strip.Points;
                var n = 1;
                scratch[0] = points[0];
                Simplify(points, epsilon * epsilon, scratch, ref n);
                if (n < 2 || n == 2 && scratch[0] == scratch[1]) continue;
                if (n != points.Length) pointCount += n;
                output.Add(n == points.Length ? strip : strip with { Points = scratch[..n].ToArray() });
            }
            detail[level] = output.ToArray();
            stripCount += output.Count;
        }
        vectorBytes = stripCount * Unsafe.SizeOf<Strip>() + pointCount * Unsafe.SizeOf<Vector2>();
    }

    // Ramer–Douglas–Peucker in metres. Work is bounded by MaxChunk, including on closed loops.
    private static void Simplify(ReadOnlySpan<Vector2> path, float limit, Span<Vector2> result, ref int count)
    {
        var start = path[0];
        var delta = path[^1] - start;
        var inv = 1 / Math.Max(delta.LengthSquared(), 1e-10f);
        var split = 0;
        var worst = limit;
        for (var i = 1; i + 1 < path.Length; i++)
        {
            var point = path[i] - start;
            var residual = point - delta * Math.Clamp(Vector2.Dot(point, delta) * inv, 0, 1);
            var error = residual.LengthSquared();
            if (error > worst) { worst = error; split = i; }
        }
        if (split == 0) { result[count++] = path[^1]; return; }
        Simplify(path[..(split + 1)], limit, result, ref count);
        Simplify(path[split..], limit, result, ref count);
    }

    internal static int Spacing(float scale, int requested)
    {
        // At small scales draw only a subset of requested levels, always at the same elevations.
        var level = scale switch { < .45f => 8, < .85f => 5, < 1.5f => 4, < 3f => 2, _ => 1 };
        return Math.Max(1, (level + requested - 1) / requested) * requested;
    }
}
