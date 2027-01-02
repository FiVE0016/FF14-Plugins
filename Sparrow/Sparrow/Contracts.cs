using System.Numerics;

namespace Sparrow;

internal enum TravelMode { Ground, Flight, Dive }

internal readonly record struct MapPin(uint Territory, Vector2 Point)
{
    internal Vector3 AtHeight(float y) => new(Point.X, y, Point.Y);

    internal bool MatchesDive(uint zone, TravelMode mode, Vector2 requested) =>
        mode == TravelMode.Dive && zone != 0 && Territory == zone && Point == requested &&
        float.IsFinite(Point.LengthSquared());
}

internal interface ITerrain
{
    bool TryStep(Vector3 from, Vector3 toward, TravelMode mode, out Vector3 point);
    bool Clear(Vector3 from, Vector3 to, TravelMode mode);
}

internal interface IRisk
{
    float Cost(Vector3 from, Vector3 to);
}
