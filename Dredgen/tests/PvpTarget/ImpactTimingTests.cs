using LocalToolkit;
using static LocalToolkit.PvpImpactTiming;

internal static class ImpactTimingTests
{
    internal static void Run(Action<bool, string> check)
    {
        const uint shot = 29415, drill = 29405, blast = 29402, other = 29403;
        const uint enemy = 3333333;
        var timing = new PvpImpactTiming();
        Outcome[] primary = [new(10, 0, true), new(enemy, 1, true)];
        void Confirm(uint seq, long at, uint id, uint global) =>
            timing.Receive(at, id, seq, 0, global, []);
        check(!timing.HasHits && timing.Typical(shot) == 0, "No estimated enemy timing without samples");
        timing.Track(1000, drill, 1, enemy);
        Confirm(1, 1148, drill, 111);
        check(timing.Safety(drill) == 0, "A fast acknowledgement alone must never measure the hit");
        timing.Receive(1230, drill, 0, 0, 117, [new(10, 0, true)]);
        check(timing.Safety(drill) == 0, "An unrelated target cannot supply a sample");
        timing.Receive(2236, drill, 0, 0, 222, primary);
        check(timing.Safety(drill) == 1236 && timing.Typical(drill) == 0,
            "One delayed hit can only extend protection, not change the typical execution speed");
        timing.Confirm(new(2277, enemy, 222, 0));
        timing.Confirm(new(2277, enemy, 333, 1));
        timing.Confirm(new(2277, 10, 222, 1));
        timing.Confirm(new(2100, enemy, 222, 1));
        check(timing.Safety(drill) == 1236, "Reject incorrect target, index, global sequence and impossible chronology");
        timing.Confirm(new(2277, enemy, 222, 1));
        timing.Confirm(new(2400, enemy, 222, 1));
        timing.Receive(2500, drill, 0, 0, 222, primary);
        check(timing.Safety(drill) == 1277 && timing.Samples(drill) == 1,
            "Only one target-side confirmation and one first hit");
        var report = timing.Describe(id => "钻头", true, true);
        check(report.Contains("148 / 1236* / 1277") && !report.Contains(enemy.ToString()),
            "Three distinct clocks, unique inferred attribution and anonymous report");

        timing.Track(4000, shot, 2, enemy);
        Confirm(2, 4105, shot, 300);
        timing.Receive(5440, shot, 0, 0, 301, [new(enemy, 1, false)]);
        timing.Receive(5555, shot, 0, 0, 302, primary);
        check(timing.Samples(shot) == 0, "Explicit zero or immunity cannot train a later positive hit");
        timing.Track(6000, shot, 3, enemy);
        timing.Receive(6150, shot, 3, 579, 0, []);
        timing.Receive(6440, shot, 3, 0, 303, primary);
        check(timing.Safety(shot) == 0, "A rejected request is terminal");
        timing.Track(7000, shot, 4, enemy);
        timing.Receive(7060, shot, 0, 0, 304, primary);
        check(timing.Safety(shot) == 0, "No anonymous attribution before confirmation");
        timing.Track(15000, blast, 5, enemy);
        timing.Track(15100, blast, 6, enemy);
        Confirm(5, 15200, blast, 401);
        Confirm(6, 15300, blast, 402);
        timing.Receive(15500, blast, 0, 0, 403, primary);
        check(timing.Samples(blast) == 0, "Overlapping casts are ambiguous");
        timing.Receive(15600, blast, 6, 0, 404, primary);
        check(timing.Samples(blast) == 1, "A later explicit sequence still matches");
        timing.Receive(15700, blast, 0, 0, 405, primary);
        check(timing.Samples(blast) == 1, "An ambiguous old anonymous follow-up stays excluded");

        timing.Track(22000, blast, 7, enemy);
        Confirm(7, 22150, blast, 500);
        Confirm(88, 22350, blast, 501);
        timing.Receive(23000, blast, 0, 0, 502, primary);
        check(timing.Samples(blast) == 1, "Untracked use invalidates attribution of anonymous damage");
        timing.Track(30000, drill, 8, enemy);
        timing.Receive(32500, drill, 8, 0, 600, primary);
        timing.Confirm(new(35000, enemy, 600, 1));
        check(timing.Typical(drill) == 2500 && timing.Samples(drill) == 2,
            "A slow instant action uses measured delay and ignores an implausibly late effect confirmation");
        timing.Track(36000, drill, 9, enemy);
        timing.Receive(42001, drill, 9, 0, 601, primary);
        check(timing.Samples(drill) == 2, "Discard expired requests");
        timing.Track(43000, 29409, 10, enemy);
        Confirm(10, 43100, 29409, 602);
        timing.Receive(44500, 29409, 0, 0, 603, primary);
        check(timing.Samples(29409) == 0, "No anonymous detonation, pet or tick timing");

        for (uint i = 0; i < 10; ++i)
        {
            var sent = 50000 + i * 3000L;
            timing.Track(sent, blast, 20 + i, enemy);
            timing.Receive(sent + (i == 8 ? 5100 : 1600), blast, 20 + i, 0, 700 + i, primary);
            timing.Track(sent, other, 40 + i, enemy);
            timing.Receive(sent + 700, other, 40 + i, 0, 800 + i, primary);
        }
        check(timing.Typical(blast) == 1600 && timing.Safety(blast) == 1600 && timing.Samples(blast) == 7,
            "One outlier among seven observations does not dominate");
        check(timing.SpeedBonus(other, 1000) > timing.SpeedBonus(blast, 0) &&
            timing.SpeedBonus(blast, 0) > timing.SpeedBonus(drill, 0),
            "Measured arrival includes cast time and is more informative than instant-cast flags");
        Span<uint> order = [blast, 0, other, drill];
        PvpTacticalPolicy.OrderBurst(order, [], 0, timing);
        check(order.SequenceEqual([drill, 0u, other, blast]), "Faster equal-potency skill wins without moving unclassified actions");

        var hp = new PvpFinisherPolicy();
        hp.Sample(100, 14000, 60000);
        hp.Sample(350, 12000, 60000);
        hp.Sample(650, 10000, 60000);
        check(hp.CanLand(650, 0, 10000, 1, 12000, 700) && !hp.CanLand(650, 0, 10000, 1, 12000, 2500),
            "Sustained focus changes the choice for a slower skill");
        check(!hp.CanLand(650, 0, 10000, 1, 9900, 700), "Never presume future allied damage to reach lethal");
        hp.Sample(850, 14500, 60000);
        check(hp.CanLand(850, 0, 14500, 0, 18000, 500) && !hp.CanLand(850, 0, 14500, 0, 18000, 2000),
            "Recent healing can outpace a slow skill");
        hp.Sample(1700, 26500, 60000);
        hp.Sample(1900, 24000, 60000);
        hp.Sample(2300, 20500, 60000);
        check(hp.CanFinish(2300, 0, 20500, 1) && !hp.CanFinish(2300, 0, 20500, 1, 2400),
            "Spite keeps its baseline but extends it after later impacts");
        var guard = new PvpGuardWatch();
        check(guard.Describe(enemy, 1000).Contains("未知"), "Unknown is not ready");
        guard.Used(enemy, 1000, 2);
        guard.Observe(enemy, 19, 1100, true);
        guard.Observe(enemy, 19, 2200, false);
        check(guard.Describe(enemy, 2200).Contains("预计"), "Estimate is labelled");
        guard.Observe(enemy, 19, 28400, false);
        check(guard.Priority(enemy, 28400, 800) > 0 && guard.Priority(enemy, 28400, timing.Safety(drill)) < 0,
            "A later impact can close an otherwise valid Guard gap");
        guard.Observe(enemy, 19, 31010, false);
        check(guard.Describe(enemy, 31010).Contains("可能") && guard.Describe(enemy, 32000).Contains("未知"),
            "Elapsed time only implies possible availability until observation expires");
        DelayedAreaHits(check);
    }

