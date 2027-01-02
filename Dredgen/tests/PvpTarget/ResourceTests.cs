using LocalToolkit;
using static LocalToolkit.PvpResourcePolicy;

internal static class ResourceTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(Zone(554) && Zone(1273) && !Zone(376) && !Zone(791) && !Zone(1313) && !Zone(250),
            "only verified Frontline objectives");
        check(Objective(1273, 3096, 2884, 0, 1500000) && Objective(1273, 3097, 2885, 0, 120000) &&
            Objective(1273, 18365, 13776, 0xE0000000, 180000), "CN Borderland drones and system");
        check(!Objective(1273, 9020, 2884, 0, 100) && !Objective(1273, 18366, 13777, 0, 100) &&
            !Objective(1273, 3096, 2884, 0, 100) && !Objective(1273, 3096, 2884, 34, 1500000) &&
            !Objective(1273, 3096, 2885, 0, 1500000) && !Objective(554, 3096, 2884, 0, 1500000) &&
            !Objective(1313, 19293, 14468, 0, 100) && !Objective(250, 8016, 541, 0, 100000),
            "controllers, pets, mismatched map and name, scenery and dummies excluded");
        for (uint index = 0; index < 22; ++index)
        {
            uint name = 4822 + index + (index >= 16 ? 2u : 0);
            check(Objective(554, index < 4 ? 5607u : 5608u, name, 0, 100000) &&
                !Objective(1273, index < 4 ? 5607u : 5608u, name, 0, 100000),
                $"Shatter objective {name}");
        }
        check(!Objective(554, 5608, 4838, 0, 100000) && !Objective(554, 5608, 4839, 0, 100000) &&
            !Objective(554, 5607, 4826, 0, 100000), "interleaved non-objective names");
        check(AcceptsSelection(0, 1, 2) && AcceptsSelection(0xE0000000, 1, 2) &&
            AcceptsSelection(1, 1, 2) && AcceptsSelection(2, 1, 2) &&
            !AcceptsSelection(3, 1, 2) && !AcceptsSelection(0, 1, 0), "manual target preserved");
        check(PvpMountWindow.InsideRadius(default, new(15, 930, 20), 25) &&
            !PvpMountWindow.InsideRadius(default, new(15, 0, 20.01f), 25) &&
            PvpMountWindow.InsideRadius(default, new(150, 930, 200), 250),
            "resource veto follows the selected horizontal radius even at another height");
        foreach (var clearAtScan in new[] { true, false })
        foreach (var clearAtSend in new[] { true, false })
        {
            var full = clearAtScan && clearAtSend;
            foreach (var (job, action) in new (uint, uint)[] { (38, 29421), (38, 29422), (38, 29428),
                (31, 29405), (31, 29409), (31, 29412), (31, 29414), (21, 29080), (25, 29658), (30, 29507) })
                check(Allowed(job, action, clearAtScan, clearAtSend) == full,
                    $"resource action {action} needs two clear checks {clearAtScan}/{clearAtSend}");
            foreach (var id in new uint[] { 0, 1_000_000, 29084, 29399, 29700, 29432, 29415, 29515, 29516, 29662, 39215 })
                check(!Allowed(38, id, clearAtScan, clearAtSend), $"resource reserves limits and movement {id}");
            foreach (var job in PvpRadarRange.Jobs)
                check(Allowed(job, PvpTargetPolicy.BasicAttack(job), clearAtScan, clearAtSend), $"job {job} keeps opener");
            check(Allowed(38, 29417, clearAtScan, clearAtSend) && Allowed(31, 29403, clearAtScan, clearAtSend),
                "resource basic replacements still available around enemies");
        }
        check(Damaging(29422) && Damaging(29409) && Damaging(29257) && !Damaging(29228) && !Damaging(29081) &&
            SetupRange(29414) == 25 && SetupRange(29507) == 20 && SetupRange(29429) == 0,
            "include damage and offensive preparation, exclude unrelated control and healing");
        foreach (uint job in PvpRadarRange.Jobs)
        {
            check(Routine(job, PvpTargetPolicy.BasicAttack(job)), $"job {job} normal GCD");
            foreach (var action in PvpFullRotation.Chain(job))
                check(Routine(job, action), $"job {job} ordinary chain {action}");
            foreach (uint action in new uint[] { 0, 29658, 29657, 29663, 41480, 41481, 29084, 29415, 29516, 43251, 1_000_000 })
                check(!Routine(job, action), $"never spend special action {action} on an objective");
        }
        check(Routine(25, 29653) && Routine(25, 29651) && Routine(25, 41474) &&
            !Routine(27, 29653) && Routine(42, 39196) && !Routine(42, 39216),
            "only this job's ordinary transformations are accepted");
    }
}
