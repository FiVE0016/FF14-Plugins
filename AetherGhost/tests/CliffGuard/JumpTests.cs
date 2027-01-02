using LocalToolkit;
using System.Numerics;

internal static class JumpTests
{
    internal static void Run(Action<bool, string> check)
    {
        const ushort cross = (1 << 1) | (1 << 3) | (1 << 5) | (1 << 7);
        static GroundSample Solid(Vector3 _) => GroundSample.Underfoot;
        foreach (var zone in new uint[] { 730, 1372 })
        foreach (var sx in new[] { -1, 1 })
        foreach (var sz in new[] { -1, 1 })
        foreach (var reverse in new[] { false, true })
        {
            var a = ShinryuFloor.Resolve(zone, new(0, -380, 0), cross)!.Value;
            var s = reverse ? 1 : -1;
            var pos = new Vector3(sx * (10 + .40f * s), -380, sz * (10 + .53f * s));
            var unit = Vector2.Normalize(new Vector2(sx, sz)) * -s;
            bool Plan(CliffArena arena, Vector3 start, Vector2 step, int n = 9) =>
                CliffJumpPolicy.Create(arena, true, n, start, step, true, Solid, out _);
            check(CliffJumpPolicy.Create(a, true, 9, pos, unit, true, Solid, out var route), "centre/corner path both ways");
            check(route.Tile == (reverse ? 4 : (sx < 0 ? 0 : 2) + (sz < 0 ? 0 : 6)), "confirmed destination cell");
            check(Plan(a, pos with { Z = sz * (10 + .40f * s) }, unit), "exactly tangent to two gaps");
            check(!Plan(a, pos, unit, 8), "unknown grid cannot launch");
            check(!Plan(a, pos, unit * .4f), "slow joystick");
            check(!Plan(a, pos with { Y = 620 }, unit), "wrong floor");
            check(!Plan(a, pos, -unit), "moving away");
            check(!Plan(a, pos, new(sx, 0)), "cardinal direction into broken cell");
            check(!Plan(a, new(0, -380, 0), unit), "too far from edge");
            check(!Plan(a, pos, new(float.NaN, 0)), "invalid input");
            var changed = a with { BrokenTiles = (ushort)(cross | (1 << route.Tile)) };
            check(!Plan(changed, pos, unit), "broken landing");
            check(!CliffJumpPolicy.Supported(changed, route, Solid), "tile disappeared while jumping");
            check(CliffJumpPolicy.InCorridor(route, route.At(.65f), unit), "preserve flight over corner");
            check(!CliffJumpPolicy.InCorridor(route, route.At(.65f), new(-unit.Y, unit.X)), "dangerous air turn");
            check(!CliffJumpPolicy.InCorridor(route, route.At(8), unit), "expired corridor");
            check(!CliffJumpPolicy.InCorridor(route, route.At(.7f), Vector2.Zero), "no forced movement");
            var drift = Vector2.Normalize(unit + new Vector2(-unit.Y, unit.X) * .6f);
            check(CliffJumpPolicy.Correct(route, route.At(.6f), drift, out var fixedStep) &&
                Vector2.Distance(fixedStep, unit) < .0001f, "restore forward trajectory over unsupported corner");
            check(!CliffJumpPolicy.Correct(route, route.At(.6f), -unit, out _), "do not reverse retreat");
            check(!CliffJumpPolicy.Correct(route, route.At(.6f), default, out _), "do not move after release");
        }

        static GroundSample Gap(Vector3 p) => p.X is > .2f and < 1.5f ? GroundSample.Empty : GroundSample.Underfoot;
        static bool Jump(CliffArena a, Func<Vector3, GroundSample>? sample, bool drop = true) =>
            CliffJumpPolicy.Create(a, false, 0, default, Vector2.UnitX, drop, sample, out _);
        check(Jump(default, Gap), "probe-only confirmed short gap");
        check(!Jump(default, Gap, false), "must have an impending drop");
        check(!Jump(default, null), "no probe");
        check(!Jump(default, Solid), "no gap");
        check(!Jump(default, p => p.X > 0 ? GroundSample.Empty : GroundSample.Underfoot), "open cliff");
        check(!Jump(default, p => p.X > 2 ? GroundSample.Surface : Gap(p)), "lower floor");
        check(!Jump(default, p => p.Z > .2f ? GroundSample.Unknown : Gap(p)), "unknown landing flank");
        check(!Jump(default, p => p.X is > 4 and < 5 ? GroundSample.Empty : Gap(p)), "hole inside runway");
        check(!Jump(new(0, 0, 5, true), Gap), "never jump beyond arena");
        check(!Jump(OzmaFloor.Arena, Gap), "no blind transition between decks");
    }
}
