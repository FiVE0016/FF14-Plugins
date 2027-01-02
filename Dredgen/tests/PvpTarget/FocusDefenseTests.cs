using F = LocalToolkit.PvpFocusDefense;

internal static class FocusDefenseTests
{
    internal static void Run(Action<bool, string> check)
    {
        var quiet = new F.Sample(36000, 58500, 2000, 0, 0, 0, 0, 0, 0, true, true, false, false);
        static F.Plan Plan(F.Sample x) => F.Decide(x, true, true);

        check(Plan(quiet).SaveMp == F.Save.ReserveLast, "safe and one remaining heal");
        check(Plan(quiet with { Mp = 4000 }).SaveMp == F.Save.None, "two heals available");
        check(Plan(quiet with { Hp = 35100 }).SaveMp == F.Save.None, "never conserve at 60 percent");
        check(Plan(quiet with { Fresh = false }).SaveMp == F.Save.None, "stale radar gives no savings");
        check(Plan(quiet with { Attackers = 1 }).SaveMp == F.Save.None, "real hit releases last MP");
        check(Plan(quiet with { Pending = 1 }).SaveMp == F.Save.None, "pending hit releases last MP");
        check(Plan(quiet with { Hp = 51000, Mp = 10000 }).SaveMp == F.Save.LowYield, "avoid excess healing");
        check(Plan(quiet with { Hp = 51600, Mp = 6000, Safe = false, RecentlyHealed = true }).SaveMp == F.Save.RecentHeal,
            "reassess a second heal using current HP");
        var aim = quiet with { Aimed = 5 };
        check(!Plan(aim).EarlyGuard && !Plan(aim).EarlyHeal && !Plan(aim).Retreat && Plan(aim).StopDrink,
            "locks alone only postpone new elixir");
        check(!Plan(aim with { Fresh = false }).StopDrink, "expired locks do not stop elixir");

        var burst = quiet with { Hp = 44000, Loss = 14300, SpanMs = 480, Aimed = 2, Attackers = 2, Safe = false };
        var p = Plan(burst);
        check(p.EarlyGuard && p.EarlyHeal && p.Forecast == 29700 && !p.Critical && p.SaveMp == F.Save.None,
            "actual group pressure before HP threshold");
        check(!Plan(burst with { Shield = 40 }).EarlyGuard, "absorption keeps forecast above guard level");
        check(!Plan(burst with { Aimed = 0, Attackers = 1 }).EarlyGuard, "one burst does not extrapolate a group");
        check(!Plan(burst with { SpanMs = 901 }).EarlyGuard, "no stale slope");
        check(!Plan(burst with { Mp = 1999 }).EarlyHeal, "insufficient live MP");
        check(!Plan(burst with { Hp = 58500 }).EarlyHeal, "no automatic heal with full HP");
        check(!Plan(burst with { Hp = 0 }).EarlyGuard, "skip dead");
        check(!F.Decide(burst, false, true).EarlyGuard && !F.Decide(burst, false, true).EarlyHeal, "defense opt-out");
        check(F.Decide(quiet, true, false).SaveMp == F.Save.None, "budget opt-out");
        var mark = Plan(quiet with { Marked = true });
        check(mark.Retreat && !mark.EarlyGuard && !mark.EarlyHeal && mark.StopDrink && mark.SaveMp == F.Save.None,
            "nearby Kuzushi source favors retreat, not Guard");
        check(!Plan(quiet with { Marked = true, Fresh = false }).Retreat, "stale Samurai ignored");
        var zantetsuken = Plan(quiet with { Marked = true, Pending = 58500 });
        check(!zantetsuken.EarlyGuard && !zantetsuken.EarlyHeal && zantetsuken.Retreat,
            "an observed Kuzushi full-health hit is too late for intercept");
        var fatal = Plan(burst with { Hp = 22600, Pending = 9000, Mp = 2100 });
        check(fatal.EarlyGuard && fatal.EarlyHeal && fatal.Critical && fatal.Retreat, "pending and slope are lethal");
        check(F.Wait(true, true, .19f) && !F.Wait(false, true, .1f) && !F.Wait(true, false, .1f) &&
            !F.Wait(true, true, .22f) && !F.Wait(true, true, float.NaN), "brief and affordable lock release only");

        var second = quiet with { Hp = 56360, Mp = 7000, RecentlyHealed = true };
        check(F.SkipRepeatNinja(second, true) && !F.SkipRepeatNinja(second, false), "do not repeat 2140 deficit after Ninja preheal");
        check(!F.SkipRepeatNinja(second with { Pending = 10000 }, true) &&
            !F.SkipRepeatNinja(second with { Attackers = 2 }, true) &&
            !F.SkipRepeatNinja(second with { Hp = 49000 }, true), "preserve real pressure after preheal");

        var window = new F.Window();
        window.Observe(1000, 58500, 58500);
        window.Observe(1200, 58500, 58500);
        window.Observe(1400, 53000, 58500);
        window.Observe(1500, 44000, 58500);
        check(window.Loss == 14500 && window.SpanMs == 300, "most recent HP peak");
        window.Observe(1600, 57000, 58500);
        check(window.Loss == 0, "real heal clears previous slope");
        window.Observe(1900, 35000, 58500);
        window.Observe(2360, 35000, 58500);
        check(window.Loss == 0, "no stale burst threat");
        window.Observe(2400, 33000, 50000);
        check(window.Loss == 0, "max HP change clears peak");
        window.Observe(3000, 20000, 50000);
        check(window.Loss == 0, "stale sample reset");
        window.Observe(3040, 10000, 50000);
        window.Reset();
        check(window.Loss == 0 && window.SpanMs == 0, "death and match reset");
    }
}