    private static void DelayedAreaHits(Action<bool, string> check)
    {
        const uint reference = 55, splash = 56, burst = 29657, flareStar = 41480, frostStar = 41481;
        // Anonymous BossMod request-to-event intervals from the two CN matches
        // on 2026-12-20. The self shield is index 0. Only enemy effects count.
        var timing = new PvpImpactTiming();
        timing.Track(1000, burst, 76, reference);
        timing.Receive(1160, burst, 76, 0, 1, []);
        timing.Receive(1561, burst, 0, 0, 2, []);
        timing.Confirm(new(1620, reference, 2, 0));
        check(!timing.HasHits, "A self-only shield cannot train Burst");
        timing.Track(20000, burst, 92, reference);
        timing.Receive(20143, burst, 92, 0, 3, []);
        timing.Receive(20580, burst, 0, 0, 4, [default, new(reference, 1, true)]);
        timing.Confirm(new(20774, reference, 4, 1));
        check(timing.Safety(burst) == 774 && timing.Typical(burst) == 0,
            "Burst timing starts at the request and follows the referenced enemy through target confirmation");
        timing.Track(40000, burst, 177, reference);
        timing.Receive(40094, burst, 177, 0, 5, []);
        timing.Receive(40528, burst, 0, 0, 6, [default, new(splash, 1, true), new(reference, 2, true)]);
        timing.Confirm(new(40713, splash, 6, 1));
        timing.Confirm(new(40865, reference, 6, 2));
        var report = timing.Describe(_ => "磁暴", true, true);
        check(timing.Samples(burst) == 2 && timing.Typical(burst) == 865 &&
            report.Contains("磁暴（参考敌人）") && report.Contains("94 / 528* / 865"),
            "The second enemy can be the reference without training on the earlier splash");

        timing.Track(50000, flareStar, 109, reference);
        timing.Receive(50900, flareStar, 109, 0, 7, []);
        timing.Receive(51525, flareStar, 0, 0, 8, [new(reference, 0, true)]);
        timing.Confirm(new(51620, reference, 8, 0));
        timing.Receive(53525, flareStar, 0, 0, 9, [new(reference, 0, true)]);
        check(timing.Samples(flareStar) == 1 && timing.Safety(flareStar) == 1620,
            "Flare Star uses its first direct hit only, with the cast included");
        timing.Track(60000, frostStar, 204, reference);
        timing.Receive(60095, frostStar, 204, 0, 10, []);
        timing.Receive(60780, frostStar, 0, 0, 11, [new(reference, 0, true), new(splash, 1, true)]);
        timing.Confirm(new(60844, reference, 11, 0));
        timing.Confirm(new(60992, splash, 11, 1));
        check(timing.Samples(frostStar) == 1 && timing.Safety(frostStar) == 844,
            "Frost Star ignores a later splash confirmation");

        var excluded = new PvpImpactTiming();
        foreach (var id in new uint[] { 41464, 41465, 41466, 41964, 29404, 29130, 29422, 29549, 41457,
                     41470, 29412, 29413, 29673, 29681, 41476, 41477, 41511 })
        {
            excluded.Track(1000, id, id, reference);
            excluded.Receive(1150, id, id, 0, id, []);
            excluded.Receive(1600, id, 0, 0, id + 1, [new(reference, 0, true)]);
        }
        check(!excluded.HasHits, "Timing and protection reject the same ambiguous unnumbered outcomes across jobs");
    }
}
