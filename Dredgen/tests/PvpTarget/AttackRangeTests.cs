using System.Numerics;
using LocalToolkit;
using Result = LocalToolkit.PvpAttackRange.Result;

internal static class AttackRangeTests
{
    internal static void Run(Action<bool, string> check)
    {
        static PvpAttackRange At(float x, float y, float z = 0) => PvpAttackRange.Measure(new(x, y, z), 1);
        var high = At(13.34f, -25.6f);
        check(Math.Abs(high.SpaceEdge - 27.87f) < .01f && Math.Abs(high.FlatEdge - 12.34f) < .01f &&
            high.HeightBeyond(25), "431 00:05:56.789 flat ring inside, spatial distance outside");
        check(high.Resolve(25, 0, false) == Result.Reachable && high.Resolve(25, 562, true) == Result.Cover &&
            high.Resolve(25, 566, true) == Result.Elevation && high.Resolve(50, 0) == Result.Reachable,
            "431 at the same position the actual native result and action take precedence");
        var denied = At(11.91f, 14.08f);
        check(Math.Abs(denied.SpaceEdge - 17.44f) < .01f && denied.Resolve(25, 562) == Result.Cover &&
            At(21.55f, 12.11f).Resolve(25, 0) == Result.Reachable,
            "431 #3794 and #3795: terrain refusal and next successful shot are separate");
        check(At(6.36f, -23.76f).Resolve(25, 0) == Result.Reachable &&
            At(14, -26.03f).Resolve(25, 566) == Result.Elevation,
            "cast start #3802 can pass even though reach changes later");
        check(At(24.98f, -8.79f).Resolve(25, 0, false) == Result.Reachable &&
            At(25.70f, 8.21f).Resolve(25, 0) == Result.Reachable,
            "431 #3792 and #3740 positive native result wins outside estimated spatial range");
        var blocked = PvpRadarSight.From(high.Resolve(25, 566));
        var covered = PvpRadarSight.From(high.Resolve(25, 562));
        var reachable = PvpRadarSight.From(high.Resolve(25, 0));
        check(blocked is { RangeBlocked: true, HeightBlocked: true, TerrainBlocked: false, Reachable: false } &&
            !blocked.Entry(true) && !blocked.Entry(false) && blocked.Occupancy(false, false) == RadarCue.Blocked,
            "height bars cannot trigger enter or attackable sounds");
        check(covered is { TerrainBlocked: true, RangeBlocked: false, HeightBlocked: false } &&
            !covered.Entry(true) && covered.Entry(false) && covered.Occupancy(false, false) == RadarCue.Blocked,
            "confirmed cover retains the optional enter visibility filter");
        check(reachable.Entry(true) && reachable.Occupancy(false, false) == RadarCue.Stay &&
            reachable.Occupancy(true, false) == RadarCue.None &&
            reachable.Occupancy(false, true) == RadarCue.Blocked, "protection outranks a successful range query");
        check(high.Resolve(25, 565, true, true) == Result.Turn &&
            high.Resolve(25, 565, false, true) == Result.Cover &&
            high.Resolve(25, 565, true, false) == Result.Elevation &&
            !PvpRadarSight.From(Result.Turn).Reachable, "ambiguous facing never authorizes a shot");
        check(At(27, 4).Resolve(25, 566) == Result.OutOfRange &&
            At(26, 0).Resolve(25, 566) == Result.OutOfRange && At(26, 1).Resolve(25, 566) == Result.Elevation,
            "horizontal overrun and level boundary are not elevation failures");
        check(!At(float.NaN, 10).Valid && At(1, float.NaN).Resolve(5, 0) == Result.Unknown &&
            At(2, 3).Resolve(0, 0) == Result.Unknown && At(2, 3).Resolve(5, null, true) == Result.Unknown,
            "no attackability inferred from bad data or clear supplemental rays");
        foreach (var job in PvpRadarRange.Jobs)
        {
            var radius = job switch { 19 or 20 or 21 or 22 or 30 or 32 or 34 or 37 or 39 or 41 => 5, 38 => 15, _ => 25 };
            var vector = new Vector3(0, radius + 1, -radius);
            var geometry = PvpAttackRange.Measure(vector, 1);
            check(PvpTargetPolicy.BasicAttack(job) != 0 &&
                PvpAttackRange.SearchEdge(vector, 1, true) == radius - 1 &&
                PvpAttackRange.SearchEdge(vector, 1, false) > radius &&
                geometry.Resolve(radius, 0) == Result.Reachable &&
                geometry.Resolve(radius, 566) == Result.Elevation, $"job {job} directed vs physical paths");
            check(geometry.FlatEdge > PvpRadarRange.Search(radius, -2) &&
                At(radius + 4, 0).FlatEdge <= PvpRadarRange.Search(radius, 5) &&
                At(radius + 4, 0).Resolve(radius, 566) == Result.OutOfRange, $"job {job} custom range is a search preference");
        }
    }
}
