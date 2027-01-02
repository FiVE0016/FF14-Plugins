using System.Numerics;
using System.Text.Json;
using LocalToolkit;
using static LocalToolkit.PvpDisplacementPolicy;
using static LocalToolkit.PvpDisplacementPlanner;
using static LocalToolkit.PvpFullRotation;

internal static class PvpDashSettingsTests
{
    internal static void Run(Action<bool, string> check)
    {
        var defaults = PvpDashSettings.Default;
        check(JsonSerializer.Deserialize<PvpDashSettings>("{}") == defaults &&
            defaults is { NearRange: 5, ThreatRange: 30, EscapeRange: 12, SectorDegrees: 90, SafetyGain: 1,
                ReturnSeconds: 10, DamageIntervalMs: 1250, DefenseIntervalMs: 2500, ProtectSelfHp: 50,
                ProtectAllyHp: 70, EscapeHp: 50, DangerHp: 30, FinishHp: 20, AdvanceHp: 45, ChaseHp: 30,
                RetreatHp: 65, OnslaughtHp: 50, OnslaughtNearHp: 75, EscapeLow: true, EscapeFocus: true,
                EscapeRetreat: true, EscapeControl: true }, "missing settings use the original movement gates");
        var limited = defaults with
        {
            ProtectSelfHp = 0, ProtectAllyHp = 110, EscapeHp = -100, DangerHp = 300, FinishHp = 0,
            AdvanceHp = 999, ChaseHp = -1, RetreatHp = 200, OnslaughtHp = int.MinValue, OnslaughtNearHp = int.MaxValue,
            NearRange = 20, ThreatRange = 90, EscapeRange = 39, SectorDegrees = 20, SafetyGain = -1,
            ReturnSeconds = 11, DamageIntervalMs = 0, DefenseIntervalMs = 13300,
        };
        check(limited is { ProtectSelfHp: 1, ProtectAllyHp: 100, EscapeHp: 1, DangerHp: 100, FinishHp: 1,
            AdvanceHp: 100, ChaseHp: 1, RetreatHp: 100, OnslaughtHp: 1, OnslaughtNearHp: 100,
            NearRange: 15, ThreatRange: 60, EscapeRange: 30, SectorDegrees: 30, SafetyGain: 0,
            ReturnSeconds: 10, DamageIntervalMs: 250, DefenseIntervalMs: 10000 },
            "movement settings normalize out-of-bounds input");
        var loaded = JsonSerializer.Deserialize<PvpDashSettings>(
            """{"NearRange":0,"ThreatRange":0,"EscapeRange":0,"SectorDegrees":210,"SafetyGain":25,"ReturnSeconds":0,"DamageIntervalMs":20000,"DefenseIntervalMs":1}""");
        check(loaded is { NearRange: 1, ThreatRange: 1, EscapeRange: 1, SectorDegrees: 180, SafetyGain: 10,
            ReturnSeconds: 1, DamageIntervalMs: 10000, DefenseIntervalMs: 250 } && defaults == new PvpDashSettings(),
            "deserialization and edits leave the factory snapshot intact");

        var follow = defaults with { NearMode = PvpRangeMode.Job, ThreatMode = PvpRangeMode.Minimap,
            EscapeMode = PvpRangeMode.Job, SafetyGainMode = PvpRangeMode.Minimap };
        check(JsonSerializer.Deserialize<PvpDashSettings>(JsonSerializer.Serialize(follow)) == follow &&
            follow with { NearMode = PvpRangeMode.Custom, ThreatMode = PvpRangeMode.Custom,
                EscapeMode = PvpRangeMode.Custom, SafetyGainMode = PvpRangeMode.Custom } == defaults,
            "dash modes round-trip independently and switching back keeps all manual distances");
        check(JsonSerializer.Deserialize<PvpDashSettings>(
            """{"NearMode":-1,"ThreatMode":44,"EscapeMode":-4,"SafetyGainMode":99}""") == defaults,
            "unknown live distance sources fall back to custom values");
        check(!Movement(29699, 23.25f, 100, 90, false, follow, 23.25f) &&
            Movement(29699, 23.26f, 100, 90, false, follow, 23.25f) &&
            !Movement(29065, 9, 100, 90, false, follow, 23.25f) && Movement(29065, 9, 100, 90, false, follow, 5),
            "live proximity thresholds preserve fractions, override the manual cap and track job changes");
        check(Escape(29660, 20, false, false, false, 83.75f, false, follow, 83.75f, 100) &&
            !Escape(29660, 20, false, false, false, 83.76f, false, follow, 83.75f, 100) &&
            Escape(29660, 20, false, false, false, 25, false, follow, 83.75f, 25) &&
            !Escape(29660, 20, false, false, false, 25.01f, false, follow, 83.75f, 25),
            "escape respects both live distance sources, even above the manual caps");

        (PvpDashSettings Off, uint[] Ids)[] cases =
        [
            (defaults with { Damage = false }, [29065,29079,29084,29092,29123,29229,29493,29510,29532,29667,29699,29707]),
            (defaults with { Limit = false }, [29485,29515,29516,29537,39190]),
            (defaults with { Protect = false }, [29066,29484]),
            (defaults with { Ally = false }, [29261,29660,39184]),
            (defaults with { Forward = false }, [29430,29550,39210,41506]),
            (defaults with { Backward = false }, [29399,29494,29700]),
            (defaults with { Ground = false }, [29513]),
            (defaults with { Return = false }, [29551,41507]),
        ];
        var ids = cases.SelectMany(item => item.Ids).Distinct().ToArray();
        check(ids.Length == 32 && ids.All(defaults.Allows), "all 32 resolved moves retain their default eligibility");
        foreach (var (off, disabled) in cases)
        {
            check(ids.All(id => off.Allows(id) == !disabled.Contains(id)), "independent category " + disabled[0]);
            check(ids.All(id => !OffensivePass(id, false, off) && OffensivePass(id, true, off) ==
                (off.Allows(id) && PvpDisplacementCatalog.Get(id).Kind == PvpDisplacementKind.Enemy)),
                "master and offensive gates " + disabled[0]);
            check(OffensivePass(29495, false, off) && OffensivePass(29514, false, off),
                "non-movement transformations are still usable " + disabled[0]);
        }

        var attack = defaults with { NearRange = 7, DangerHp = 35, FinishHp = 15, AdvanceHp = 60,
            ChaseHp = 40, RetreatHp = 55, OnslaughtHp = 65, OnslaughtNearHp = 80 };
        bool Attack(uint id, float distance, int hp, int target) => Movement(id, distance, hp, target, false, attack);
        check(!Attack(29065, 7, 100, 10) && Attack(29065, 7.01f, 100, 10) &&
            Attack(29084, 7, 36, 90) && !Attack(29084, 7.01f, 36, 90), "near exceptions and strict gap distance");
        check(!Attack(29065, 10, 35, 16) && Attack(29065, 10, 35, 15) && Attack(29065, 10, 36, 16),
            "low health warning and permitted finishing target");
        check(!Attack(29065, 10, 59, 41) && Attack(29065, 10, 60, 41) && Attack(29065, 10, 59, 40) &&
            !Attack(29532, 10, 59, 10) && Attack(29532, 10, 60, 10), "advance, chase and Samurai rules");
        check(!Attack(29079, 10, 64, 5) && Attack(29079, 10, 65, 95) && !Attack(29079, 7, 79, 95) &&
            Attack(29079, 7, 80, 95), "Onslaught independent near and ordinary HP gates");
        check(!Attack(29700, 7, 55, 90) && !Attack(29700, 7, 56, 90) && !Attack(29399, 7, 100, 90) &&
            !Attack(29399, 7.1f, 100, 90) && !Movement(29065, 15, 100, 1, true, attack),
            "custom attack thresholds never enable backsteps or bypass Bind");
        check(Escape(29700, 55, false, false, false, 5, false, attack) &&
            !Escape(29700, 56, false, false, false, 5, false, attack) &&
            !Escape(29399, 51, false, false, false, 5, false, attack) &&
            Escape(29399, 50, false, false, false, 5, false, attack),
            "Displacement uses RetreatHp while Repelling Shot uses EscapeHp at the inclusive threshold");
        var lowerRetreat = attack with { RetreatHp = 30 };
        check(Escape(29700, 30, false, false, false, 5, false, lowerRetreat) &&
            !Escape(29700, 31, false, false, false, 5, false, lowerRetreat) &&
            Escape(29399, 31, false, false, false, 5, false, lowerRetreat),
            "a lower RetreatHp also replaces the general escape threshold");

        var defense = defaults with { ProtectSelfHp = 60, ProtectAllyHp = 40, EscapeHp = 35,
            ThreatRange = 10, EscapeRange = 18, ReturnSeconds = 3 };
        check(Rescue(60, 40, defense) && !Rescue(59, 40, defense) && !Rescue(60, 41, defense) &&
            !Rescue(99, 12, defense with { Protect = false }), "automatic rescue limits");
        check(Escape(29660, 35, false, false, false, 10, false, defense) &&
            !Escape(29660, 36, false, false, false, 10, false, defense) &&
            !Escape(29660, 35, false, false, false, 10.1f, false, defense) &&
            Escape(29660, 35, false, false, false, 18, false, defense with { ThreatRange = 30 }),
            "escape range is bounded by the threat scan");
        var offTriggers = defense with { EscapeLow = false, EscapeFocus = false, EscapeRetreat = false, EscapeControl = false };
        foreach (var id in new uint[] { 29399, 29700 })
        {
            check(!Escape(id, 1, true, false, true, 5, true, offTriggers) &&
                Escape(id, 1, false, false, false, 5, false, offTriggers with { EscapeLow = true }) &&
                Escape(id, 100, true, false, false, 5, false, offTriggers with { EscapeFocus = true }) &&
                Escape(id, 100, false, false, false, 5, true, offTriggers with { EscapeRetreat = true }) &&
                !Escape(id, 100, false, false, true, 5, false, offTriggers with { EscapeControl = true }),
                $"targeted backstep triggers remain independent and cannot clear Heavy {id}");
            check(!Escape(id, 1, true, true, false, 5, true, defense) &&
                !Escape(id, 0, true, false, false, 5, true, defense) &&
                Escape(id, 100, true, false, false, 5, false, defense, 5, 5) &&
                !Escape(id, 100, true, false, false, 5, false, defense, 4.99f, 5) &&
                !Escape(id, 100, true, false, false, 5, false, defense, 5, 4.99f),
                $"backstep requires mobility, a living player and both live distance checks {id}");
        }
        bool Trigger(PvpDashSettings settings) => Escape(29494, 10, true, true, true, 8, true, settings);
        check(!Trigger(offTriggers) && Trigger(offTriggers with { EscapeLow = true }) &&
            Trigger(offTriggers with { EscapeFocus = true }) && Trigger(offTriggers with { EscapeRetreat = true }) &&
            Trigger(offTriggers with { EscapeControl = true }) && !Escape(29513, 10, true, true, true, 8, true, defense),
            "escape reasons combine by OR without bypassing job-specific Bind restrictions");
        check(defense.CanReturn(1000, 4000) && !defense.CanReturn(1000, 4001) && !defense.CanReturn(1000, 999) &&
            !(defense with { Return = false }).CanReturn(1000, 1200), "return time measured from observed departure");
        Vector3[] enemies = [new(-3, 0, 0)];
        check(Safer(default, new(12.51f, 0, 0), enemies, 12.5f) &&
            !Safer(default, new(12.5f, 0, 0), enemies, 12.5f) && !Safer(default, new(15, 0, 0), enemies, 78),
            "a large live gain can veto escape and uses the exact strict distance threshold");
        check(Safer(default, new(2, 0, 0), enemies, 1) && !Safer(default, new(2, 0, 0), enemies, 2) &&
            !Safer(default, default, enemies, 0), "strict minimum distance gain");
        Candidate[] allies = [new(1, new(14, 0, 0), 20), new(2, new(-10, 0, 0), 20)];
        Vector3[] northEast = [new(4, 0, 4)];
        check(SafestAlly(default, allies, northEast, 60).Id == 1 &&
            SafestAlly(default, allies, northEast, 180).Id == 2 && SafestAlly(default, allies, northEast).Id == 2,
            "automatic sector tuning leaves the manual 90-degree boundary intact");
    }
}
