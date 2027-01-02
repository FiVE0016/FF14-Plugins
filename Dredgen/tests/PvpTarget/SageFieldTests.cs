using System.Numerics;
using static LocalToolkit.PvpSageField;

internal static class SageFieldTests
{
    internal static void Run(Action<bool, string> check)
    {
        static Member Ally(ulong id, float x, uint health, uint max = 100) =>
            new(id, new(x, 0, 0), health, max);
        static bool Flat(Vector3 origin, Vector3 aim, float reach, out Vector3 floor)
        {
            floor = aim;
            return Vector3.DistanceSquared(origin, floor) <= reach * reach;
        }
        static bool Clear(Vector3 _, Vector3 __) => true;
        static Plan Pick(Member[] members, float range = 30, Project? ground = null,
            Func<Vector3, Vector3, bool>? los = null, float radius = 5) =>
            TryPick(default, range, radius, members, ground ?? Flat, los ?? Clear, out var result) ? result : default;
        var self = Ally(1, 0, 49);
        var selected = Ally(2, 6, 36) with { Selected = true };
        var casualty = Ally(3, 34, 5);
        var p = Pick([self, selected, casualty]);
        check(p.Primary.Id == 3 && p.Count == 1 && p.Center.X is >= 29 and <= 30 &&
            Covers(p.Center, casualty.Position, 5), "SGE less healthy reachable target wins over picked close cluster");
        check(Pick([casualty, selected, self]).Primary.Id == 3 &&
            Pick([selected, self with { Hp = 5 }]).Primary.Id == self.Id &&
            Pick([self]).Primary.Id == 1, "SGE priority independent of ordering, protects self in duel");
        check(Pick([selected, casualty with { Hp = 36 }]).Primary.Id == selected.Id &&
            Pick([selected, casualty with { Hp = 359, MaxHp = 1000 }]).Primary.Id == casualty.Id &&
            Pick([selected, casualty with { Hp = 365, MaxHp = 1000 }]).Primary.Id == selected.Id,
            "SGE compare exact HP ratios, selected only breaks a tie");
        var edge = Pick([Ally(3, 35, 3), self]);
        check(edge.Primary.Id == 3 && edge.Center.X == 30 && Pick([Ally(3, 35.01f, 3), self]).Primary.Id == 1 &&
            Pick([Ally(3, 34.99f, 3), self]).Primary.Id == 3, "SGE exact 30+5 boundary included, outside skipped");
        check(Pick([Ally(3, 25, 3), self], 20).Primary.Id == 3 &&
            Pick([Ally(3, 25.1f, 3), self], 20).Primary.Id == 1 &&
            Pick([Ally(3, 35, 3), self], 30, radius: 4).Primary.Id == 1, "SGE respects placement offset and effect radius");
        p = Pick([casualty, Ally(4, 25, 38), self]);
        check(p.Primary.Id == 3 && p.Count == 2 && p.Center.X is >= 29 and <= 30,
            "SGE can share a legal off-center placement with another injured ally");
        check(Pick([self, casualty with { Hp = 0 }, selected with { MaxHp = 0 },
            Ally(0, 2, 1), Ally(0xE0000000, 2, 1), Ally(4, float.NaN, 3),
            Ally(5, float.PositiveInfinity, 1)]).Primary.Id == self.Id &&
            Pick([]).Count == 0, "SGE dead, missing and malformed candidates cannot displace valid ones");
        check(Pick([casualty with { Sheltered = true }, self]).Count == 0 &&
            Pick([casualty, self with { Sheltered = true }]).Primary.Id == 3,
            "SGE keeps relocation for a new casualty when the least healthy member already has our field");
        static bool BlockFar(Vector3 _, Vector3 aim, float __, out Vector3 floor)
        {
            floor = aim;
            return aim.X <= 15;
        }
        check(Pick([self, selected, casualty], ground: BlockFar).Primary.Id == selected.Id &&
            Pick([casualty], ground: BlockFar).Count == 0, "SGE lowest with legal floor, no forced cast at caster");
        static bool BlockCenter(Vector3 _, Vector3 aim, float __, out Vector3 floor)
        {
            floor = aim;
            return Math.Abs(aim.Z) > .5f;
        }
        var off = Ally(4, 18, 3);
        p = Pick([off, self], ground: BlockCenter);
        check(p.Primary.Id == 4 && Math.Abs(p.Center.Z) > .5f && Covers(p.Center, off.Position, 5),
            "SGE alternative beside blocked center remains inside footprint");
        static bool Drop(Vector3 _, Vector3 aim, float __, out Vector3 floor)
        {
            floor = aim with { Y = -4 };
            return true;
        }
        static bool Slide(Vector3 _, Vector3 aim, float __, out Vector3 floor)
        {
            floor = aim with { X = 31 };
            return true;
        }
        check(Pick([off], ground: Drop).Count == 0 && Pick([casualty], ground: Slide).Count == 0 &&
            Pick([off], los: (_, _) => false).Count == 0, "SGE reject wrong floor, out-of-range projection and blocked line");
        check(Pick([self, selected, casualty], los: (_, target) => target.X < 10).Primary.Id == selected.Id &&
            Pick([self, selected], los: (_, target) => target.X > 0).Count == 1,
            "SGE floor-to-player sight applies to primary and secondary protection");
        check(Pick([self, selected], float.NaN).Count == 0 && Pick([self], 0).Count == 0 &&
            Pick([self], 30, radius: 0).Count == 0, "SGE invalid geometry does not request cast");
        var origin = new Vector3(137, 8, -83);
        for (var degrees = 0; degrees < 360; degrees += 15)
        {
            var (sin, cos) = MathF.SinCos(degrees * MathF.PI / 180);
            var diagonal = casualty with { Position = origin + new Vector3(sin, 0, cos) * 34.99f };
            check(TryPick(origin, 30, 5, [diagonal], Flat, Clear, out p) &&
                Vector3.Distance(origin, p.Center) <= 30 && Vector3.Distance(diagonal.Position, p.Center) <= 5,
                $"SGE covered across bearings near maximum reach {degrees}");
        }
    }
}
