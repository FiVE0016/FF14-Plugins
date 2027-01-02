using static LocalToolkit.PvpTargetPolicy;
using static LocalToolkit.PvpMitigation;

var checks = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new InvalidOperationException("FAIL " + label);
    checks++;
}

if (args is ["--pursuit"])
{
    PursuitNavigationTests.Run(Check);
    MovementReplayTests.Run(Check);
    AwarenessTests.Run(Check);
    Console.WriteLine($"DREDGEN pursuit checks passed: {checks}");
    return;
}

if (args is ["--feedback"])
{
    AbilityTests.Run(Check);
    SelfHealTests.Run(Check);
    MatchTests.Run(Check);
    AllLimitsTests.Run(Check);
    FullRotationTests.Run(Check);
    SelectedTargetTests.Run(Check);
    RecoveryAndRetryTests.Run(Check);
    GuardWatchTests.Run(Check);
    PvpApproachTests.Run(Check);
    PvpDisplacementPolicyTests.Run(Check);
    PvpChitenChecks.Run(Check);
    PaladinTests.Run(Check);
    MachinistTests.Run(Check);
    ToolAdvanceTests.Run(Check);
    ControlTests.Run(Check);
    Console.WriteLine($"DREDGEN feedback checks passed: {checks}");
    return;
}

DancerReceiptTests.Run(Check);
JobTimingTests.Run(Check);
SageTiming52Tests.Run(Check);
Healing52Tests.Run(Check);
SelfHealTests.Run(Check);
Offense52Tests.Run(Check);
Tactics52Tests.Run(Check);
ThreatCatalogTests.Run(Check);
ThreatViewTests.Run(Check);
TeamPolicyTests.Run(Check);
PvpChitenChecks.Run(Check);
FocusDefenseTests.Run(Check);
SmartFinisher49Tests.Run(Check);
ExecutionTests.Run(Check);
ExecutionDefenseTests.Run(Check);
PvpMapTests.Run(Check);
BlackMageTests.Run(Check);
BlackMageTacticsTests.Run(Check);
RecoveryAndRetryTests.Run(Check);
ResourceTests.Run(Check);
ExecutionReceiptTests.Run(Check);
CadenceTests.Run(Check);
AwarenessTests.Run(Check);
PursuitNavigationTests.Run(Check);
MovementReplayTests.Run(Check);
AutomationRecoveryTests.Run(Check);
RadarAlertTests.Run(Check);
RadarColorTests.Run(Check);
DamageReviewTests.Run(Check);
RadarLayoutTests.Run(Check);
TacticalTests.Run(Check);
MitigationTests.Run(Check);
GuardPolicyTests.Run(Check);
GuardImpactTests.Run(Check);
GuardWatchTests.Run(Check);
GuardBurstTests.Run(Check);
CastSafetyTests.Run(Check);
GuardReliefTests.Run(Check);
LimitSafetyTests.Run(Check);
OffensePolicyTests.Run(Check);
MovingArrivalTests.Run(Check);
DuelTests.Run(Check);
GuardHitTests.Run(Check);
ProtectionLogTests.Run(Check);
GaugeProbeTests.Run(Check);
ImpactTimingTests.Run(Check);
ManualGuardTests.Run(Check);
RecommendationTests.Run(Check);
AbilityTests.Run(Check);
WarriorTests.Run(Check);
WarriorMovementTests.Run(Check);
WarriorTimingTests.Run(Check);
HealerSupportTests.Run(Check);
WhiteMageHealTests.Run(Check);
WhiteMageTests.Run(Check);
AstrologianTests.Run(Check);
AstrologianAreaTests.Run(Check);
AllLimitsTests.Run(Check);
FullRotationTests.Run(Check);
ControlTests.Run(Check);
PvpPluginHintsTests.Run(Check);
PvpDisplacementPlannerTests.Run(Check);
PvpDisplacementPolicyTests.Run(Check);
PvpApproachTests.Run(Check);
PvpDashSettingsTests.Run(Check);
PaladinTests.Run(Check);
TacticsTests.Run(Check);
MachinistTests.Run(Check);
SummonerTests.Run(Check);
ManualGroundTests.Run();
SelectedTargetTests.Run(Check);
RotationRangeTests.Run(Check);
ScatterRangeTests.Run(Check);
GroundRangeTests.Run(Check);
IconTests.Run(Check);
FinisherTests.Run();
ScatterTests.Run();
TurretTests.Run();
MatchTests.Run(Check);
ViperPolicyTests.Run(Check);
AttackRangeTests.Run(Check);
ImpactProtectionTests.Run(Check);
ToolAdvanceTests.Run(Check);
Machinist37Tests.Run(Check);
Pending37Tests.Run(Check);
Receipts37Tests.Run(Check);
NinjaPolicyTests.Run(Check);
NinjaExecutionTests.Run(Check);
Post35StatsTests.Run(Check);
MountTests.Run(Check);
Console.WriteLine("Finisher, Scattergun, turret, movement and match statistics tests passed.");

