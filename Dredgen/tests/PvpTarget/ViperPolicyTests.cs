using LocalToolkit;
using static LocalToolkit.PvpViperPolicy;

internal static class ViperPolicyTests
{
    internal static void Run(Action<bool, string> check)
    {
        Span<uint> slots = stackalloc uint[9];
        var w = new Window(16, 95, false, false, false, 39169, 39157);
        var n = Order(slots, [4094, 4090], w);
        check(n == 6 && slots[0] == 39179 && slots[1] == 39170 && slots[n - 1] == Finish,
            "VPR live Legacy then next Generation without early cash-out");
        n = Order(slots, [4094], w with { Actual = 39172 });
        check(n == 5 && slots[0] == 39172 && slots[n - 1] == Finish, "VPR live change beats stale combo");
        n = Order(slots, [4094, 4093], w with { Combo = 39172 });
        check(slots[0] == 39182 && slots[1] == Finish && n == 6, "VPR fourth weave before finish");
        n = Order(slots, [4094], w with { Fourth = true });
        check(n == 5 && slots[0] == Finish, "VPR keep fourth observation past weave consumption");
        n = Order(slots, [4094, 4093], w with { Seconds = 2.5f });
        check(n == 6 && slots[0] == Finish && slots[1] == 39182, "VPR expiry takes precedence over even fourth weave");
        foreach (var urgent in new[] { w with { Hp = 45 }, w with { Hp = 68, Pressure = true },
                     w with { Seconds = 4, Edge = true }, w with { Seconds = 5, Pressure = true } })
        {
            n = Order(slots, [4094, 4090, 4091, 4092, 4093], urgent);
            check(n == 9 && slots[0] == Finish && slots.ToArray().Distinct().Count() == n,
                "VPR sustain and last contact retain all valid alternatives exactly once");
        }
        check(Order(slots, [], w) == 0 && Order(slots, [4094], w with { Seconds = float.NaN }) == 0 &&
            Order(slots, [4094], w with { Seconds = 0 }) == 0 && Order(slots, [4094], w with { Hp = 0 }) == 0,
            "VPR no buff, dead or expired cannot generate a finisher");
        var dash = new PvpMeleeRetreat();
        check(!Follow(39190) && !Follow(39186) && Follow(39173) && Follow(39179),
            "VPR continuation never opens a new limit or counter");
        var ok = new PvpMeleeRetreat.Sample(94, 50, true, false, 2, 0, 1, 2, false, false);
        var locksOnly = ok with { Attackers = 0, Locks = 3 };
        check(dash.Hold(30, 1, 5, 41, locksOnly, true) && dash.Hold(980, 1, 5, 41, locksOnly, true) &&
            !dash.Hold(981, 1, 5, 41, locksOnly with { Pending = 20000 }, true),
            "Melee locks alone yield to contact only while safe");
        dash.Reset();
        check(dash.Hold(100, 1, 5, 41, ok, true) && dash.Hold(749, 1, 5, 41, ok, true) &&
            !dash.Hold(750, 1, 5, 41, ok, true) && !dash.Hold(860, 1, 5, 41, ok, true),
            "Melee weak focus waits once only");
        check(dash.Hold(861, 2, 5, 41, ok, true) && dash.Hold(1550, 2, 5, 41, ok with { Transformed = true }, true) &&
            !dash.Hold(1811, 2, 5, 41, ok with { Transformed = true }, true),
            "Melee active combo gets bounded extra time and owner reset");
        check(dash.Hold(2000, 2, 5, 30, ok, true) && !dash.Hold(2010, 2, 5, 30, ok, false) &&
            !dash.Hold(2020, 2, 5, 19, ok, true), "Melee requires actionable contact and excludes PLD rescue");
        foreach (var risk in new[] { ok with { Hp = 84, Transformed = true }, ok with { Emergency = 95 },
                     ok with { Fresh = false }, ok with { Urgent = true }, ok with { Attackers = 2 },
                     ok with { Attackers = 3, Locks = 0 }, ok with { Locks = 4 }, ok with { Outnumbered = true },
                     ok with { LossPercent = 10 }, ok with { Pending = 1 } })
            check(!dash.Hold(2050, 2, 5, 41, risk, true), "Melee emergency always releases the escape");
    }
}
