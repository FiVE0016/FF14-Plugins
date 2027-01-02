using LocalToolkit;
using System.Numerics;
using Review = LocalToolkit.PvpDamageReview;

internal static class DamageReviewTests
{
    internal static void Run(Action<bool, string> check)
    {
        const uint source = 0x10000001, target = 0x10000002, pet = 0x40000001;
        const int period = 4000, impact = 2400;
        const float far = 30, near = 12;
        // Synthetic player IDs only. Keep 2.4 seconds of clean history before the
        // first impact. Frame times, including the second hit of a pair, are exact.
        Review Series(float distance = far, int groups = 3, uint job = 38, int pairMs = 0,
            bool repeat = false, bool direct = true, bool gap = false, bool summoned = false,
            int targets = 1, int slots = 1, uint main = target, int damage = 5000,
            bool noGlobal = false, int castMs = 0, bool timed = true,
            Action<Dictionary<uint, Review.Actor>, int, int>? change = null)
        {
            var review = new Review();
            var skill = new Review.Skill("瀑泻", 38, 15, "战技", direct, castMs, timed);
            uint global = 100;
            for (int elapsed = 0; elapsed <= (groups - 1) * period + impact + pairMs; elapsed += 100)
            {
                int phase = elapsed % period, group = elapsed / period;
                if (gap && phase is >= 1000 and <= 2200) continue;
                long now = 10000L + elapsed;
                var frame = review.Frame(now);
                frame[source] = new(job, Vector3.Zero, .5f);
                frame[target] = new(19, new(distance, 0, 0), .5f);
                if (summoned) frame[pet] = new(0, Vector3.Zero, .5f, true, source);
                change?.Invoke(frame, phase, group);
                if (phase != impact && phase != impact + pairMs) continue;
                var hit = new Review.Hit(now, summoned ? pet : source, target, 29416, noGlobal ? 0 : ++global, damage,
                    main, targets, slots);
                review.Observe(hit, skill);
                if (repeat) review.Observe(hit, skill);
            }
            return review;
        }

        check(Series(near) is { Marked: 0, Clues: 0, Duplicates: 0 }, "normal direct attacks produce no flags");
        check(Series(groups: 1) is { Marked: 0, Clues: 1 }, "one long-range hit is only a clue");
        check(Series(groups: 2, repeat: true) is { Marked: 0, Clues: 2, Duplicates: 2 },
            "repeated copies of the same global event cannot reach the three-observation threshold");
        check(Series() is { Marked: 1, Clues: >= 3 }, "three independent sustained range discrepancies flag one actor");
        check(Series(near, job: 31) is { Marked: 1, Clues: >= 3 }, "repeated skill ownership conflicts are independent of range");
        check(Series(near, groups: 2, pairMs: 300).Marked == 0 && Series(near, pairMs: 300).Marked == 1,
            "three independent short direct GCD pairs are needed for a timing flag");
        check(Series(near, pairMs: 500).Marked == 0, "ordinary spaced receipts cannot form short pairs");
        check(Series(23.5f).Marked == 0, "both hitbox radii are removed before applying the eight-metre margin");
        check(Series(change: (f, _, _) => f[target] = new(19, new(9, 70, 6), .5f)).Marked == 0,
            "vertical difference alone never proves excessive horizontal reach");
        check(Series(change: (f, phase, _) =>
        {
            // A continuous run away from the attacker after standing in reach.
            float x = 15 + Math.Clamp(phase - 1000, 0, 1400) * .007f;
            f[target] = new(19, new(x, 0, 0), .5f);
        }).Marked == 0, "a target in reach during the observation window can move away before impact");
        check(Series(gap: true).Marked == 0, "a gap in both position histories is inconclusive");
        check(Series(change: (f, phase, _) =>
        {
            if (phase >= 1900) f[target] = new(19, new(80, 0, 0), .5f);
        }).Marked == 0, "a discontinuous jump invalidates an otherwise distant sample");
        check(Series(change: (f, _, _) => f.Remove(source)).Marked == 0 &&
            Series(change: (f, _, _) => f.Remove(target)).Marked == 0, "missing participants cannot be marked");
        check(Series(change: (f, phase, _) =>
        {
            if (phase < 2100) f[source] = new(31, Vector3.Zero, .5f);
        }).Marked == 0, "changing job during the window invalidates the continuous evidence");
        check(Series(change: (f, _, group) => f[source] = new(group == 1 ? 31u : 38u, Vector3.Zero, .5f)).Marked == 0,
            "separate jobs on a reused player ID cannot pool evidence");
        check(Series(summoned: true).Marked == 0, "pet damage cannot flag its owner");
        check(Series(direct: false).Marked == 0 && Series(near, job: 31, direct: false).Marked == 0 &&
            Series(near, pairMs: 300, direct: false).Marked == 0, "secondary effects cannot support range, job or timing flags");
        check(Series(targets: 2).Marked == 0 && Series(slots: 2).Marked == 0 &&
            Series(main: source).Marked == 0, "multi-target, multiple damage slots and secondary targets stay inconclusive");
        check(Review.Damage(3, 464, 1, 0x40) == 66000 && Review.Damage(3, 464, 1, 0xc0) == 0 &&
            Review.Damage(5, 1200, 1, 0) == 1200 && Review.Damage(6, 800, 1, 0) == 800 &&
            Review.Damage(4, 10000, 0, 0) == 0, "decode extended, mitigated and source-directed effect slots");
        check(Series(24).Clues == 0 && Series(24.01f).Marked == 1, "eight metre margin is inclusive");
        check(Series(noGlobal: true).Marked == 0 && Series(castMs: 1500).Marked == 0 &&
            Series(near, pairMs: 300, timed: false).Marked == 0,
            "unknown sequence, short pre-cast history and weavable abilities cannot score");
        check(Series(change: (f, t, _) => { if (t == 1300) f[target] = f[target] with { Covered = true }; }).Marked == 0 &&
            Series(change: (f, _, _) => f[target] = f[target] with { Radius = float.NaN }).Marked == 0,
            "guardian transfer and invalid positions are excluded");
        check(Series(near, damage: 66000) is { Marked: 0, Clues: 3 }, "unexplained large hits alone never mark a player");
        var start = new DateTimeOffset(2026, 12, 29, 0, 0, 0, TimeSpan.FromHours(8));
        string Report(Review r) => r.Report(start, 10000, 554, "测试", 1, j => $"job{j}");
        var text = Report(Series(repeat: true));
        check(text.Contains("证据|疑似|P01|2026-12-29T00:00:02.400+08:00|00000065|0|29416|5000|") &&
            text.Contains("P02 job19") && text.Contains("连续采样超距") && text.Contains("重复 3") &&
            !text.Contains(source.ToString()) && !text.Contains(source.ToString("X8")),
            "anonymous evidence retains local time, global, target index, skill, damage and explanation");
        check(Report(Series(groups: 1)).Contains("证据|线索|") && !Report(Series(near)).Contains("证据|疑似|"),
            "subthreshold and clean reports have no flagged rows");
        var repeatTarget = new Review();
        var packet = new Review.Hit(0, source, target, 41964, 19, 9000, target, 2);
        var multi = new Review.Skill("和弦箭", 23, 25, "多段技能", false);
        repeatTarget.Observe(packet, multi);
        repeatTarget.Observe(packet with { Index = 1 }, multi);
        repeatTarget.Observe(packet, multi);
        check(repeatTarget.Duplicates == 1, "same target in a different index remains a distinct receipt");
    }
}
