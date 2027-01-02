using LocalToolkit;
using Policy = LocalToolkit.PvpImpactProtection;
using Why = LocalToolkit.PvpImpactProtection.Reason;

internal static class ImpactProtectionTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(Policy.Current([3119], true) == Why.None && Policy.Current([3119], false) == Why.Sage &&
            Policy.Current([3118], false) == Why.None, "Sage field and recipient protection are separate");
        check(Policy.Forecast(.347f, 3.307f, Policy.Delay(29415, 0, 0)) == Why.PainExpires &&
            Policy.Forecast(.983f, 3.944f, Policy.Delay(41469, 0, 0)) == Why.PainExpires,
            "#4379 Spite and #4378 Full Metal lose Pain before landing");
        check(Policy.Forecast(1.75f, 2, 1500) == Why.None &&
            Policy.Forecast(.35f, 1, 1500) == Why.None &&
            Policy.Forecast(1.47f, 1.52f, 1500) == Why.None &&
            Policy.Forecast(float.NaN, 3, 1500) == Why.None && Policy.Forecast(.3f, 2, 0) == Why.None,
            "refreshed Pain, earlier shield expiry, concurrent expiry, unknown and non-direct effects");
        foreach (var status in new uint[] { 1301, 1302, 3039, 3180 })
            check(Policy.Current([status, 3119], true) == Why.Invulnerable, "Pain does not override immunity " + status);
        check(Policy.Current([3054, 3673], false) == Why.None, "do not override Guard rules or Guard breaks");
        for (uint job = 19; job <= 42; ++job)
        {
            if (job is 26 or 29 or 36) continue;
            var basic = PvpTargetPolicy.BasicAttack(job);
            check(basic != 0 && Policy.Attack(basic, basic), "basic coverage " + job);
        }
        check(Policy.Delay(29415, 1100, 0) == 1500 && Policy.Delay(29415, 1710, 0) == 1710 &&
            Policy.Delay(29409, 0, 0) == 0, "Spite floor, measured long delay and no Wildfire expiry speculation");
        check(Policy.SpiteLimit(431, 37, []) == 18000 && Policy.SpiteLimit(431, 34, [2131]) == 19800 &&
            Policy.SpiteLimit(431, 34, [2131, 2132]) == 21600 &&
            Policy.SpiteLimit(431, 31, []) == 26000, "Frontline planning, strongest Battle High only");
        check(Policy.SpiteLimit(1116, 37, [2135]) == 40000 && Policy.SpiteLimit(1116, 40, [3106]) == 28000 &&
            Policy.SpiteLimit(791, 35, [2134]) == 26000, "CC, weakness, Rival Wings");
        var hp = new PvpFinisherPolicy();
        hp.Sample(1000, 31474, 63000);
        check(!hp.CanLand(1000, 0, 31474, 0, Policy.SpiteLimit(431, 37, []), 1500, true),
            "#4004 do not assume 40k in Frontline");
        hp.Sample(1200, 26151, 61500);
        check(!hp.CanLand(1200, 0, 26151, 0, Policy.SpiteLimit(431, 34, [2131]), 1500, true) &&
            hp.CanLand(1200, 0, 26151, 0, Policy.SpiteLimit(1116, 34, []), 1500, true),
            "#4037 changed threshold applies to Frontline only");
    }
}
