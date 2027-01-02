using System.Numerics;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;

namespace LocalToolkit;

internal sealed unsafe partial class CliffGuardModule
{
    // Unlike manual cliff protection, automatic movement requires positive
    // evidence of ground, including in instances without a registered outline.
    internal bool EvadeFloor(uint zone, Vector3 from, Vector2 to, out Vector3 landing)
    {
        landing = default;
        var bg = Collision();
        if (bg == null || zone == 0 || ReadGround(from) != GroundSample.Underfoot) return false;
        var start = new Vector2(from.X, from.Z);
        var length = Vector2.Distance(start, to);
        if (!(length is >= 1 and <= 30)) return false;
        var fixedArena = CliffArena.For(zone);
        if (ShinryuFloor.IsShinryu(zone) || zone == OzmaFloor.Territory)
        {
            if (territory != zone || arena.Size <= 0 || !OnCurrentFloor(from) ||
                ShinryuFloor.HasGrid(zone) && lowerDeck && observedTiles != 9) return false;
            fixedArena = arena;
        }

        var filter = new RaycastMaterialFilter { Mask = 0x2000, Value = 0x2000 };
        var unit = (to - start) / length;
        var direction = new Vector3(unit.X, 0, unit.Y);
        RaycastHit hit = default;
        ReadOnlySpan<float> heights = [.35f, 1.25f];
        foreach (var height in heights)
        {
            var ray = from + height * Vector3.UnitY;
            if (bg->RaycastMaterialFilter(&hit, &ray, &direction, length, 1, (int*)&filter)) return false;
        }

        var down = -Vector3.UnitY;
        var steps = (int)MathF.Ceiling(length);
        for (var i = 1; i <= steps + 8; i++)
        {
            Vector2 at;
            if (i <= steps) at = Vector2.Lerp(start, to, (float)i / steps);
            else
            {
                var (sin, cos) = MathF.SinCos((i - steps) * MathF.PI / 4);
                at = to + .75f * new Vector2(sin, cos);
            }
            if (fixedArena is { } area && CliffGuardPolicy.UnsafeLanding(area, start, at)) return false;
            var ray = new Vector3(at.X, from.Y + 1.25f, at.Y);
            if (!bg->RaycastMaterialFilter(&hit, &ray, &down, 2.5f, 1, (int*)&filter) ||
                !(MathF.Abs(hit.Point.Y - from.Y) < .65f)) return false;
            if (i == steps) landing = new(to.X, hit.Point.Y, to.Y);
        }
        return true;
    }
}
