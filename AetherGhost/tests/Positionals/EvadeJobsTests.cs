using System.Reflection;

internal static class EvadeJobsTests
{
    private const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;

    // Reflection cannot box a ReadOnlySpan. Read the released plugin's actual
    // per-job list using a typed delegate and only copy it in the offline test.
    private delegate ReadOnlySpan<T> Lookup<T>(uint job);
    private static Func<uint, Array> Read<T>(MethodInfo method)
    {
        var lookup = method.CreateDelegate<Lookup<T>>();
        return job => lookup(job).ToArray();
    }

    internal static void Run(Assembly toolkit, Action<bool, string> check)
    {
        var jobs = toolkit.GetType("LocalToolkit.EvadeJobs", true)!;
        var skill = toolkit.GetType("LocalToolkit.EvadeSkill", true)!;
        var lookup = (Func<uint, Array>)typeof(EvadeJobsTests).GetMethod(nameof(Read), Static)!
            .MakeGenericMethod(skill).Invoke(null, [jobs.GetMethod("For", Static)!])!;
        var supported = jobs.GetMethod("Supported", Static)!.CreateDelegate<Func<uint, bool>>();
        var charges = jobs.GetMethod("ChargesAt", Static)!.CreateDelegate<Func<uint, int, int>>();
        var spend = jobs.GetMethod("CanSpend", Static)!.CreateDelegate<Func<int, int, bool, bool>>();
        var predict = toolkit.GetType("LocalToolkit.CliffDash", true)!.GetMethod("CanPredict", Static)!
            .CreateDelegate<Func<uint, bool, bool>>();
        var id = skill.GetProperty("Id")!;
        var kind = skill.GetProperty("Kind")!;
        var level = skill.GetProperty("Level")!;
        var range = skill.GetProperty("Range")!;
        var maximum = skill.GetProperty("MaxCharges")!;

        // CN Action / ActionTransient, excluding damaging area leaps, phase-
        // gated spells and unconfirmed return anchors. Four Sprint-only jobs.
        var expected = new Dictionary<uint, uint[]>
        {
            [19] = [16461], [20] = [25762, 25762], [21] = [7386], [22] = [94, 36951],
            [23] = [112], [24] = [37008], [25] = [155], [27] = [], [28] = [], [30] = [2262],
            [31] = [], [32] = [36926], [33] = [], [34] = [7493, 7492], [35] = [7515, 7506],
            [37] = [36934], [38] = [16010], [39] = [24401, 24402],
            [40] = [24295, 24295], [41] = [34646, 34646], [42] = [34684],
        };
        foreach (var (job, actions) in expected)
        {
            var list = lookup(job).Cast<object>().ToArray();
            check(supported(job) && list.Select(x => (uint)id.GetValue(x)!).Order().SequenceEqual(actions.Order()),
                $"job {job} permitted evasion actions");
            for (int i = 0; i < list.Length; i++)
            {
                var row = list[i];
                var action = (uint)id.GetValue(row)!;
                var min = (byte)level.GetValue(row)!;
                var type = action switch
                {
                    25762 or 24295 or 34646 => i == 0 ? "Friendly" : "Enemy",
                    155 => "Friendly",
                    94 or 24402 => "Backward",
                    16010 or 24401 or 34684 or 37008 => "Forward",
                    112 or 7493 or 7515 => "Backstep",
                    2262 => "Ground",
                    _ => "Enemy",
                };
                var distance = action switch
                {
                    7493 or 7515 => 5,
                    16010 => 10,
                    94 or 112 or 24401 or 24402 or 34684 or 37008 => 15,
                    155 or 7506 or 24295 => 25,
                    _ => 20,
                };
                check(kind.GetValue(row)!.ToString() == type && (byte)range.GetValue(row)! == distance &&
                    predict(action, true), $"job {job} action {action} predictable {type} within {distance}");
                check(charges(action, min - 1) == 0 && charges(action, min) >= 1 &&
                    charges(action, 100) == (byte)maximum.GetValue(row)!, $"action {action} level sync");
            }
        }
        foreach (uint job in new uint[] { 0, 5, 18, 26, 29, 36, 43, uint.MaxValue })
            check(!supported(job) && lookup(job).Length == 0, $"exclude unsupported job {job}");

        // Check both sides of each CN charge trait and shared recast.
        (uint Id, int Level, int Cap)[] upgrades =
            [(16010, 68, 2), (16010, 78, 3), (2262, 74, 2), (7386, 88, 3),
             (25762, 84, 3), (34646, 84, 3), (36951, 84, 2)];
        foreach (var (action, lv, cap) in upgrades)
            check(charges(action, lv - 1) == cap - 1 && charges(action, lv) == cap,
                $"action {action} charge trait at {lv}");
        check(charges(16527, 39) == 0 && charges(16527, 40) == 2 && charges(7515, 40) == 2,
            "RDM Engagement consumes the same reserve as Displacement");
        check(charges(24403, 100) == 0 && charges(0, 100) == 0, "do not reserve unknown actions or Regress");
        for (int cap = 1; cap <= 3; cap++)
        {
            check(spend(1, cap, true) == (cap == 1), $"only multi-charge skills keep one at cap {cap}");
            check(spend(cap, cap, true) && spend(1, cap, false), $"allow full charges and no reserve at cap {cap}");
            check(!spend(0, cap, false) && !spend(cap + 1, cap, true), $"invalid charges at cap {cap}");
        }
    }
}
