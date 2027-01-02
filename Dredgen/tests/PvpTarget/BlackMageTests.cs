using LocalToolkit;
using static LocalToolkit.PvpBlackMagePolicy;

internal static class BlackMageTests
{
    internal static void Run(Action<bool, string> check)
    {
        var match = new Window(false, false, false, false, 100, 2, 0, true);
        var dummy = match with { PracticeRecommendation = FireWreath };
        check(UseBurst(true, false, true, true) && !UseBurst(true, false, true, false) &&
            !UseBurst(true, false, false, true) && UseBurst(false, false, true, false) &&
            UseBurst(true, true, true, false), "protect against a nearby attacker without losing manual focus");
        check(Heal(49, 1) && !Heal(50, 1) && !Heal(49, 0) && !Heal(0, 1),
            "pre-limit recovery shares the low-health and charge gates");
        uint[] Actions(Window w, uint[] effects, uint fire = Fire, uint ice = Blizzard, uint ring = Weave)
        {
            Span<uint> buttons = stackalloc uint[8];
            var count = Order(buttons, effects, w, fire, ice, ring);
            return buttons[..count].ToArray();
        }
        uint First(uint[] candidates, params uint[] unavailable) =>
            candidates.FirstOrDefault(a => !unavailable.Contains(a));
        foreach (var w in new[] { dummy, match })
        {
            var chase = Actions(w with { Focus = true, Charges = 0 }, [3212], 30896);
            check(!chase.Contains(Manipulation) && First(chase, Lethargy) == 30896,
                "focus continues casting without automatic Aetherial Manipulation");
            // Replay the stuck Fire Wreath recommendation with independent
            // availability for each real button and new states only on effects.
            check(First(Actions(w, [])) == Fire, "BLM stationary opener");
            var crystal = Actions(w, [3212, 3223], 30896, Blizzard, FireWreath);
            check(crystal[0] == FireWreath && First(crystal, FireWreath, Lethargy) == Paradox &&
                First(crystal, FireWreath, Lethargy, Paradox) == Xenoglossy &&
                First(crystal, FireWreath, Lethargy, Paradox, Xenoglossy) == 30896,
                "unavailable wreath tries crystal, charged drain and only then fire filler");
            var spent = Actions(w with { Charges = 0 }, [3381, 4315], 41473, Blizzard, FireWreath);
            check(First(spent, Lethargy) == 41473 && !spent.Contains(Paradox) && !spent.Contains(FireWreath),
                "the actual Fire III button follows the crystal, never repeat an active ring");
            check(First(Actions(w with { Gcd = 1 }, [3212], 30896, Blizzard, FireWreath)) == FireWreath &&
                First(Actions(w with { Gcd = 1 }, [3212, 4315], 30896, Blizzard, FireWreath)) == Lethargy &&
                Actions(w with { Gcd = .25f }, [3212], 30896, Blizzard, FireWreath).Length == 0,
                "existing weave window blocks spells and avoids clipping on both routes");
            var moving = w with { Moving = true, Charges = 0 };
            check(First(Actions(moving, [3381], 41473), Lethargy) == Blizzard &&
                First(Actions(moving, [3214, 3223], Fire, 30897, IceWreath)) == IceWreath &&
                First(Actions(moving, [3214, 3223], Fire, 30897, IceWreath), IceWreath, Lethargy) == Paradox &&
                First(Actions(moving, [3382], Fire, 41474), Lethargy) == 41474 &&
                First(Actions(moving with { Moving = false }, [3382], Fire, 41474), Lethargy) == Fire,
                "movement interrupts the fire loop and stopping breaks an existing ice loop");
            check(First(Actions(w, [3222, 3215], Flare, Freeze), Lethargy, Xenoglossy) == Flare &&
                First(Actions(moving, [3222, 3212], Flare, Freeze), Lethargy) == Freeze &&
                !Actions(w, [], Flare, Freeze).Any(a => a is Flare or Freeze) &&
                !Actions(w, [3222]).Any(a => a is Fire or Blizzard), "resonance requires live adjusted spells");
            check(First(Actions(w with { Hp = 49, Charges = 1 }, [3212, 3223], 30896)) == Xenoglossy &&
                First(Actions(w with { Charges = 1 }, [3213], 29650), Lethargy) == 29650 &&
                First(Actions(w with { Charges = 1, Focus = true }, [3213], 29650), Lethargy) == Xenoglossy,
                "spend for recovery and focus, avoid wasting the last charge on normal filler");
            check(First(Actions(w with { Close = true, Pressure = true }, [3212, 3223], 30896), Lethargy) == Burst &&
                !Actions(w, [3212], 30896).Contains(Burst), "shield needs an enemy inside the actual circle");
            var danger = Actions(w with { Close = true, Pressure = true, Hp = 45 }, [3222, 3212], Flare, Freeze, FireWreath);
            check(danger[0] == Xenoglossy && danger[1] == Burst, "recovery remains available during resonance");
            check(!Actions(w, [3212], 30896, Blizzard, IceWreath).Contains(IceWreath) &&
                !Actions(w, [], 1_000_000, 41477, Weave).Any(a => a is 1_000_000 or 41477 or Weave),
                "reject the wrong wreath, placeholders, server effects and virtual buttons");
        }
        check(Actions(match with { Abilities = false, Gcd = 1 }, [3212], 30896, Blizzard, FireWreath).Length == 0 &&
            Actions(dummy with { Abilities = false, Gcd = 1 }, [3212], 30896, Blizzard, FireWreath)
                .SequenceEqual([FireWreath]), "ability opt-out still permits Wrath's actual recommendation");
        foreach (var invalid in new uint[] { 0, 1_000_004, 1_000_000, 41477, Weave, Resonance, Manipulation, 29415 })
            check(!PracticeRecommendation(invalid), $"invalid recommendation cannot start dummy rotation: {invalid}");
        foreach (var id in new uint[] { Fire, 30896, 29650, 41473, Flare, Blizzard, 30897, 29654, 41474, Freeze,
                     Xenoglossy, Paradox, Burst, Lethargy, FireWreath, IceWreath })
            check(PracticeRecommendation(id) &&
                !Actions(dummy with { PracticeRecommendation = id }, [3212]).Any(a => a is Manipulation or Resonance),
                $"practice accepts a live job recommendation without granting movement or LB: {id}");
        check(Parent(FlareStar) == Resonance && Parent(FrostStar) == Resonance &&
            Parent(IceWreath) == Weave && Parent(FireWreath) == Weave && Parent(41477) != Weave,
            "stars and rings recheck their own parent buttons");
        var star = dummy with { PracticeRecommendation = FlareStar, Abilities = false };
        check(First(Actions(star, [4317, 3381], 41473)) == FlareStar &&
            !Actions(star, [3381], 41473).Contains(FlareStar) &&
            !Actions(star with { Moving = true }, [4317, 3381], 41473).Contains(FlareStar) &&
            !Actions(star, [4317, 3382]).Contains(FlareStar), "stars require a matching live state and a usable cast");
        foreach (var mode in new[] { match, dummy, star })
        foreach (var moving in new[] { false, true })
        foreach (var health in new[] { 49, 50, 100 })
        foreach (var charges in new uint?[] { null, 0, 1, 2 })
        foreach (var gcd in new[] { 0f, .74f, .75f, 2.5f })
        {
            var w = mode with { Moving = moving, Hp = health, Charges = charges, Gcd = gcd,
                Focus = true, Pressure = true, Close = true };
            var route = Actions(w, [3212, 3223, 4317], 30896, Blizzard, FireWreath);
            check(route.Distinct().Count() == route.Length && (!moving || !route.Contains(30896u)) &&
                (charges != 0 || !route.Contains(Xenoglossy)) &&
                (gcd == 0 || route.All(id => id is FireWreath or Lethargy)) &&
                (gcd != .74f || route.Length == 0), "no duplicate, clipped, unavailable or moving hardcasts");
        }
        var guard = new PvpGuardWatch();
        foreach (var id in new uint[] { Paradox, Xenoglossy, Burst })
        {
            bool Spend(uint[] effects) => guard.CanSpend(5, 1000, 800, id, effects, []);
            check(PvpGuardImpact.Valuable(id) && PvpGuardImpact.CheckTarget(id) && !PvpGuardImpact.Reserve(id) &&
                Spend([]) && !Spend([3054]) && !Spend([3673]) && !Spend([3039]) && !Spend([1302]) &&
                !Spend([1301]) && !Spend([3180]) && !Spend([3119]), "routine spells check current protections");
        }
        foreach (var id in new uint[] { Resonance, FlareStar, FrostStar })
            check(PvpGuardImpact.Reserve(id) && !guard.CanSpend(5, 1000, 1200, id, [], []),
                "unobserved Guard is not permission to spend the limit");
        CheckStarGuard(check);
        guard.Used(5, 1000, 1);
        check(!guard.CanSpend(5, 1100, 800, Paradox, [], []), "pending Guard still covers delayed status");
        check(PvpFullRotation.Urgent(39782, true, false, [4102, 4103]) &&
            !PvpFullRotation.Urgent(39782, true, false, [4102]) &&
            !PvpFullRotation.Urgent(29658, true, false, [4103]) &&
            PvpFullRotation.Buttons(42).IndexOf(39782u) < PvpFullRotation.Buttons(42).IndexOf(39191u),
            "PCT Moogle portrait can compete with a permanent subtractive chain only while present");
    }

