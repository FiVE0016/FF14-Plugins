using System.Numerics;

namespace Sparrow;

internal readonly record struct AtlasView(string Status, IReadOnlyList<Vector3> FullPath, int Next,
    AtlasMesh.FloorMap? Region, float Speed, int Repairs);
