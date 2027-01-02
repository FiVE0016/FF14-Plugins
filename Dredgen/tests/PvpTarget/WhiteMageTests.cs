using System.Numerics;
using LocalToolkit;
using static LocalToolkit.PvpWhiteMagePolicy;
using Effect = LocalToolkit.PvpMatchStats.WhiteEffect;

internal static class WhiteMageTests
{
    internal static void Run(Action<bool, string> check)
    {
        var cast = new PvpWhiteMageCast();
        void Sample(long at, float x = 0, bool moving = false, uint actor = 1, uint area = 1293) =>
            cast.Sample(at, actor, area, new(x, 0, 0), moving);
        bool Can(long at, uint action = Cure) => cast.Ready(action, at, true, true, false);
        Sample(0);
        Sample(100);
        Sample(179);
        check(!Can(179) && !Can(180), "WHM requires observed stationary frames, not wall time");
        Sample(180);
        check(Can(180) && Can(180, Glare), "WHM 180ms continuous stop opens both casts");
        Sample(200, .035f);
        Sample(220, .061f);
        check(!Can(220), "WHM accumulated small movements restart the stop");
        Sample(300, .061f);
        Sample(400, .061f);
        check(Can(400) && !Can(530), "WHM gap invalidates stale positions");
        Sample(550, .061f);
        Sample(570, .061f, true);
        check(!Can(570) && !cast.Ready(Glare, 570, false, false, false), "WHM jumping and native movement pause");
        check(cast.Ready(Glare, 570, true, false, false) && cast.Ready(Cure, 570, false, true, true),
            "WHM original standing gate and proc instant");
        foreach (var id in new uint[] { 41499, CureArea, 29226, 29227, Miracle, 29229, 29230, 43255, 29256 })
            check(cast.Ready(id, 570, false, true, false), "WHM never holds other spells " + id);
        Sample(600); Sample(700); Sample(800);
        Sample(810, actor: 2); check(!Can(810), "WHM actor change");
        Sample(900, actor: 2); Sample(990, actor: 2);
        Sample(1000, actor: 2, area: 1034);
        check(!Can(1000), "WHM zone change");
        Sample(1010, float.NaN);
        check(!cast.Active && !Can(1010), "WHM invalid position");
        Sample(1100); Sample(1200); Sample(1300);
        cast.Submitted(1300, Glare, 0);
        check(!cast.Tracking, "WHM unnumbered request cannot penalize casts");
        cast.Submitted(1300, Cure, 1);
        check(cast.Observe(1320, 1, 0, 0) == 0 && cast.Observe(1330, 1, Cure, 1.4f) == 0,
            "WHM start may lag submission");
        Sample(1350, .6f);
        check(cast.Observe(1350, 1, 0, 0) == Cure, "WHM early end with motion");
        Sample(1450, .6f); Sample(1530, .6f);
        check(!Can(1530) && Can(1530, Glare), "WHM per-spell backoff");
        cast.Resolved(Cure, 2);
        check(!Can(1530), "WHM wrong sequence cannot undo hold");
        cast.Resolved(Cure, 1);
        check(Can(1530), "WHM matched late receipt releases temporary hold");
        cast.Submitted(1540, Glare, 3);
        cast.Observe(1550, 3, Glare, .44f);
        Sample(1560, 1);
        check(cast.Observe(1560, 3, 0, 0) == 0, "WHM ordinary slidecast release not a cancellation");
        cast.Submitted(1590, Cure, 4);
        cast.Observe(1600, 4, Cure, 1.3f);
        Sample(1610, 2);
        check(cast.Observe(1610, 5, 0, 0) == 0, "WHM different request supersedes observation");
        cast.Submitted(1630, Cure, 6);
        check(cast.Observe(2800, 6, 0, 0) == 0 && cast.Observe(3800, 6, 0, 0) == 0 &&
            !cast.Tracking, "WHM no cast sample or late reply is never a cancellation");
        cast.Reset();
        check(!Can(4000), "WHM reset has no standing history");
        foreach (var s in new uint[] { 1420, 3085, 3052, 3162, 1303, 1320, 3054, 3096, 3143, 3248, 3673, 4096, 4477 })
            check(!CanTransform(true, [3139, s]), "WHM known non-transformable status " + s);
        check(!CanTransform(false, []) && CanTransform(true, [3139, 3226, 3089, 3090, 3227, 4620]),
            "WHM players only, no blanket exclusion of movement or knockback protection");
        check(PvpMitigation.DamageTaken(Glare, [3248], []) == 1, "WHM Resilience still permits damage");
        var diag = new PvpMatchDiagnostics();
        diag.WhiteMageHold(30, true); diag.WhiteMageHold(30, true); diag.WhiteMageHold(30, false);
        check(diag.WhiteMiraclePolls == 1 && diag.WhiteStandPolls == 1, "WHM multiple passes count once per tick");
        var stats = new PvpMatchStats();
        var aim = new PvpTargetRetry.Aim(99, 30, 14, default, new(14, 0, 0));
        stats.Submit(100, Cure, 1, true, aim);
        check(stats.Receive(new(1100, Cure, 1)) && stats.CureHeals == 0 && stats.CureMisses == 0 &&
            stats.WhiteEffects.Contains("待核 1"), "WHM Cure acknowledged but still waiting for effect");
        check(!stats.Receive(new(1500, Cure, 0, White: Effect.Heal, EffectTarget: 100)) &&
            !stats.Receive(new(1510, Cure, 0, OwnedPet: true, White: Effect.Heal, EffectTarget: 99)),
            "WHM different patient and pet not credited");
        check(stats.Receive(new(2100, Cure, 0, White: Effect.Miss, EffectTarget: 99)) &&
            !stats.Receive(new(2110, Cure, 0, White: Effect.Heal, EffectTarget: 99)) &&
            stats.CureMisses == 1 && stats.CureHeals == 0 && stats.Rows[Cure].Confirmed == 1,
            "WHM Cure Miss distinct from rejection, no duplicate credit");
        stats.Submit(3000, Cure, 2, true, aim);
        stats.Receive(new(4000, Cure, 2));
        check(stats.Receive(new(5000, Cure, 0, White: Effect.Heal, EffectTarget: 99)) &&
            stats.CureHeals == 1 && stats.Rows[Cure].Hits == 0, "WHM delayed heal not a damage hit");
        stats.Submit(6000, Miracle, 3, true, aim);
        stats.Receive(new(6150, Miracle, 3));
        check(stats.Receive(new(6764, Miracle, 0, White: Effect.Resisted, EffectTarget: 99)) &&
            stats.MiracleResisted == 1 && stats.MiracleApplied == 0, "WHM delayed StatusNoEffect");
        stats.Submit(30000, Miracle, 4, true, aim);
        stats.Receive(new(30100, Miracle, 4));
        check(stats.Receive(new(30764, Miracle, 0, White: Effect.Transformed, EffectTarget: 99)) &&
            stats.MiracleApplied == 1 && stats.Rows[Miracle].Confirmed == 2, "WHM transform applied once");
        stats.Submit(60000, Miracle, 5, true, aim);
        stats.Receive(new(60100, Miracle, 5));
        check(!stats.Receive(new(63000, Miracle, 0, White: Effect.Transformed, EffectTarget: 99)),
            "WHM expired effect cannot claim manual success");
        check(PvpMatchStats.DecodeWhite(Miracle, 14, 3085, 0) == Effect.Transformed &&
            PvpMatchStats.DecodeWhite(Miracle, 20, 3085, 0) == Effect.Resisted &&
            PvpMatchStats.DecodeWhite(Miracle, 14, 3086, 0) == Effect.None &&
            PvpMatchStats.DecodeWhite(Cure, 1, 0, 0) == Effect.Miss &&
            PvpMatchStats.DecodeWhite(Cure, 4, 12000, 0) == Effect.Heal &&
            PvpMatchStats.DecodeWhite(Cure, 4, 12000, 128) == Effect.None, "WHM CN effect types and flags");
        foreach (var error in new uint[] { 562, 566 })
        {
            stats = new();
            stats.Submit(100, Aquaveil, 7, true, aim);
            check(stats.Receive(new(160, Aquaveil, 7, error)) && stats.AidRecheckAt == 460 &&
                stats.TargetRetry.Check(470, 99, 30, 14, default, aim.Position) != PvpTargetRetry.Decision.Allow &&
                stats.TargetRetry.Check(470, 100, 30, 14, default, aim.Position) == PvpTargetRetry.Decision.Allow,
                "WHM blocked ally does not hold another patient " + error);
            stats.Submit(500, CureArea, 8, true, aim);
            stats.Submit(550, Glare, 9, true);
            check(stats.Receive(new(670, CureArea, 8, error)) && stats.AidRecheckAt == null,
                "WHM no release after a newer request " + error);
        }
    }
}
