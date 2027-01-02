using System.Numerics;
using LocalToolkit;
using static LocalToolkit.PvpMachinistPolicy;

internal static class MachinistTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(FullMode(true, 31, true) && !FullMode(false, 31, true) && !FullMode(true, 31, false),
            "Machinist mode requires both switches");
        foreach (var job in new uint[] { 0, 23, 38, 42 })
            check(!FullMode(true, job, true), $"Machinist mode excludes job {job}");

        foreach (var key in new uint[] { PvpTargetPolicy.SingleTarget, Basic, Blazing, Drill, FullMetal })
            check(DeferInput(Job, key, false, 0, 0xE0000000) && DeferInput(Job, key, false, 5, 5)
                && !DeferInput(Job, key, true, 5, 5) && !DeferInput(Job, key, false, 5, 7)
                && !DeferInput(20, key, false, 5, 5), $"defer only MCH attack repeats {key}");
        foreach (var key in new uint[] { Turret, Scatter, Spite, 29054, 1_000_004, 1_000_001 })
            check(!DeferInput(Job, key, false, 0, 0), $"keep manual priority {key}");
        check(TurretWindow(0) && TurretWindow(.75f) && !TurretWindow(.5f) && !TurretWindow(float.NaN),
            "a distant turret can open outside rifle range without clipping a pending GCD");
        check(AlternateProbe(565, Basic) == FullMetal && AlternateProbe(565, Blazing) == Blazing &&
            AlternateProbe(0, Blazing) == Blazing && AlternateProbe(562, Basic) == 0 &&
            AlternateProbe(566, Basic) == 0 && AlternateProbe(565, 1_000_004) == 0,
            "directional range probe, transformed action and pause boundaries");
        PvpTargetPolicy.Rank Opponent(uint skill, bool guard) => new(
            PvpTargetPolicy.EffectiveHp(guard ? 10000u : 20000u, 60000, 0,
                PvpMitigation.DamageTaken(skill, guard ? [3054u] : [], [])), false, 15, guard ? 2u : 1u);
        var a = Opponent(Basic, false);
        var b = Opponent(Drill, true);
        check(a.BetterThan(Opponent(Basic, true), false) && b.BetterThan(Opponent(Drill, false), false)
            && RestoreFirst(Job, a.Id, Drill, b.Id, a.Id), "Basic A -> Drill B -> Basic A retries Drill on A");
        check(!RestoreFirst(Job, a.Id, Drill, b.Id, 3) && !RestoreFirst(Job, a.Id, Spite, b.Id, a.Id)
            && !RestoreFirst(Job, a.Id, Scatter, b.Id, a.Id) && !RestoreFirst(20, a.Id, Drill, b.Id, a.Id),
            "no unverified third enemy or reserved action after reranking");

        foreach (var id in new uint[]
            { 29402, 29404, 29405, 29406, 29407, 29408, 29409, 29412, 29414, 29415, 41468, 41469, 41470 })
            check(PlayerSkill(id), $"Machinist action {id} including transformed buttons");
        foreach (var id in new uint[] { 0, 29403, 29410, 29411, 29413, 29416, 29054, 43251, uint.MaxValue })
            check(!PlayerSkill(id), $"reject obsolete, effect, turret and unrelated actions {id}");

        check(Tool([]) == 0 && Tool([3148, 3149, 3154, 3155, 3158]) == 0, "no tool without ready status");
        check(BioInReach(12, 0, 2.5f) && BioInReach(10, 1, 2) && !BioInReach(10.1f, 1, 2) &&
            !BioInReach(12.1f, -5, 1) && !BioInReach(float.NaN, 0, 1),
            "do not prepare Analysis for a Bio target leaving the 12y cone before the next GCD");
        check(BoostedTool([3158, 3150, 3151], [Bio, Basic]) == Bio &&
            BoostedTool([3158, 3151, 3152], [Anchor, Basic]) == Anchor &&
            BoostedTool([3158, 3150, 3151], [Anchor, Basic]) == 0 &&
            AnalysisWindow(1.5f, Anchor, [3151, 3152]),
            "the adjusted tool wins over the previous stage's lingering status");
        foreach (var (status, id, range) in new[] { (3150u, Drill, 25), (3151u, Bio, 12),
                     (3152u, Anchor, 25), (3153u, Saw, 25) })
        {
            check(AnalysisWindow(1, id, [status]) && AnalysisWindow(1.75f, id, [status, 3149, 2018]) &&
                !AnalysisWindow(1, id, []) && !AnalysisWindow(1, id, [status, 3158]) &&
                !AnalysisWindow(1, id, [status == 3151 ? 3150u : 3151u]),
                $"Analysis follows the real transformed tool and does not refresh 3158: {id}");
            foreach (var invalid in new[] { 0, .75f, .919f, .999f, float.NaN, float.PositiveInfinity })
                check(!AnalysisWindow(invalid, id, [status]), $"No late or invalid Analysis weave {id}/{invalid}");
            check(AnalysisTarget(range, range, 0) && !AnalysisTarget(range + .1f, range, 0) &&
                !AnalysisTarget(float.NaN, range, 0), $"Tool range excludes search offsets for {id}");
            foreach (var failure in new uint[] { 562, 563, 565, 566, 579 })
                check(!AnalysisTarget(3, range, failure), $"Cannot prepare tool {id} when blocked by {failure}");
            check(BoostedTool([3158, status], [Blazing, id, Basic]) == id &&
                BoostedTool([3158, status], [Basic]) == 0 && BoostedTool([status], [id]) == 0,
                $"Prefer boosted {id} only when the current rotation includes it");
        }
        check(!AnalysisWindow(1.5f, 0, []) && !AnalysisWindow(1.5f, Basic, [3150]),
            "Do not reserve Analysis for an unresolved button or the rifle");
        check(ToolReadyByGcd(2, 0, 0, 1) && ToolReadyByGcd(1, 20, 12, 1) &&
            ToolReadyByGcd(0, 20, 9.2f, 1) && !ToolReadyByGcd(0, 20, 8.5f, 1) &&
            !ToolReadyByGcd(0, 0, 0, 1) && !ToolReadyByGcd(0, 40, 19.5f, 1) &&
            !ToolReadyByGcd(0, 20, float.NaN, 1), "Next tool charge, not time to full or Analysis cooldown");
        check(!AnalysisTarget(21.8f, 12, 0) && !ToolReadyByGcd(0, 20, 1.29f, 1.29f) &&
            AnalysisWindow(1.13f, Anchor, [3152]) && ToolReadyByGcd(1, 20, 11.27f, 1.13f) &&
            AnalysisTarget(10.7f, 25, 0), "Replay: distant Bio, long recharge, then a reachable Anchor");
        foreach (var (ready, skill) in new[] { (3150u, 29405u), (3151u, 29406u), (3152u, 29407u), (3153u, 29408u) })
            check(Tool([3158, ready, 3149]) == skill, $"resolve Machinist tool from {ready}");
        check(Tool([3153, 3152, 3151, 3150]) == 29405, "overlapping tool statuses resolve in chain order");

        check(CanFinish(1) && CanFinish(40000) && !CanFinish(40001), "Marksman's Spite effective HP threshold");
        double Effective(uint hp, int shield, params uint[] statuses) =>
            PvpTargetPolicy.EffectiveHp(hp, 60000, shield, PvpMitigation.DamageTaken(Spite, statuses, []));
        check(CanFinish(Effective(34000, 10)) && !CanFinish(Effective(34001, 10)), "Spite counts barriers");
        check(!CanFinish(Effective(10000, 0, 3054)) && !CanFinish(Effective(1, 0, 1302)),
            "Guard and invulnerability block otherwise lethal Spite");
        check(CanFinish(Effective(45000, 0, 3154)), "analyzed Chain Saw vulnerability can enable Spite");
        foreach (var hp in new[] { -1d, 0, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            check(!CanFinish(hp), $"invalid effective HP {hp}");

        check(ShouldDetonate(0.01f) && ShouldDetonate(1.4f), "Detonate just before Wildfire expires");
        foreach (var seconds in new[] { -1f, 0f, 1.401f, 8f, float.NaN, float.PositiveInfinity })
            check(!ShouldDetonate(seconds), $"no early or expired Detonate at {seconds}");

        var origin = new Vector3(30, -3, 40);
        check(TurretReach(origin, origin) && TurretReach(origin, origin + new Vector3(15, 0, 20)),
            "turret uses a relative ground position up to 25 metres");
        check(!TurretReach(origin, origin + new Vector3(15, 1, 20)) &&
            !TurretReach(origin, origin + new Vector3(25.01f, 0, 0)), "turret range includes elevation");
        check(!TurretReach(origin, new Vector3(float.NaN)) && !TurretReach(new Vector3(float.PositiveInfinity), origin),
            "turret rejects invalid coordinates");
    }
}
