using LocalToolkit;
using static LocalToolkit.PvpLimitSafety.Reason;

internal static class LimitSafetyTests
{
    internal static void Run(Action<bool, string> check)
    {
        foreach (var id in new uint[] { 29415, 29515, 29537, 29662, 29673, 41498 })
            check(PvpAllLimits.IsLimit(id) && PvpLimitSafety.Offensive(id, true), $"offensive spender {id}");
        foreach (var id in new uint[] { 29069, 29083, 29097, 29130, 29230, 29255, 29266, 29401,
            29432, 29485, 29497, 29553, 29678, 39190, 39215, 41502, 29499, 29516, 41480, 29406 })
            check(!PvpLimitSafety.Offensive(id, true), $"preserve rescue, CC, free follow-up or routine action {id}");
        check(!PvpLimitSafety.Offensive(41498, false), "RDM ally/self LB remains available");

        // Two MCH requests followed by self KO before a hit on the living target.
        // Replay observations are offset from the request, not from the effect.
        var p = new PvpLimitSafety();
        p.Sample(1243, 40463, 58500);
        p.Sample(1564, 27263, 58500);
        p.Sample(1696, 12863, 58500);
        p.Sample(1899, 7583, 58500);
        p.Sample(2000, 7583, 58500);
        check(p.Assess(2000, 7583, 58500, 0, 0, 1500, 0, 0, false) == Critical, "MCH 7583 HP, drop 101 ms before request");
        check(p.Assess(2000, 7583, 58500, 25, 0, 1500, 0, 0, false) == Clear, "shield prevents a false critical hold");
        p.Reset();
        p.Sample(2939, 19062, 58500);
        p.Sample(3205, 7512, 58500);
        p.Sample(3600, 7512, 58500);
        p.Sample(4000, 7512, 58500);
        check(p.Assess(4000, 7512, 58500, 0, 0, 1500, 0, 0, false) == Critical, "MCH 7512 HP, drop 795 ms before request");
        p.Sample(4450, 7512, 58500);
        p.Sample(4700, 7512, 58500);
        check(p.Assess(4700, 7512, 58500, 0, 0, 1500, 0, 5, false) == Clear, "stable low HP and targeting alone do not lock LB");
        check(p.Assess(4700, 7512, 58500, 0, 0, 1500, 1, 0, false) == Critical, "low HP and actual attacker");
        check(p.Assess(4700, 7512, 58500, 10, 13361, 1500, 0, 0, false) == Critical, "pending damage below shielded HP");
        check(p.Assess(4700, 7512, 58500, 10, 13362, 1500, 0, 0, false) == Pending, "pending damage reaches shielded HP");

        p.Sample(6000, 48000, 60000);
        p.Sample(6500, 26000, 60000);
        check(p.Assess(6500, 26000, 60000, 0, 0, 1500, 0, 3, false) == Clear, "one loss and no actual focus");
        check(p.Assess(6500, 26000, 60000, 0, 0, 1500, 2, 0, false) == Focused, "MCH projected KO before delayed impact");
        check(p.Assess(6500, 26000, 60000, 0, 0, 600, 2, 0, false) == Clear, "shorter window survives");
        check(p.Assess(6500, 26000, 60000, 25, 0, 1500, 2, 0, true) == Clear, "shielded above half");
        check(p.Assess(6801, 26000, 60000, 0, 0, 1500, 2, 0, true) == Clear, "stale sample");
        p.Sample(6600, 33000, 60000);
        check(p.Loss == 0, "large heal starts a new trend");
        p.Sample(6700, 26433, 58500);
        check(p.Loss == 0 && p.Assess(6700, 26433, 58500, 0, 0, 1500, 2, 0, false) == Clear, "changed max and stable successful HP");
        p.Sample(7400, 5000, 58500);
        check(p.Loss == 0, "do not project across gaps");
        p.Sample(7450, 0, 58500);
        check(p.Loss == 0 && p.Assess(7450, 0, 58500, 0, 10000, 1500, 2, 0, true) == Clear, "death resets history");

        var d = new PvpLimitSafety.DamageWindow();
        d.Bind(101);
        var stamp = d.Generation;
        d.Observe(stamp, 101, 10000, 43, 2, 6000);
        d.Observe(stamp, 101, 10001, 43, 2, 6000);
        d.Observe(stamp, 101, 10002, 44, 1, 7000);
        d.Observe(stamp, 102, 10003, 45, 1, 9999);
        d.Applied(101, 43, 1);
        d.Applied(102, 43, 2);
        check(d.Pending(10010) == 13000, "deduplicate and ignore other targets and indices");
        d.Applied(101, 43, 2);
        d.Observe(stamp, 101, 10020, 43, 2, 6000);
        check(d.Pending(10020) == 7000, "exact applied match and late duplicate");
        d.Sync(10025, 6000);
        check(d.Pending(10025) == 7000, "observed acknowledged hit does not erase a second pending hit");
        check(d.Pending(10203) == 0, "expire even without application callback");
        d.Observe(stamp, 101, 10300, 45, 0, 5000);
        d.Observe(stamp, 101, 10310, 49, 0, 12000);
        d.Sync(10320, 5000);
        check(d.Pending(10325) == 12000, "retire only measured HP loss without callback");
        d.Sync(10326, 12000);
        check(d.Pending(10327) == 0, "do not count observed HP loss twice");
        d.Observe(stamp, 101, 10330, 46, 0, 5000);
        d.Bind(101);
        d.Observe(stamp, 101, 10340, 47, 0, 8000);
        check(d.Pending(10350) == 0, "same actor, new match rejects stale observations");
        d.Bind(0);
        d.Observe(d.Generation, 101, 10360, 48, 0, 8000);
        check(d.Owner == 0 && d.Pending(10370) == 0, "inactive observation stays empty");
    }
}
