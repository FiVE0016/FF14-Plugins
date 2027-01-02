using System.Reflection;
using System.Runtime.Loader;
using LocalToolkit;

if (args.Length is not (3 or 4 or 7 or 8)) throw new ArgumentException("Expected <hooks-directory> <BossMod-directory> <LocalToolkit.dll> [BossModReborn-directory [MTR-directory vnavmesh-directory Navex-directory [Dredgen.dll]]]");
var paths = args.Select(Path.GetFullPath).ToArray();
var checks = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException("FAIL " + name);
    checks++;
}

RangeEvidenceTests.Run(Check);
Check(MeleeHint.TrySolver(1, 66, 0, 0, -1, out var rearHint) && rearHint.Satisfied && rearHint.Side == MeleeSide.Rear, "RSR rear");
Check(MeleeHint.TrySolver(2, 56, 0, 1, 0, out var flankHint) && flankHint.Satisfied && flankHint.Side == MeleeSide.Flank, "RSR flank");
Check(MeleeHint.TrySolver(1, 66, MathF.PI, 0, -1, out var frontHint) && !frontHint.Satisfied &&
    !MeleeHint.TrySolver(3, 0, 0, 0, 0, out _) && !MeleeHint.TrySolver(1, 66, float.NaN, 1, 1, out _),
    "RSR front and unsupported directions");
Check(NorthTiming.CanWait(1.15f, 0.05f) && NorthTiming.CanWait(1.25f, 0), "time to finish moving");
Check(!NorthTiming.CanWait(0.85f, 0) && !NorthTiming.CanWait(1f, 0.20f), "preserve last weave opportunity");
Check(!NorthTiming.CanWait(float.NaN, 0) && !NorthTiming.CanWait(1.26f, 0) &&
      !NorthTiming.CanWait(1f, -0.2f), "unknown timing never defers True North");
var reservation = new DeferredNorth(11, 12, 13, 10_000, true, false, 0);
Check(reservation.Matches(11, 12, 13, 19_000), "same Vicewinder sequence can cover both coils");
Check(!reservation.Matches(11, 12, 13, 20_001) && !reservation.Matches(11, 12, 13, 9_999),
      "expired or invalid sequence cannot request True North");
Check(!reservation.Matches(21, 12, 13, 12_000) && !reservation.Matches(11, 21, 13, 12_000) &&
      !reservation.Matches(11, 12, 21, 12_000) && !default(DeferredNorth).Matches(0, 0, 0, 0),
      "never transfer a deferred True North to another player, map or target");
NextStrikeTests.Run(Check);
CombatRangeTests.Run(Check);
uint[] jobs = [20, 22, 30, 34, 39, 41];
foreach (var job in jobs)
{
    var bit = 1 << Array.IndexOf(jobs, job);
    Check(MeleeHint.EnabledJob(job, bit), $"job {job} own flag");
    Check(!MeleeHint.EnabledJob(job, 63 ^ bit), $"job {job} disabled");
    Check(MeleeHint.EnabledJob(job, 63), $"job {job} all flags");
}
foreach (uint job in new uint[] { 0, 1, 19, 21, 23, 25, 31, 35, 42, uint.MaxValue })
    Check(!MeleeHint.EnabledJob(job, -1), $"ignored job {job}");

// Wrath wire: direction and current angle use opposite values for side and rear.
const uint target = 0x40000001;
foreach (uint side in new uint[] { 1, 2 })
foreach (uint angle in new uint[] { 0, 1, 2 })
foreach (uint lead in new uint[] { 1, 2, 3 })
{
    var satisfied = angle == (side == 1 ? 2 : 1);
    uint action = side == 1 ? 7481u : 7482u;
    uint[] wire = [side, action, lead, target, 500, angle, satisfied ? 1u : 0u];
    Check(MeleeHint.TryRead(wire, target, out var result) &&
          result == new MeleeHint(side == 1 ? MeleeSide.Rear : MeleeSide.Flank, action, (int)lead, angle, satisfied),
          $"direction {side}, angle {angle}, lead {lead}");
    wire[6] ^= 1;
    Check(!MeleeHint.TryRead(wire, target, out var invalid) && invalid == default,
          $"inconsistent satisfied flag {side}/{angle}/{lead}");
}

uint[] sample = [1, 7481, 1, target, 1, 1, 0];
void Reject(uint[]? wire, ulong id, string label) =>
    Check(!MeleeHint.TryRead(wire, id, out var result) && result == default, label);
Reject(null, target, "no prediction");
Reject([], target, "empty");
Reject(sample[..6], target, "truncated");
Reject([.. sample, 0], target, "unknown layout");
Reject(sample, target + 1, "stale target");
Reject(sample, 0x100000000ul + target, "high ID bits must not be truncated");
Reject([1, 7481, 1, 0, 100, 1, 0], 0, "missing target");
Reject([1, 7481, 1, 0xE0000000, 100, 1, 0], 0xE0000000, "default target");
(int index, uint value)[] invalidFields =
    [(0, 0), (0, 3), (1, 0), (2, 0), (2, 4), (3, 0), (4, 0), (4, uint.MaxValue), (5, 3), (6, 2)];
foreach (var (index, value) in invalidFields)
{
    var bad = (uint[])sample.Clone();
    bad[index] = value;
    Reject(bad, target, $"invalid wire[{index}] = {value}");
}
Check(MeleeHint.TryRead(sample, target, out _), "last positive millisecond of prediction");
Check(new[] { 0, 1, 2, 3, -1, 4 }.Select(MeleeHint.Cushion).SequenceEqual(new[] { 0f, .5f, 1.5f, 3f, .5f, .5f }),
    "cushion options and fallback");

