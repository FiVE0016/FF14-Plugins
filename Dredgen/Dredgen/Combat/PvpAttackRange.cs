using System.Numerics;

namespace LocalToolkit;

// Distances are estimates for searching and explaining the native verdict.
// Never manufacture a native failure from the vertical component alone.
internal readonly record struct PvpAttackRange(float Horizontal, float Height, float FlatEdge, float SpaceEdge)
{
    internal enum Result { Unknown, Reachable, Turn, OutOfRange, Elevation, Cover, Invalid }

    internal static PvpAttackRange Measure(Vector3 delta, float radii)
    {
        var flat = MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
        return new(flat, delta.Y, Math.Max(0, flat - radii), Math.Max(0, delta.Length() - radii));
    }

    internal static float SearchEdge(Vector3 delta, float radii, bool directed) =>
        Math.Max(0, (directed ? MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z) : delta.Length()) - radii);

    internal bool Valid => float.IsFinite(SpaceEdge) && float.IsFinite(FlatEdge) && float.IsFinite(Height);
    internal bool HeightBeyond(float range) => range > 0 && FlatEdge <= range && SpaceEdge > range + .01f;

    // 562 and 566 are explicit. 565 may be resolved by turning. Unknown
    // collision data never grants a shot. A clear ray is not a range check.
    internal Result Resolve(float range, uint? native, bool? clear = null, bool turn = false)
    {
        if (!Valid || !(range > 0)) return Result.Unknown;
        if (native == 0) return Result.Reachable;
        if (native == 562) return Result.Cover;
        if (native == 563) return Result.Invalid;
        if (native == 566) return HeightBeyond(range) ? Result.Elevation : Result.OutOfRange;
        if (native is not (null or 565)) return Result.Unknown;
        if (clear == false) return Result.Cover;
        if (native == 565 && turn && FlatEdge <= range) return Result.Turn;
        if (HeightBeyond(range)) return Result.Elevation;
        if (FlatEdge > range) return Result.OutOfRange;
        return native == 565 ? Result.Turn : Result.Unknown;
    }
}
