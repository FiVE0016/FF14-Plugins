using System.Numerics;
using LocalToolkit;
using static LocalToolkit.PvpDisplacementPolicy;
using Kind = LocalToolkit.PvpDisplacementKind;

internal static class PvpApproachTests
{
    internal static void Run(Action<bool, string> check)
    {
        var s = new PvpDashSettings { AdvanceHp = 70, EscapeHp = 70, RetreatHp = 70, DangerHp = 50,
            FinishHp = 10, ChaseHp = 30, NearRange = 3, ThreatRange = 60, EscapeRange = 30 };
        check(CasterChase(true, true, 30, s) && !CasterChase(true, true, 31, s) &&
            !CasterChase(false, true, 1, s) && !CasterChase(true, false, 1, s) && !CasterChase(true, true, 0, s),
            "caster only chases a live low-HP enemy with the full skill plan in combat");
        var overlap = Escape(29066, 70, false, false, false, 14, false, s);
        check(overlap && DefensiveUse(29066, overlap, false, s) == Kind.Ally &&
            !OffensivePass(29065, true, s, overlap) && OffensivePass(29065, true, s, false) &&
            OffensivePass(29058, true, s, overlap), "70% overlap, no immediate return on failed or cooling escape");
        check(!OffensivePass(29065, true, s, Escape(29066, 100, true, false, false, 13, false, s)) &&
            OffensivePass(29516, true, s, true) && !OffensivePass(29516, true, s with { Limit = false }, true),
            "focus blocks re-engage but preserves independent LB policies");
        foreach (var (job, id) in new (uint, uint)[] { (20,29484), (25,29660), (30,29513), (33,41506),
            (38,29430), (39,29550), (40,29261), (41,39184), (42,39210) })
        {
            var spec = PvpDisplacementCatalog.Get(id);
            var max = spec.FreeAim ? spec.Distance + 5 : spec.Range;
            var off = s with { Forward = false, Ground = false, Ally = false, Protect = false };
            check(PvpDisplacementCatalog.ExtraButtons(job).Contains(id) &&
                PvpDisplacementCatalog.CanAdvance(id) && !OffensivePass(id, true, s) &&
                CanCloseGap(id, max, 5, 70, 90, false, false, off, 3),
                $"shared movement can pursue without rescue or escape {id}");
            check(!CanCloseGap(id, 12, 5, 70, 10, false, true, s, 3) &&
                !CanCloseGap(id, 12, 5, 100, 10, true, false, s, 3) &&
                !CanCloseGap(id, 12, 5, 100, 10, false, false, s with { Damage = false }, 3) &&
                !CanCloseGap(id, 12, 5, 69, 31, false, false, s, 3) &&
                !CanCloseGap(id, 12, 5, 50, 11, false, false, s, 3) &&
                CanCloseGap(id, 12, 5, 60, 30, false, false, s, 3), $"permission and HP gates {id}");
            check(!CanCloseGap(id, 5, 5, 100, 100, false, false, s, 3) &&
                !CanCloseGap(id, 8, 5, 100, 100, false, false, s, 8) &&
                !CanCloseGap(id, 12, 0, 100, 100, false, false, s, 3) &&
                !CanCloseGap(id, max + .1f, 5, 100, 100, false, false, s, 3) &&
                !CanCloseGap(id, float.NaN, 5, 100, 100, false, false, s, 3) &&
                !ObjectiveAllows(id, true), $"distance, unavailable follow-up and hold objective {id}");
        }
        foreach (uint id in new uint[] { 29066, 29399, 29494, 29495, 29514, 29551, 29700, 41507, 29516, 0 })
            check(!CanCloseGap(id, 14, 5, 100, 10, false, false, s, 3),
                $"no ally-only, backstep, return, replacement or LB as pursuit {id}");
        var start = new Vector3(0, 1, 0);
        var target = new Vector3(21, 1, 0);
        check(ApproachPoint(29430, start, target, 10, out var dash) && dash == new Vector3(10, 1, 0) &&
            EntersReach(start, dash, target, 1, 15) && !EntersReach(start, dash, target, 1, 5) &&
            !EntersReach(start, start, target, 1, 25) && !EntersReach(start, dash, target with { Y = 18 }, 1, 15),
            "fixed step, actual remaining reach and vertical separation");
        check(!ApproachPoint(29550, start, new(13,1,0), 15, out _) &&
            !ApproachPoint(29494, start, target, 15, out _) &&
            !ApproachPoint(29551, start, target, 15, out _) &&
            !ApproachPoint(29513, start, start, 20, out _) &&
            ApproachPoint(29513, start, target, 20, out var ground) && ground.X == 19.75f &&
            ApproachPoint(29513, start, target, 12, out var shorter) && shorter.X == 11.75f,
            "no overshoot, only ground can shorten its step or use the reduced search radius");
    }
}