const string prefix = "BossMod.Autorotation.MiscAI.";
const string move = prefix + "NormalMovement", other = prefix + "GoToPositional";
foreach (bool duty in new[] { false, true })
{
    Check(!MeleeHint.CompatibleMovement(null, duty), "no modules");
    Check(!MeleeHint.CompatibleMovement([], duty), "no movement");
    Check(!MeleeHint.CompatibleMovement([other], duty), "positional without movement");
    Check(!MeleeHint.CompatibleMovement([move, null!], duty), "malformed module");
    Check(!MeleeHint.CompatibleMovement([move, "BossMod.Autorotation.SAM"], duty), "job rotation conflict");
    Check(!MeleeHint.CompatibleMovement([move, "BossMod.Autorotation.MiscAIExtra.Unknown"], duty), "unknown namespace");
    Check(MeleeHint.CompatibleMovement([move], duty), "normal movement");
    Check(MeleeHint.CompatibleMovement([move, other], duty) == duty, "AutoDuty positional placeholder");
}
SoloTargetTests.Run(Check);
AreaPolicyTests.Run(Check);
Console.WriteLine($"OK {checks} policy checks");

// Load only test-supplied assemblies. Never instantiate a plugin, register hooks, or attach to the game.
var context = AssemblyLoadContext.Default;
context.Resolving += (c, name) =>
{
    foreach (var dir in paths.Where((_, i) => i is not (2 or 7)))
    {
        var path = Path.Combine(dir, name.Name + ".dll");
        if (File.Exists(path)) return c.LoadFromAssemblyPath(path);
    }
    return null;
};
var boss = context.LoadFromAssemblyPath(Path.Combine(paths[1], "BossMod.dll"));
var rotations = context.LoadFromAssemblyPath(Path.Combine(paths[1], "BossMod.Autorotation.dll"));
var toolkit = context.LoadFromAssemblyPath(paths[2]);
var dredgen = paths.Length == 8 ? context.LoadFromAssemblyPath(paths[7]) : null;
var beforeEvadeJobs = checks;
EvadeJobsTests.Run(toolkit, Check);
Console.WriteLine($"OK {checks - beforeEvadeJobs} PvE evade job and charge checks");
var beforeAi = checks;
BossAiTests.Run(boss, toolkit, Check);
BossCountdownTests.Run(boss, toolkit, Check);
RaiseBossModTests.Run(boss, rotations, toolkit, Check);
Console.WriteLine($"OK {checks - beforeAi} BossMod AI checks");
if (dredgen != null)
{
    var beforePvp = checks;
    BossAiTests.RunPvp(boss, rotations, dredgen, Check);
    BossRejectTests.Run(boss, dredgen, Check);
    WrathPauseTests.Run(dredgen, Check);
    MapDirectorTests.Run(boss, dredgen, Check);
    PvpBlessingTests.Run(boss, dredgen, Check);
    Console.WriteLine($"OK {checks - beforePvp} BossMod PvP targeting and rejection checks on Dredgen {dredgen.GetName().Version}");
}
else Console.WriteLine("SKIP PvP targeting and rejection checks (provide Dredgen.dll as argument 8)");
var goalTests = new BossGoalFixture(boss, rotations, toolkit);
var policyCount = checks;
goalTests.Run(Check);
TankHealBossTests.Run(boss, rotations, toolkit, Check);
TankBusterHintTests.Run(boss, toolkit, Check);
Console.WriteLine($"OK {checks - policyCount} goal checks on BossMod {boss.GetName().Version} / LocalToolkit {toolkit.GetName().Version}");
await BossSwitchTests.Run(toolkit, context.LoadFromAssemblyName(new AssemblyName("Dalamud")), Check);
if (paths.Length >= 4)
{
    var reborn = context.LoadFromAssemblyPath(Path.Combine(paths[3], "BossModReborn.dll"));
    var start = checks;
    if (dredgen != null)
    {
        BossAiTests.RunPvp(reborn, reborn, dredgen, Check);
        BossRejectTests.Run(reborn, dredgen, Check);
        MapDirectorTests.Run(reborn, dredgen, Check);
        Console.WriteLine($"OK {checks - start} BMR PvP targeting and rejection checks on Dredgen {dredgen.GetName().Version}");
    }
    BossRebornAiTests.Run(reborn, toolkit, Check);
    if (dredgen != null) PvpBlessingTests.Run(reborn, dredgen, Check);
    BossCountdownTests.Run(reborn, toolkit, Check);
    RaiseBossModTests.Run(reborn, reborn, toolkit, Check);
    TankHealBossTests.Run(reborn, reborn, toolkit, Check);
    TankBusterHintTests.Run(reborn, toolkit, Check);
    Console.WriteLine($"OK {checks - start} checks on BossMod Reborn {reborn.GetName().Version}");
}
var navigationStart = checks;
NavigationPolicyTests.Run(toolkit, Check);
if (paths.Length >= 7)
{
    var realm = context.LoadFromAssemblyPath(Path.Combine(paths[4], "MappingTheRealm.dll"));
    var vnav = context.LoadFromAssemblyPath(Path.Combine(paths[5], "vnavmesh.dll"));
    var navex = context.LoadFromAssemblyPath(Path.Combine(paths[6], "Navex.dll"));
    RealmNavigationTests.Run(realm, toolkit, Check);
    VnavNavigationTests.Run(vnav, toolkit, Check);
    NavexNavigationTests.Run(navex, toolkit, Check);
    Console.WriteLine($"OK navigation DLLs {realm.GetName().Version} / {vnav.GetName().Version} / {navex.GetName().Version}");
}
Console.WriteLine($"OK {checks - navigationStart} navigation checks");
