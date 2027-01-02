using static LocalToolkit.PvpHealerSupport;
using static LocalToolkit.PvpTargetPolicy;

internal static class SelectedTargetTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(PursuitImpact(39168, 0, 800, 0) < PursuitImpact(39166, 0, 800, 0) &&
            PursuitImpact(39166, 0, 800, 0) < PursuitImpact(39167, 0, 800, 0),
            "first hit beats the slower Viper drain on a cold start");
        check(PursuitImpact(39166, 390, 800, 0) == 390 && PursuitImpact(39166, 390, 800, 600) == 600 &&
            PursuitImpact(29415, 0, 1900, 0) == 1900, "respect local timings, actual casts and other jobs");
        const ulong selected = 0x1_0000_0042;
        check(PreferDrinker(3, 15, false, selected, 0, 0, 0, false) &&
            !PreferDrinker(4, 3, true, selected, 3, 3, 15, false) &&
            PreferDrinker(3, 15, false, selected, 3, 4, 3, true),
            "keep a tracked drinker behind cover even if another drinker steps closer");
        check(PreferDrinker(selected, 19, false, selected, 3, 3, 5, true) &&
            !PreferDrinker(3, 5, true, selected, 3, selected, 19, false) &&
            PreferDrinker(7, 12, true, 0, 0, 3, 9, false) && PreferDrinker(2, 9, true, 0, 0, 7, 12, true),
            "explicitly selected drinker first, then current pursuit, sight and distance");
        check(!PreferDrinker(0, 5, true, 0, 0, 0, 0, false) &&
            !PreferDrinker(1, float.NaN, true, 1, 1, 0, 0, false) &&
            !PreferDrinker(1, 41, true, 1, 1, 0, 0, false), "ignore invalid and distant casts");
        var settings = LocalToolkit.PvpDashSettings.Default;
        check(!PursuitEmergency(false, false, true, 100, settings) &&
            PursuitEmergency(true, false, false, 90, settings) &&
            PursuitEmergency(false, true, false, settings.DangerHp, settings),
            "a full-health focus count cannot steal pursuit for a retreat, genuine emergencies can");
        check(PursuitCanMove(false, true, 7, 3.5f, false, false) &&
            PursuitCanMove(true, false, 15, 3.35f, false, false) &&
            !PursuitCanMove(true, true, 3, 3, false, false) &&
            !PursuitCanMove(false, false, 15, .2f, false, false) &&
            !PursuitCanMove(false, false, 15, 1, false, true) &&
            !PursuitCanMove(true, false, 15, 1, true, false),
            "approach outside reach or behind cover, hold on arrival, imminent completion, objective or bind");
        check(Preferred(true, selected, selected) && !Preferred(false, selected, selected),
            "selection requires explicit priority");
        check(!Preferred(true, selected, 0x42) && !Preferred(true, 0, 0) &&
            !Preferred(true, 0xE0000000, 0xE0000000), "match the full object ID and ignore empty targets");

        var turn = new Rank(50000, true, 5, selected);
        var ready = new Rank(1000, false, 2, 7, Lethal: true, LimitPriority: 3);
        check(turn.PreferTurnOver(ready, true) && !turn.PreferTurnOver(ready, false),
            "turn for a preferred enemy even with a lethal shot ready elsewhere");
        check(!ready.PreferTurnOver(turn, true) && !turn.PreferTurnOver(turn, true) &&
            !ready.PreferTurnOver(ready, true), "keep a ready target unless the turn gains selection");
        check(ready.PreferTurnOver(default, false) && !default(Rank).PreferTurnOver(default, true),
            "ordinary turns require a candidate when no shot is ready");
        check(turn.BetterTurnThan(default, true, 565, true, 5, -1) &&
            !turn.BetterTurnThan(default, true, 565, true, 4, -1) &&
            !turn.BetterTurnThan(default, true, 580, true, 5, -1),
            "selection cannot turn past reach or a blocking action status");

        AutomaticTargets(check);
        GuardResumption(check);
        Elixir(check);
        Coverage(check);
        Support(check);
    }

    private static void AutomaticTargets(Action<bool, string> check)
    {
        var close = new Rank(50000, false, 1, 1).AttackProfile(0, 1, 60000, true);
        foreach (var height in new[] { 12f, -12f })
        {
            var ledge = new Rank(14000, false, .5f, 2, Focus: 4).AttackProfile(height, 11, 60000, true);
            check(close.BetterThan(ledge, false) && !ledge.BetterThan(close, false) &&
                close.PreferTurnOver(ledge, false) && ledge.BetterThan(default, false),
                "a close contact outranks a different floor, without excluding the only viable target");
            check(!close.PreferTurnOver(ledge with { Current = true }, true) &&
                !close.BetterThan(ledge with { Lethal = true }, false) &&
                !close.PreferTurnOver(ledge with { Lethal = true }, false),
                "a verified kill or explicit choice is not displaced by a nearby turn");
        }
        var focus = new Rank(42000, false, 3, 3, Focus: 5, Team: 2).AttackProfile(0, 3, 60000, true);
        var low = new Rank(15000, false, 5, 4).AttackProfile(1, 5, 60000, true);
        var hurt = new Rank(24000, false, 6, 5, Focus: 3).AttackProfile(0, 6, 60000, true);
        var shield = new Rank(EffectiveHp(9000, 60000, 30, .8), false, 2, 6)
            .AttackProfile(0, 2, 60000, true);
        check(low.BetterThan(hurt, false) && hurt.BetterThan(focus, false) &&
            !low.Lethal && focus.BetterThan(shield, false) && shield.Pressure == 0,
            "effective health distinguishes critical, injured and shielded targets without inventing lethal hits");
        check(!low.AttackProfile(1, 5, 60000, false).BetterThan(focus, false) &&
            !low.BetterThan(focus with { Elixir = true }, false) &&
            !low.BetterThan(focus with { Current = true }, true),
            "respect execute, elixir and selected-target preferences");
    }

    private static void GuardResumption(Action<bool, string> check)
    {
        var watch = new LocalToolkit.PvpGuardWatch();
        watch.Observe(7, 19, 1000, false);
        check(watch.LastEnd(7) == 0, "a first clear observation is not a Guard end");
        watch.Observe(7, 19, 1050, true);
        var local = new LocalToolkit.PvpOffensePolicy.Retry();
        var retry = new LocalToolkit.PvpTargetRetry();
        var aim = new LocalToolkit.PvpTargetRetry.Aim(7, 3, 1, default, default);
        local.Block(1100, 7, 29058, default, default, 563);
        retry.Resolve(1080, aim, new(1100, 29058, 1, 563));
        check(local.Hold(1120, 7, 29058, default, default, watch.LastEnd(7)) &&
            retry.Check(1120, 7, 3, 1, default, default, guardEnded: watch.LastEnd(7)) ==
                LocalToolkit.PvpTargetRetry.Decision.Unavailable, "active Guard cannot reopen old failures");
        watch.Observe(7, 19, 1150, false);
        var ended = watch.LastEnd(7);
        check(ended == 1150 && !local.Hold(1150, 7, 29058, default, default, ended) &&
            retry.Check(1150, 7, 3, 1, default, default, guardEnded: ended) ==
                LocalToolkit.PvpTargetRetry.Decision.Allow, "immediately recheck availability after Guard");
        local.Block(1100, 7, 29058, default, default, 562);
        retry.Resolve(1080, aim, new(1100, 29058, 2, 566));
        check(local.Hold(1160, 7, 29058, default, default, ended) &&
            retry.Check(1160, 7, 3, 1, default, default, guardEnded: ended) ==
                LocalToolkit.PvpTargetRetry.Decision.Distance, "Guard end cannot clear range or sight failures");
        retry.Resolve(1160, aim, new(1170, 29058, 3, 563));
        watch.Observe(7, 19, 1190, false);
        check(retry.Check(1190, 7, 3, 1, default, default, guardEnded: watch.LastEnd(7)) ==
            LocalToolkit.PvpTargetRetry.Decision.Unavailable, "a continued clear observation cannot erase newer failures");
    }

    private static void Elixir(Action<bool, string> check)
    {
        check(ActiveElixir(true, 1, 29055, 0, 4.5f) && ActiveElixir(true, 1, 29055, 4.49f, 4.5f),
            "military-grade elixir active from the beginning through the live cast");
        check(!ActiveElixir(false, 1, 29055, 1, 4.5f) && !ActiveElixir(true, 1, 29055, 4.5f, 4.5f) &&
            !ActiveElixir(true, 1, 29055, 4.6f, 4.5f), "cancelled, complete and stale elixir casts");
        check(!ActiveElixir(true, 2, 29055, 1, 4.5f) && !ActiveElixir(true, 1, 29056, 1, 4.5f) &&
            !ActiveElixir(true, 1, 29055, -1, 4.5f) && !ActiveElixir(true, 1, 29055, float.NaN, 4.5f) &&
            !ActiveElixir(true, 1, 29055, 0, float.PositiveInfinity) && !ActiveElixir(true, 1, 29055, 0, 0),
            "ignore other actions, types and inconsistent timers");
        var other = new Rank(1, true, 1, 70, Focus: 48, Coverage: 10, Lethal: true, LimitPriority: 4);
        var cast = new Rank(65000, false, 2, 71, Elixir: true);
        foreach (var prefer in new[] { true, false })
        {
            check(cast.BetterThan(other, prefer) == !prefer && other.BetterThan(cast, prefer) == prefer,
                $"selection outranks a drinker only with preference enabled, both scan orders prefer={prefer}");
            check(cast.PreferTurnOver(other, prefer) == !prefer && other.PreferTurnOver(cast, prefer) == prefer,
                $"turn priority matches target priority prefer={prefer}");
            var ordinary = other with { Current = false };
            check(cast.BetterThan(ordinary, prefer) && !ordinary.BetterThan(cast, prefer) &&
                cast.PreferTurnOver(ordinary, prefer) && !ordinary.PreferTurnOver(cast, prefer),
                $"drinker beats non-selected execute, LB and focus prefer={prefer}");
            check((other with { Elixir = true }).BetterThan(cast, prefer) &&
                !(cast with { Elixir = false }).BetterThan(other, prefer),
                $"two casters and disabled option keep previous tie breakers prefer={prefer}");
            check(other.CanStopAtSelected(prefer) == prefer && !cast.CanStopAtSelected(prefer) &&
                (other with { Elixir = true }).CanStopAtSelected(prefer) == prefer,
                $"only a valid preferred selection may end the scan prefer={prefer}");
        }
        check(DirectPasses(true, true).SequenceEqual([AttackPass.Selected, AttackPass.Elixir]) &&
            DirectPasses(false, true).SequenceEqual([AttackPass.Elixir]) &&
            DirectPasses(true, false).IsEmpty && DirectPasses(false, false).IsEmpty,
            "priority passes run only with drinkers and only after selection eligibility");
        static (AttackPass, int) Shot(bool prefer, int selectedRange)
        {
            foreach (var pass in DirectPasses(prefer, true))
                foreach (var reach in new[] { 3, 25 })
                    if (reach >= (pass == AttackPass.Selected ? selectedRange : 2)) return (pass, reach);
            return default;
        }
        check(Shot(true, 21) == (AttackPass.Selected, 25) && Shot(true, 26) == (AttackPass.Elixir, 3) &&
            Shot(false, 21) == (AttackPass.Elixir, 3), "ranged selection before nearby drinker and same-tick fallback");
        check(!(other with { Hp = double.PositiveInfinity }).BetterThan(cast, true) &&
            !other.BetterTurnThan(cast, true, 562, true, 25, -1),
            "an immune or obstructed selection cannot displace a valid drinker");
        check(!cast.BetterTurnThan(default, true, 562, true, 5, -1) &&
            !cast.BetterTurnThan(default, true, 565, true, 1, -1) &&
            cast.BetterTurnThan(default, true, 565, true, 3, -1), "line of sight and turn range still required");
        check(!(cast with { Hp = double.PositiveInfinity }).BetterThan(other, true) &&
            !(cast with { Distance = float.NaN }).BetterThan(other, true), "no immune or invalid elixir target");
    }

    private static void Coverage(Action<bool, string> check)
    {
        static bool Eventide(float distance, float lateral) =>
            CoversSelected(29097, false, 0, 10, distance, .75f, .5f, lateral);

        foreach (var side in new[] { -1, 1 })
            check(Eventide(8, side * 1.5f) && !Eventide(8, side * 1.51f),
                $"Eventide line includes the target hitbox on side {side}");
        check(!Eventide(8, float.NaN), "Eventide requires a valid lateral offset");
        check(Eventide(10.5f, 0) && !Eventide(10.51f, 0), "Eventide still checks length on axis");
        check(CoversSelected(29080, false, 0, 5, 5.5f, .75f, .5f, 4) &&
            !CoversSelected(29080, false, 0, 5, 5.51f, .75f, .5f, 0),
            "circular attacks use the caster center and the target hitbox");
        check(CoversSelected(29513, true, 20, 5, 21.25f, .75f, .5f, 0) &&
            !CoversSelected(29513, true, 20, 5, 21.26f, .75f, .5f, 0),
            "ground placement uses cast range and both hitboxes");
        check(CoversSelected(29662, false, 0, 0, 26.25f, .75f, .5f, 0) &&
            !CoversSelected(29662, false, 0, 0, 26.26f, .75f, .5f, 0) &&
            !CoversSelected(29080, false, 0, 0, 10, .75f, .5f, 0),
            "only Soul Resonance receives the 25y fallback");
        foreach (var distance in new[] { -1, float.NaN, float.PositiveInfinity })
            check(!Eventide(distance, 0), $"ignore invalid selected distance {distance}");
    }

    private static void Support(Action<bool, string> check)
    {
        check(BetterRecipient(7, 7, 70, 8, 10) && !BetterRecipient(7, 8, 10, 7, 70),
            "prefer an eligible selected ally in either scan order");
        check(!BetterRecipient(0, 7, 70, 8, 10) && BetterRecipient(0, 8, 10, 7, 70) &&
            BetterRecipient(9, 8, 10, 7, 70), "ordinary triage when disabled or selection unavailable");
        check(BetterRecipient(7, 8, 70, 0, 0) && BetterRecipient(7, 7, 10, 7, 70) &&
            !BetterRecipient(7, 7, 70, 7, 70), "keep the best action and stable ties for the same recipient");

        check(Allow(29234, 80, 65, false, 2, 1, 8, [3087], [3087], preferred: true) &&
            !Allow(29234, 80, 65, false, 2, 1, 8, [3087], [3087], preferred: false),
            "Deployment Tactics can spread the selected ally's Galvanize over the caster's");
        check(!Allow(29234, 80, 65, false, 2, 1, 8, [3087], [], preferred: true) &&
            !Allow(29234, 80, 65, false, 1, 1, 8, [3087], [3087], preferred: true),
            "selected Deployment Tactics still requires Galvanize and group danger");
        check(Allow(29224, 80, 75, false, 1, 1, 30, [], [], preferred: true) &&
            !Allow(29224, 80, 76, false, 1, 1, 30, [], [], preferred: true) &&
            !Allow(29224, 80, 0, false, 1, 1, 8, [], [], preferred: true) &&
            !Allow(29224, 80, 45, false, 1, 1, 30.01f, [], [], preferred: true),
            "selected heals still require an injured living ally in range");
        check(Allow(43256, 50, 50, true, 2, 1, 0, [], [], preferred: true) &&
            !Allow(43256, 50, 50, false, 2, 1, 8, [], [], preferred: true),
            "selection cannot redirect self-only support");
        foreach (var guard in new uint[] { 3054, 3673 })
            check(!Allow(29093, 85, 45, false, 1, 1, 8, [], [guard], preferred: true) &&
                !Allow(29224, 85, 45, false, 1, 1, 8, [guard], [], preferred: true),
                $"selection respects Guard {guard} on the shield recipient or caster");
    }
}
