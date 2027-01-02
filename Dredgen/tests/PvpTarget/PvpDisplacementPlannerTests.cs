using System.Numerics;
using static LocalToolkit.PvpDisplacementPlanner;

internal static class PvpDisplacementPlannerTests
{
    internal static void Run(Action<bool, string> check)
    {
        var origin = new Vector3(100, 13, -50);
        Vector3 At(float x, float z) => origin + new Vector3(x, 0, z);
        Candidate east = new(10, At(15, 0), 8_000), west = new(11, At(-10, 0), 17_000);
        Candidate close = new(12, At(1, 0), 17_000), same = new(9, At(-1, 0), 17_000);
        var corrupt = new Vector3(float.NaN, 0, 1);
        Candidate[] invalid = [default, new(0xE0000000, origin, 1), new(7, origin, 0), new(8, corrupt, 1)];
        check(LowestHp(origin, [close, west, east]).Id == east.Id &&
            LowestHp(origin, [east, west, close]).Id == east.Id, "dash uses lowest raw HP before proximity");
        check(LowestHp(origin, [close, west, same]).Id == same.Id &&
            LowestHp(origin, [same, west, close]).Id == same.Id, "dash equal HP resolves by distance then ID");
        check(LowestHp(origin, invalid).Id == 0 && SafestAlly(origin, invalid, []).Id == 0 &&
            LowestHp(corrupt, [east]).Id == 0 && SafestAlly(corrupt, [west], []).Id == 0,
            "dash ignores invalid, dead and unpositioned candidates");
        check(SafestAlly(origin, [close, west, east], []).Id == east.Id,
            "dash without nearby enemies takes the farthest available ally");
        check(SafestAlly(origin, [east, west], [At(6, 0), At(3, -1), At(-1, 0)]).Id == west.Id,
            "ally dash takes the less crowded direction even when shorter");
        check(SafestAlly(origin, [west, east], [At(6, 0), At(-5, 0)]).Id == east.Id &&
            SafestAlly(origin, [close, east], [At(7, 0)]).Id == east.Id,
            "equal sector counts prefer the farther ally, including on the same bearing");
        check(SafestAlly(origin, [west, east], [At(3, 3), corrupt]).Id == west.Id &&
            SafestAlly(origin, [west, east], [At(3, 4), corrupt]).Id == east.Id,
            "ally dash counts enemies up to the 45 degree boundary");
        check(SafestAlly(origin, [new(7, origin, 123)], [At(1, 0)]).Id == 0,
            "a coincident ally has no usable dash direction");

        Candidate danger = new(20, At(3, 0), 1_000), rear = new(21, At(-8, 0), 50_000);
        Candidate fallback = new(22, At(-6, 0), 60_000);
        Vector3[] threats = [At(4, 0)];
        foreach (var id in new uint[] { 29066, 29484 })
        {
            check(ChooseAlly(id, origin, [rear, danger], threats, enemyLocks: [danger.Id]).Id == danger.Id &&
                ChooseAlly(id, origin, [rear, danger], threats, escapeGain: 1).Id == rear.Id,
                $"normal rescue and smart key retain raw HP priority, escape seeks safety {id}");
            check(ChooseAlly(id, origin, [danger], threats, escapeGain: 1).Id == 0 &&
                ChooseAlly(id, origin, [rear], threats, escapeGain: 8).Id == 0 &&
                ChooseAlly(id, origin, [rear], [], escapeGain: 1).Id == 0,
                $"no rescue fallback for an unsafe pinned ally, exact gain or missing threats {id}");
            Candidate sideways = new(23, At(0, 4), 500), safer = new(24, At(-2, 0), 70_000);
            check(ChooseAlly(id, origin, [sideways, safer], [At(8, 0)], escapeGain: 1).Id == safer.Id,
                $"reject inadequate gain before ranking farther candidates in equally clear sectors {id}");
        }
        check(ChooseAlly(29066, origin, [rear, fallback, danger], threats,
                escapeGain: 1, enemyLocks: [rear.Id]).Id == fallback.Id &&
            ChooseAlly(29066, origin, [rear, danger], threats, escapeGain: 1, enemyLocks: [rear.Id]).Id == 0 &&
            ChooseAlly(29484, origin, [rear, fallback], threats, escapeGain: 1, enemyLocks: [rear.Id]).Id == rear.Id &&
            ChooseAlly(29660, origin, [rear, fallback], threats, escapeGain: 1, enemyLocks: [rear.Id]).Id == rear.Id,
            "only Guardian escape avoids allies currently targeted by an observed enemy");
        check(ChooseAlly(29065, origin, [rear], threats, escapeGain: 1).Id == 0 &&
            ChooseAlly(29660, origin, [rear, danger], []).Id == rear.Id,
            "never redirect damage to an ally or require escape conditions for a manual ally dash");

        check(!TryEscape(origin, 15, [], out _) && !TryEscape(origin, 15, [corrupt], out _) &&
            !TryEscape(origin, 0, [At(1, 0)], out _) && !TryEscape(origin, float.NaN, [At(1, 0)], out _) &&
            !TryEscape(corrupt, 15, [At(1, 0)], out _), "no arbitrary dash for missing threats or bad geometry");
        check(TryEscape(origin, 15, [At(3, 4), corrupt], out var away) &&
            Vector3.DistanceSquared(away, At(-9, -12)) < .001f, "dash directly away from a lone off-axis enemy");
        check(TryEscape(origin, 10, [At(5, 0), At(-5, 0)], out var gap) &&
            MathF.Abs(gap.X - origin.X) < .01f && MathF.Abs(Vector3.Distance(gap, origin) - 10) < .01f &&
            gap.Y == origin.Y, "opposing groups leave a perpendicular escape even with cancelling headings");
        Vector3[] crowd = [At(10, 0), At(9, -2), At(9, 2), At(-10, 0)];
        check(TryEscape(origin, 10, crowd, out var flank) && MathF.Abs(flank.Z - origin.Z) > 8 &&
            Vector3.Distance(flank, crowd[3]) > 8, "do not dash into a lone opponent opposite a larger group");
        var probes = 0;
        check(TryEscape(origin, 10, [At(5, 0)], out var alternative,
            p => { ++probes; return p.Z > origin.Z + 4; }) && probes > 1 && alternative.X < origin.X &&
            alternative.Z > origin.Z + 4, "unsafe best point falls back to the best available escape");
        check(!TryEscape(origin, 10, crowd, out _, _ => false), "reject every unsafe escape");
        check(TryEscape(origin, 10, [At(-5, 0), At(5, 0)], out var repeated) && repeated == gap,
            "symmetric escape ties are stable");
    }
}