// CN PvP actions with a hostile target, used to check the reach of self buffs.
var attacks = new (uint Job, uint Action)[]
{
    (19, 29058), (21, 29074), (32, 29085), (37, 29098),
    (24, 29223), (28, 29231), (33, 29242), (40, 29256),
    (20, 29475), (22, 29486), (30, 29500), (34, 29523), (39, 29538), (41, 39157),
    (23, 29391), (31, 29402), (38, 29416),
    (25, 29649), (27, 29664), (35, 41486), (42, 39191),
};
foreach (var (job, attack) in attacks)
{
    Check(BasicAttack(job) == attack, $"PvP range check for job {job}");
    Check(!OffensiveSelf(attack), $"hostile action {attack} never targets self");
}
foreach (var job in new uint[] { 0, 1, 18, 26, 29, 36, uint.MaxValue })
    Check(BasicAttack(job) == 0, $"unknown or unsupported job {job}");
foreach (var action in new uint[] { 29080, 29082, 29095, 41438, 41511, 29253, 29258, 29481, 29496, 29507, 29511,
    29526, 29527, 29528, 29536, 39189, 29414, 29422, 29657, 41494, 39213 })
    Check(OffensiveSelf(action), $"allow offensive self action {action}");
foreach (var action in new uint[] { 0, SingleTarget, 1_000_004, 29054, 29055, 29056, 29057, 29415, 29485, 29513, 29711 })
    Check(!OffensiveSelf(action), $"exclude placeholder, defensive, movement and limit actions {action}");

foreach (var action in new uint[] { 29236, 41442, 39186, 39200, 39201, 39202, 39203, 39214, 41476, 41478 })
    Check(AllowSelfRecommendation(action, true) && !AllowSelfRecommendation(action, false),
        $"additional Wrath recommendation {action} does not reroute a manual key");
foreach (var action in new uint[] { 29106, 39185, 39187, 39188, 39204, 39211, 29234, 29094, 41457, 41470, 41475, 41477 })
    Check(!AllowSelfRecommendation(action, true), $"keep unrelated or indirect actions out of self routing {action}");
Check(AllowSelfRecommendation(29414, false) && AllowSelfRecommendation(39213, false),
    "retain earlier manual routes");
Check(WrathSelfButton(29236) == 29236 && WrathSelfReady(29236, 29236, [], true, false) &&
    !WrathSelfReady(29236, 29236, [3093], true, false) && !WrathSelfReady(29236, 29236, [3094], true, false) &&
    WrathSelfRadius(29236, 15, true, []) == 0, "Expedient party radius does not cap the hostile opener");
Check(WrathSelfButton(41442) == 29106 && WrathSelfReady(41442, 41442, [4293], true, false) &&
    !WrathSelfReady(41442, 29106, [4293], true, false) && !WrathSelfReady(41442, 41442, [], true, false) &&
    WrathSelfRadius(41442, 6, true, [4098]) == 6, "Fated Brand needs the live Continuation proc and six-yard coverage");
Check(WrathSelfButton(39186) == 39185 && WrathSelfReady(39186, 39186, [4096], true, false) &&
    !WrathSelfReady(39186, 39185, [4096], true, false) && !WrathSelfReady(39186, 39186, [4098], true, false) &&
    WrathSelfRadius(39186, 6, true, [4096]) == 6 && WrathSelfRadius(39186, 6, true, [4096, 4098]) == 15 &&
    WrathSelfRadius(39186, 6, false, [4096, 4098]) == 6, "Backlash requires Scales, expanded radius only in practice");
for (uint motif = 39200; motif <= 39203; ++motif)
{
    uint sketch = 4124 + (motif - 39200);
    Check(WrathSelfButton(motif) == 39204 && WrathSelfReady(motif, motif, [sketch], true, false) &&
        !WrathSelfReady(motif, 39204, [sketch], true, false) && !WrathSelfReady(motif, motif, [], true, false) &&
        !WrathSelfReady(motif, motif, [sketch], false, true) && !WrathSelfReady(motif, motif, [sketch, 4324], false, false) &&
        WrathSelfReady(motif, motif, [sketch, 4324], false, true), $"Creature Motif {motif} sketch and instant checks");
}
Check(WrathSelfButton(39214) == 39213 && WrathSelfReady(39214, 39214, [4102], false, false) &&
    !WrathSelfReady(39214, 39214, [4102], true, false) && !WrathSelfReady(39214, 39214, [], false, false) &&
    !WrathSelfReady(39214, 39213, [4102], false, false), "only follow a live moving palette cancellation");

