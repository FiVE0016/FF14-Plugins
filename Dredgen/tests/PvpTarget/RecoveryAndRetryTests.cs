using System.Numerics;
using LocalToolkit;
using static LocalToolkit.PvpTargetRetry.Decision;
using Blm = LocalToolkit.PvpBlackMagePolicy;
using Recovery = LocalToolkit.PvpRecoveryPolicy;

internal static class RecoveryAndRetryTests
{
    internal static void Run(Action<bool, string> check)
    {
        TargetRetry(check);
        Survival(check);
        JobChoices(check);
    }

    private static void TargetRetry(Action<bool, string> check)
    {
        // CN 17:49:42.554, 43.058, 43.261. Same BRD and same native range
        // across Freeze -> Flare -> Freeze. Distances exclude both radii.
        const uint bard = 10, whm = 11;
        var stats = new PvpMatchStats();
        var retry = stats.TargetRetry;
        var aim = new PvpTargetRetry.Aim(bard, 25, 27.03f, default, new(28.03f, 0, 0));
        stats.Submit(1000, Blm.Freeze, 250, true, aim);
        check(!stats.Receive(new(1100, Blm.Freeze, 999, 566)) && !retry.HasFailures,
            "unmatched manual rejection does not affect anyone");
        check(stats.Receive(new(1180, Blm.Freeze, 250, 566)), "matched server rejection");
        check(retry.Check(1504, bard, 25, 26.25f, default, new(27.25f, 0, 0)) == Distance &&
            retry.Check(1707, bard, 25, 27.21f, default, new(28.21f, 0, 0)) == Distance,
            "both cross-spell retries stay outside the original 25y");
        check(retry.Check(1530, whm, 25, 26, default, default) == Allow &&
            retry.Check(1540, bard, 50, 27, default, default) == Allow &&
            retry.Check(1550, bard, 25, 24.9f, default, default) == Allow,
            "another enemy, a longer native attack or reentry can compete immediately");
        check(retry.Check(2079, bard, 25, 27, default, default) == Distance &&
            retry.Check(2080, bard, 25, 27, default, default) == Allow, "900 ms is a hard upper bound");

        stats.Submit(3000, Blm.Freeze, 253, true, aim);
        stats.Receive(new(3100, Blm.Freeze, 253, 562));
        check(retry.Check(3150, bard, 50, 22, default, new(23, 0, 0)) == Obstructed &&
            retry.Check(3400, bard, 25, aim.Edge, default, aim.Position) == Obstructed &&
            retry.Check(3500, bard, 25, 22, default, new(23, 0, 0)) == RecheckSight &&
            retry.Check(3600, bard, 25, aim.Edge, Vector3.UnitX, aim.Position) == RecheckSight,
            "cover requires fresh sight evidence after either end moves");
        stats.Submit(3700, Blm.Flare, 254, true, aim);
        stats.Receive(new(3800, Blm.Flare, 254));
        check(!retry.HasFailures, "matched success clears the hold");
        stats.Submit(3900, Blm.Burst, 255, true);
        stats.Receive(new(3970, Blm.Burst, 255, 562));
        stats.Submit(4000, Blm.Flare, 256, true, aim);
        stats.Receive(new(4050, Blm.Flare, 0, 566));
        stats.Submit(4100, Blm.Flare, 257, true, aim);
        stats.Receive(new(4200, Blm.Flare, 257, 565));
        stats.Submit(4300, Blm.Flare, 0, false, aim);
        check(!retry.HasFailures, "reference, unnumbered error, facing and local failure do not cause holds");
        using (stats.TrackExecution(5000, Blm.Freeze)) stats.Submit(5000, Blm.Freeze, 258, true, aim);
        check(stats.Receive(new(5100, Blm.Freeze, 258, 566)) && stats.Execution.ServerRejects == 1 &&
            retry.Check(5250, bard, 25, 26, default, default) == Distance,
            "execution accounting preserves the real target");
        check(!new PvpMatchStats().TargetRetry.HasFailures, "new match has no stale targets");
    }