    private static void CheckStarGuard(Action<bool, string> check)
    {
        const uint enemy = 42;
        const long now = 10000;
        foreach (var combo in new[] { true, false })
        foreach (var id in new[] { FlareStar, FrostStar })
        {
            var watch = new PvpGuardWatch();
            watch.Observe(enemy, 19, now, false);
            var impact = PvpGuardImpact.EstimateMs(id, id == FlareStar ? 1500 : 0);
            uint[] correct = id == FlareStar ? [3212, 3213, 3381] : [3214, 3215, 3382];
            var wrong = id == FlareStar ? 3382u : 3381u;
            uint[] live = [4317, correct[0]];
            bool Ready(uint[] own, uint[] effects, bool automatic = true, uint job = Job, long at = now) =>
                watch.CheckWindow(enemy, at, impact, id, effects, own, automatic, job, 100, out _, combo);
            foreach (var stance in correct)
            {
                check(watch.CheckWindow(enemy, now, impact, id, [], [4317, stance], true, Job, 100,
                        out var why, combo) && why == PvpGuardRelief.Reason.ElementalStar &&
                    Ready([3222, 4317, stance], []) && watch.Priority(enemy, now, impact) == 0,
                    $"双星只消耗真实元素之星，不需要剩余共鸣，独立于通用连段开关 {id}/{stance}/{combo}");
            }
            check(!Ready([4317], []) && !Ready([3222, correct[0]], []) &&
                !Ready([4317, wrong], []) && !Ready([4317, wrong, correct[0]], []) &&
                !Ready(live, [], job: 19) && !Ready(live, [], automatic: false) &&
                !watch.CanSpend(enemy, now, impact, id, [], live),
                "缺状态、错元素、元素冲突、非黑魔及手动操作均不能使用双星豁免");
            check(!watch.CheckWindow(enemy, now, 800, Resonance, [], [correct[0]], true, Job, 100,
                    out _, combo) && !watch.CheckWindow(enemy, now, 0, id, [], live, true, Job, 100,
                    out _, combo), "首发灵魂共鸣及无效落点仍受限制");
            foreach (var effect in new uint[] { 3054, 3673, 3180, 1301, 1302, 3039, 3119, 1420, 895, 394 })
                check(!Ready(live, [effect]), $"双星保留当前防御、无敌与伤害转移检查 {id}/{effect}");
            check(Ready([4317, correct[0], 3120], [3119]), "贤者结界内可造成伤害时允许双星");
            watch.Used(enemy, now, 1);
            check(!Ready(live, [], at: now + PvpGuardWatch.BridgeMs), "已收到防御动作时不抢在状态前使用双星");
            watch.Observe(enemy, 19, now + 600, true);
            watch.Observe(enemy, 19, now + 1600, false);
            check(watch.CheckWindow(enemy, now + 1610, impact, id, [], live, true, Job, 100,
                    out var regular, combo) && regular == PvpGuardRelief.Reason.None &&
                !Ready([correct[0]], [], at: now + 1610) && !Ready([4317, wrong], [], at: now + 1610) &&
                Ready(live, [], automatic: false, at: now + 1610) &&
                watch.CanSpend(enemy, now + 1610, 800, Resonance, [], []),
                "真实交防窗口优先，复查失去状态或切换元素的旧计划，保留手动和灵魂共鸣判断");
        }
    }
}
