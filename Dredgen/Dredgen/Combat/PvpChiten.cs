using System.Numerics;

namespace LocalToolkit;

// A visible Chiten can add Kuzushi to the attacker. Nebula (3051) and
// Wreath of Ice (4316) reflect damage but cannot cause that interaction.
internal static class PvpChiten
{
    internal const uint Status = 1240;
    internal static bool Direct(ReadOnlySpan<uint> effects) => effects.Contains(Status);

    internal enum Shape : byte { None, Circle, Cone, Line, Cross, Path, BothWays }
    internal readonly record struct Contact(Vector3 Position, float Radius);
    internal readonly record struct Area(Shape Shape, float Length, float HalfWidth = 0);

    // Read the final CN action row, not a combo root. Several initial casts
    // use a different shape on their actual damage effect.
    internal static Area Footprint(uint id, uint castType, float effect, float width,
        bool directed, bool fireSplash = false, bool serpentBlood = false)
    {
        if (fireSplash || id is 41470 or 29095 or 29412) return new(Shape.Circle, 5);
        if (id == 39186) return new(Shape.Circle, serpentBlood ? 15 : 6);
        if (id == 29532) return new(Shape.Path, 0, width * .5f);
        if (id == 29097) return new(Shape.BothWays, effect, width * .5f);
        if (id == 29094) return new(Shape.Circle, 10); // pull first, then field
        if (id is 43252 or 29673 or 29514) return new(Shape.Circle, effect);
        // Positive party actions, retreat, barriers and heals are not attacks.
        // Self centred damage is explicit so a shared radius is not enough.
        if (!directed && id is not (29080 or 29130 or 29131 or 29253 or 29422 or
            >= 29423 and <= 29427 or 29469 or 29470 or 29481 or 29483 or 29496 or 29499 or
            29526 or 29527 or 29528 or 29657 or 29736 or 41433 or 41438 or 41442 or 41505 or
            41511 or 43243)) return default;
        if (effect <= 0) return default;
        return castType switch
        {
            2 => new(Shape.Circle, effect),
            3 => new(Shape.Cone, effect),
            4 => new(Shape.Line, effect, width * .5f),
            11 => new(Shape.Cross, effect, width * .5f),
            _ => default,
        };
    }

    // CN action rows supply no Omen or opening angle for player cones.
    // Use the same estimated 60° half-angle as the scattergun collateral check.
    // A hitbox touching an edge counts. Only observable positions are used.
    internal static bool Covers(Area area, Vector3 origin, Vector3 aim, float facing, Contact contact)
    {
        if (area.Shape == Shape.None) return false;
        var radius = MathF.Max(contact.Radius, 0);
        var reach = area.Length + radius;
        if (area.Shape == Shape.Circle)
            return Vector3.DistanceSquared(aim, contact.Position) <= reach * reach;
        var from = area.Shape == Shape.Cross ? aim : origin;
        var relative = contact.Position - from;
        var delta = aim - origin;
        var line = new Vector2(delta.X, delta.Z);
        var length = line.Length();
        var forward = area.Shape == Shape.BothWays || length < .01f
            ? new Vector2(MathF.Sin(facing), MathF.Cos(facing)) : line / length;
        var along = forward.X * relative.X + forward.Y * relative.Z;
        var side = MathF.Abs(forward.Y * relative.X - forward.X * relative.Z);
        var half = area.HalfWidth + radius;
        return area.Shape switch
        {
            Shape.Cone => relative.LengthSquared() <= reach * reach && along >= -radius &&
                side * .5f <= .8660254f * along + radius,
            Shape.Path => side <= half && along >= -radius && along <= length + radius,
            Shape.Line => side <= half && along >= -radius && along <= reach,
            Shape.BothWays => side <= half && MathF.Abs(along) <= reach,
            Shape.Cross => (side <= half && MathF.Abs(along) <= reach) ||
                (MathF.Abs(along) <= half && side <= reach),
            _ => false,
        };
    }
}