    private static void Survival(Action<bool, string> check)
    {
        PvpAwareness View(int aimed, int hit, float distance = 11)
        {
            var view = new PvpAwareness();
            view.Begin(2000, 0);
            for (uint i = 1; i <= Math.Max(1, Math.Max(aimed, hit)); ++i)
            {
                view.Add(i, 29, distance, 0, 80, true, i <= aimed, false, false);
                if (i <= hit) view.Hit(1900, i, 100, 100, false);
            }
            view.Complete(85);
            return view;
        }
        var quiet = View(0, 1);
        var empty = new PvpAwareness();
        empty.Begin(2000, 0);
        empty.Complete(85);
        check(Recovery.Assess(true, 2050, empty, false) == PvpPressure.Normal,
            "do not change healing when no enemies have been located");
        var level = Recovery.Assess(true, 2100, quiet, false);
        check(level == PvpPressure.Quiet && Recovery.SaveMp(level, 46383, 52500, 6500) &&
            Recovery.SaveMp(level, 46200, 52500, 5000) && Recovery.SaveMp(level, 43050, 52500, 3500),
            "three observed low-pressure small deficits can conserve MP");
        check(!Recovery.SaveMp(level, 42900, 52500, 4000) && !Recovery.SaveMp(level, 42000, 52500, 2000) &&
            !Recovery.SaveMp(level, 46383, 52500, 8000), "large deficit, lost health or abundant MP restores normal healing");
        check(Recovery.Assess(false, 2100, quiet, true) == PvpPressure.Normal &&
            Recovery.Assess(true, 2301, quiet, false) == PvpPressure.Normal &&
            Recovery.Assess(true, 2100, View(0, 1, 8), false) == PvpPressure.Normal &&
            Recovery.Assess(true, 2100, View(2, 0), false) == PvpPressure.Normal &&
            Recovery.Assess(true, 2100, new(), false) == PvpPressure.Normal, "do not infer safety under uncertainty");
        foreach (var (aimed, hit) in new[] { (2, 2), (4, 1), (2, 1), (0, 2), (3, 0) })
        {
            var focus = Recovery.Assess(true, 2100, View(aimed, hit), false);
            check(focus == PvpPressure.Focused && !Recovery.SaveMp(focus, 46383, 52500, 6500),
                $"live incoming pressure {aimed}/{hit} immediately releases MP reserve");
        }
        check(Recovery.Assess(true, 2100, quiet, true) == PvpPressure.Focused, "observed burst overrides quiet");
        foreach (var (hp, mp) in new (uint, uint)[] { (20719, 1000), (8767, 1500), (17415, 1500) })
            check(!PvpAbilityPolicy.CanHeal(hp, 52500, mp, 90) && PvpAbilityPolicy.CanHeal(hp, 52500, 2000, 90),
                "no speculative MP or delayed drain credited on the three lethal frames");
        const uint heal = PvpAbilityPolicy.Recuperate;
        var stats = new PvpMatchStats();
        stats.Submit(1000, heal, 42, true);
        check(!stats.CanRecheckHeal(1750) && stats.Receive(new(1100, heal, 42)) && !stats.CanRecheckHeal(1749) &&
            stats.CanRecheckHeal(1750) && stats.CanRecheckHeal(2049) && !stats.CanRecheckHeal(2050),
            "only a confirmed heal permits a bounded readiness check");
        stats.Submit(2000, heal, 43, true);
        check(!stats.CanRecheckHeal(2010) && stats.Receive(new(2100, heal, 43, 579)) &&
            !stats.CanRecheckHeal(2750) && stats.SupplementReadyAt(heal, 3050) == 2600,
            "new request and rejection cannot reuse a success or bypass the 579 policy");
        check(Recovery.HealDueSoon(.25f) && !Recovery.HealDueSoon(.251f) &&
            !Recovery.HealDueSoon(0) && !Recovery.HealDueSoon(float.NaN), "only wait for a known short residual recast");
    }

    private static void JobChoices(Action<bool, string> check)
    {
        check(Blm.RecoveryOrder(true, false, true, false, 33, 1500, 1) == (Blm.Burst, Blm.Xenoglossy) &&
            Blm.RecoveryOrder(true, true, false, false, 16, 1500, 1) == (0u, Blm.Xenoglossy) &&
            Blm.RecoveryOrder(true, false, true, true, 39, 1000, 1) == (0u, Blm.Xenoglossy),
            "close shield first, no shield beyond the real radius, drain if already shielded");
        check(Blm.RecoveryOrder(true, false, true, false, 56, 3000, 1) == (Blm.Burst, 0u) &&
            Blm.RecoveryOrder(true, false, false, false, 60, 1500, 2) == (0u, Blm.Xenoglossy) &&
            Blm.RecoveryOrder(false, true, true, false, 45, 2000, 1) == (Blm.Xenoglossy, Blm.Burst) &&
            Blm.RecoveryOrder(false, false, true, false, 20, 0, 2) == default,
            "preserve the 56% shield and legacy LB order when not focused");
        check(Blm.SaveLastDrain(true, 85, 3500, 1) && !Blm.SaveLastDrain(false, 85, 3500, 1) &&
            !Blm.SaveLastDrain(true, 65, 3500, 1) && !Blm.SaveLastDrain(true, 85, 4000, 1) &&
            !Blm.SaveLastDrain(true, 85, 3500, null), "only hold a known last charge under pressure at healthy HP");
        foreach (var (job, id) in new (uint, uint)[] { (19, 29062), (22, 29490), (32, 41438),
            (39, 29545), (41, 39166), (42, 39198) })
            check(Recovery.RecoveryButton(job, 40, []) == id && Recovery.RecoveryButton(job, 41, []) == 0 &&
                PvpFullRotation.Buttons(job).Contains(id) && Recovery.RecoveryAction(id, id),
                $"job {job} prioritizes only existing recovery buttons");
        check(Recovery.RecoveryButton(32, 1, [3039]) == 0 && Recovery.RecoveryButton(39, 20, [2863]) == 0 &&
            Recovery.RecoveryButton(41, 40, [4094]) == 0 && Recovery.RecoveryAction(39166, 39167) &&
            !Recovery.RecoveryAction(39166, 39173) && !Recovery.RecoveryAction(39198, 39199),
            "never force a non-healing replacement, LB finisher or stance exit");
    }
}