const uint match = 1032;
Check(!Eligible(0, true, 0), "no player in an unknown territory");
foreach (uint skill in new uint[] {29482, 29483, 29484, 29485})
    Check(UseNormalAttack(20, skill) && !UseNormalAttack(31, skill), $"avoid stalling Monk on {skill}");
Check(UseNormalAttack(31, 29415) && !UseNormalAttack(20, 29415), "reserve Marksman's Spite");
foreach (uint skill in new uint[] {0, 29481, 29414, 29405, 29475, SingleTarget, 1_000_004})
    Check(!UseNormalAttack(20, skill) && !UseNormalAttack(31, skill), $"no substitution for {skill}");
Check(Eligible(match, true, 0), "enemy player in a match");
Check(!Eligible(match, false, 541), "no dummy in a match");
Check(!Eligible(match, false, 0), "exclude pets and other NPCs");
Check(Eligible(250, false, 541), "training dummy in the Wolves' Den");
Check(!Eligible(250, false, 540), "exclude other NPCs in the Den");
Check(!Eligible(250, true, 0) && !Eligible(250, true, 541), "never pick players during dummy practice");

bool Rotate(bool enabled = true, bool pvp = true, uint zone = match, bool practice = false, bool drawn = true,
    bool casting = false, bool queued = false, bool locked = false, bool guarding = false, bool manual = false) =>
    MayRotate(enabled, pvp, zone, practice, drawn, casting, queued, locked, guarding, manual);
Check(Rotate(), "ready for PvP");
Check(!Rotate(enabled: false), "disabled");
Check(!Rotate(pvp: false, practice: true), "practice cannot enable PvE rotation");
Check(!Rotate(zone: 0, practice: true), "unknown territory");
Check(!Rotate(zone: Den), "practice requires opt-in");
Check(Rotate(zone: Den, practice: true), "practice opt-in");
Check(!Rotate(zone: Den, practice: true, enabled: false), "practice is not a session toggle");
Check(!Rotate(drawn: false), "sheathed");
Check(!Rotate(casting: true), "already casting");
Check(!Rotate(queued: true), "preserve action queue");
Check(!Rotate(locked: true), "animation lock");
Check(!Rotate(guarding: true), "preserve Guard");
Check(!Rotate(manual: true), "respect manual action");
Check(!Rotate(zone: Den, practice: true, manual: true), "respect manual action during practice");

Check(StartMacro == "/dredgen start", "hotbar macro starts the session without a toggle");
foreach (var start in new[] { false, true })
{
    Check(SessionEnabled(false, true, start, !start) == start, "login or reload applies startup preference");
    Check(!SessionEnabled(true, false, start, true), "logout disables live rotation");
    Check(!SessionEnabled(false, false, start, true), "no startup on title screen");
    Check(!SessionEnabled(true, true, start, false), "login defaults cannot undo a live pause");
    Check(SessionEnabled(true, true, start, true), "login defaults cannot stop a live rotation");
}
var macroArgument = StartMacro[(StartMacro.IndexOf(' ') + 1)..];
foreach (var initial in new[] { false, true })
{
    Check(SessionCommand(" On ", initial) == SessionAction.Start &&
        SessionCommand(macroArgument, initial) == SessionAction.Start, $"on and start are idempotent for {initial}");
    Check(SessionCommand(" StOP ", initial) == SessionAction.Stop, $"only stop requests termination from {initial}");
    Check(SessionCommand("oFF", initial) == (initial ? SessionAction.StopHint : SessionAction.Status),
        $"off never terminates a held session from {initial}");
    Check(SessionCommand("  StaTus ", initial) == SessionAction.Status &&
        SessionCommand("", initial) == SessionAction.Status && SessionCommand("  ", initial) == SessionAction.Status,
        $"empty and status report the session from {initial}");
    Check(SessionCommand("ToGgLe  ", initial) == (initial ? SessionAction.StopHint : SessionAction.Start),
        $"legacy toggle cannot terminate a held session from {initial}");
    foreach (var command in new[] { "toggle on", "stop all", "stopped", "st op", "mode off", "unknown" })
        Check(SessionCommand(command, initial) == SessionAction.Usage, $"reject malformed or unrelated command {command}");
    foreach (var whileSheathed in new[] { false, true })
    {
        bool Ready(bool drawn) => MayRotate(initial, true, match, false, drawn,
            false, false, false, false, false, whileSheathed);
        Check(Ready(true) == initial, $"drawn eligibility depends on the active session, {initial}");
        Check(Ready(false) == (initial && whileSheathed), $"sheathed rotation requires both switches, {initial}");
    }
}

bool Sheathed(bool pvp = true, uint zone = match, bool practice = false, bool casting = false,
    bool queued = false, bool locked = false, bool guarding = false, bool manual = false) =>
    MayRotate(true, pvp, zone, practice, false, casting, queued, locked, guarding, manual, whileSheathed: true);
Check(Sheathed(), "sheathed option allows rotation in a PvP match");
Check(!Sheathed(pvp: false, practice: true), "sheathed option cannot enable PvE rotation");
Check(!Sheathed(zone: 0, practice: true), "sheathed option blocks an unknown territory");
Check(!Sheathed(zone: Den) && Sheathed(zone: Den, practice: true), "sheathed practice still requires opt-in");
Check(!Sheathed(zone: Den, practice: true, manual: true), "sheathed practice respects manual action");
Check(!Sheathed(casting: true), "sheathed option respects casting");
Check(!Sheathed(queued: true), "sheathed option preserves queue");
Check(!Sheathed(locked: true), "sheathed option respects animation lock");
Check(!Sheathed(guarding: true), "sheathed option preserves Guard");
Check(!Sheathed(manual: true), "sheathed option respects manual action");

Check(EffectiveHp(5000, 10000, 20, .5) == 14000, "scale HP and shield together");
Check(EffectiveHp(5000, 10000, 150, 1) == 20000, "shields above maximum HP");
Check(EffectiveHp(5000, 10000, -1, 1) == 5000, "invalid shield cannot reduce HP");
Check(EffectiveHp(uint.MaxValue, uint.MaxValue, 100, 1) == 2.0 * uint.MaxValue, "no integer overflow");
Check(double.IsPositiveInfinity(EffectiveHp(0, 10000, 50, 1)), "shield cannot revive a dead target");
Check(double.IsPositiveInfinity(EffectiveHp(1, 0, 0, 1)), "unknown maximum HP");
foreach (var factor in new[] { -1.0, 0, double.NaN, double.NegativeInfinity, double.PositiveInfinity })
    Check(double.IsPositiveInfinity(EffectiveHp(100, 100, 0, factor)), $"invalid damage multiplier {factor}");

Rank Pick(bool prefer, params Rank[] candidates)
{
    Rank best = default;
    foreach (var candidate in candidates)
        if (candidate.BetterThan(best, prefer)) best = candidate;
    return best;
}

var selected = new Rank(12000, true, 12, 1);
var low = new Rank(8000, false, 20, 2);
var near = new Rank(8000, false, 5, 3);
var tie = new Rank(8000, false, 5, 4);
Check(Pick(false).Id == 0, "no target when empty");
Check(Pick(false, selected, low) == low, "effective HP before current target");
Check(Pick(true, low, selected) == selected, "explicit priority beats lower effective HP");
Check(Pick(true, low, near) == near, "without a selection prefer closer among equal HP");
Check(Pick(false, near, selected with { Hp = 8000 }).Current, "current target breaks equal HP before distance");
Check(Pick(false, tie, near) == near && Pick(false, near, tie) == near, "stable final tie by ID");
Check(Pick(false, low, selected with { Distance = 0 }) == low, "range alone cannot beat lower HP");
foreach (var invalid in new[]
{
    selected with { Hp = double.NaN }, selected with { Hp = double.PositiveInfinity },
    selected with { Distance = float.NaN }, selected with { Distance = float.PositiveInfinity },
})
{
    Check(Pick(true, invalid).Id == 0, "reject invalid first candidate");
    Check(Pick(true, low, invalid) == low, "invalid selection cannot displace valid target");
}

Rank Enemy(uint action, uint hp, int shield, bool current, params uint[] statuses) =>
    new(EffectiveHp(hp, 60000, shield, DamageTaken(action, statuses, [])), current, 8, 5);
Check(Pick(false, low, Enemy(29402, 4000, 10, true)) == low, "shield reverses raw HP order");
Check(Pick(false, low, Enemy(29402, 5000, 0, true, 4096)) == low, "mitigation reverses raw HP order");
Check(Pick(false, low, Enemy(29402, 9000, 0, false, 4476)).Id == 5, "vulnerability reverses raw HP order");
Check(Pick(false, low, Enemy(29402, 1000, 0, true, 3054)) == low, "Guard discourages a normal attack");
Check(Pick(false, low, Enemy(29405, 1000, 0, true, 3054)).Id == 5, "Drill can finish the guarded target");
Check(Pick(true, low, Enemy(29405, 1, 0, true, 1302)) == low, "immunity overrides current preference");
Check(Pick(true, Enemy(29402, 1, 0, true, 3039), Enemy(29402, 0, 0, false)).Id == 0,
    "no fallback when every target is invalid");

Console.WriteLine($"PvP targeting: {checks} checks passed");
