using LocalToolkit;
using Full = LocalToolkit.PvpFullRotation;

internal static class FullRotationTests
{
    internal static void Run(Action<bool, string> check)
    {
        SageTests.Run(check);
        Melee(check);
        var jobs = Enumerable.Range(1, 60).Select(x => (uint)x).Where(j => PvpTargetPolicy.BasicAttack(j) > 0).ToArray();
        check(jobs.Length == 21, "all CN jobs have a basic attack");
        foreach (var job in jobs)
        {
            var sequence = Full.Chain(job);
            var skills = Full.Buttons(job);
            var basic = PvpTargetPolicy.BasicAttack(job);
            check(!skills.IsEmpty && skills.Length + 1 <= 16, $"action buffer for job {job}");
            check(sequence.Contains(basic) || skills.Contains(basic), $"native opener for job {job}");
            check(Full.IsBasic(job, basic) && Full.IsBasic(job, 1000000) && !Full.IsBasic(job, 0) &&
                !Full.IsBasic(job, PvpAbilityPolicy.Purify) && !Full.IsBasic(job, PvpAbilityPolicy.Guard),
                $"priority only for normal keys on {job}");
            foreach (var action in skills)
                check(action is > 0 and < 1000000, "never submit a virtual button");
            foreach (var action in sequence)
                check(Full.Step(job, action, float.NaN) == basic && Full.Step(job, action, 0) == basic,
                    $"expired combo after {action}");
        }
        check(Full.Step(34, 29526, 3) == 29524 && Full.Step(34, 29527, 3) == 29525 &&
              Full.Step(38, 29418, 2) == 29417, "transformed first steps retain route position");
        check(!Full.Reserve(1000, 0, 999, 0) && !Full.Reserve(1000, 920, 0, 0) &&
               Full.Reserve(1000, 920, 900, 0) && !Full.Reserve(1100, 1000, 900, 1000) &&
              !Full.Reserve(1500, 1400, 900, 1000), "one opportunity on repeat, no indefinite input capture");
        check(Full.Enabled(true, true, true, 431, false) && Full.Enabled(true, true, true, 1116, false) &&
             !Full.Enabled(false, true, true, 431, false) && !Full.Enabled(true, false, true, 431, false) &&
             !Full.Enabled(true, true, false, 431, false) && !Full.Enabled(true, true, true, 431, true) &&
             !Full.Enabled(true, true, true, 250, false), "native mode in Seal Rock and CC independent of virtual key");
        var d = new PvpMatchDiagnostics { AutoPriority = 2, VirtualReturns = 3 };
        d.Wait(RotationCheck.ExternalReply);
        check(d.RotationText().Contains("连按让自动优先 2") && d.RotationText().Contains("等其他技能回执 1") &&
            d.RotationText().Contains("技能变换返回虚拟键 3"),
            "distinct local priority and pending receipt diagnostics");
        foreach (uint id in new uint[] { 29065, 29084, 29079, 29092, 29123, 29493, 29532, 29667, 29699 })
        {
            check(Full.Movement(id, 11.56f, 100, 90, false), $"enemy gap closer available {id}");
            check(!Full.Movement(id, 11.56f, 100, 90, true), $"no bound dash {id}");
            check(!Full.Movement(id, 11.56f, 20, 90, false), $"avoid lethal dive {id}");
        }
        foreach (uint id in new uint[] { 29399, 29700 })
            check(!Full.UtilityMovement(id) && !Full.Movement(id, 4, 100, 90, false) &&
                !Full.Movement(id, 4, 60, 90, false) && !Full.Movement(id, 0, 1, 1, false) &&
                !Full.Movement(id, 10, 100, 1, false), $"ordinary rotation never fires a targeted backstep {id}");
        foreach (uint id in new uint[] { 29066, 29261, 29430, 29484, 29494, 29513, 29550, 29551,
            29660, 39184, 39210, 41506, 41507 })
            check(Full.UtilityMovement(id) && !Full.Movement(id, 17, 100, 20, false) &&
                !Full.Movement(id, 4, 30, 20, false) && !Full.Movement(id, 4, 30, 20, true),
                $"dedicated movement buttons stay outside the ordinary attack pass {id}");
        check(!Full.UtilityMovement(29057) && !Full.UtilityMovement(43249), "Sprint and speed buff remain eligible");
        check(Full.Buttons(22).Contains(29494u) && !Full.UtilityMovement(29495) &&
              Full.Buttons(30).Contains(29513u) && !Full.UtilityMovement(29514),
              "Wyrmwind Thrust and Doton stay eligible on transformed movement buttons");
        foreach (uint id in new uint[] { 29069, 29083, 29673, 29678 })
            check(Full.Buttons(id == 29069 ? 19u : id == 29083 ? 21u : 27u).Contains(id) &&
                PvpAllLimits.IsLimit(id), "specialized LB stays available for subsequent transformed attack");
        check(Full.Parent(29225) == 29224 && Full.Parent(41501) == 41502 && Full.Parent(29508) == 29507 &&
            Full.Parent(39212) == 39211 && Full.Parent(29254) == 29253 && Full.Parent(43255) == PvpAbilityPolicy.RoleSlot,
            "support requires the actual transformed button or equipped role");
        check(!Full.Utility(29080, 20, 50, 2, 5, [], []) && Full.Utility(29080, 80, 50, 2, 5, [], []),
            "Orogeny health gate");
        check(!Full.Utility(43245, 95, 95, 2, 4, [], []) && Full.Utility(43245, 95, 95, 2, 4, [], [3054]),
            "knockback timing");
        check(!Full.Utility(29512, 95, 95, 1, 9, [], []) && !Full.Utility(29504, 95, 95, 1, 9, [], []) &&
            Full.Utility(29506, 95, 95, 1, 9, [], []) && Full.Utility(29504, 95, 95, 2, 9, [], []),
            "NIN single-target ice and group fire are not preempted by full-health Huton");
    }

    private static void Melee(Action<bool, string> check)
    {
        check(Full.ChitenReady(true, 100, 12, true, false, true, []) &&
            Full.ChitenReady(true, 100, 4, true, false, false, []) &&
            Full.ChitenReady(true, 100, 25, false, true, false, []) &&
            !Full.ChitenReady(false, 100, 4, true, true, true, []) &&
            !Full.ChitenReady(true, 100, 4, false, false, true, []) &&
            !Full.ChitenReady(true, 100, 12, true, false, false, []),
            "SAM Chiten responds to pressure or a close attacker and can prepare a full gauge counter");
        check(!Full.ChitenReady(true, 70, 4, true, true, true, [1240]) &&
            !Full.ChitenReady(true, 70, 4, true, true, true, [1318]),
            "SAM never spends a live Chiten or Zanshin replacement as a fresh counter");
        check(Full.OwnEffect(10, 10, .1f) && !Full.OwnEffect(10, 11, 1) &&
            !Full.OwnEffect(0, 0, 1) && !Full.OwnEffect(10, 10, 0) &&
            !Full.OwnEffect(10, 10, float.NaN), "melee follow-up requires our own live status");
        check(Full.Zantetsuken(50000, 50000, 0, true, [3202, 3054], [], 431) &&
            !Full.Zantetsuken(50000, 50000, 0, false, [3202], [], 431) &&
            !Full.Zantetsuken(50000, 50000, 0, true, [], [], 431) &&
            !Full.Zantetsuken(50000, 50000, 0, true, [3202, 1420], [], 431),
            "SAM own Kuzushi pierces Guard but another player, a vanished mark or a vehicle cannot enable it");
        check(Full.Zantetsuken(40000, 50000, 20, true, [3202], [], 431) &&
            !Full.Zantetsuken(40000, 50000, 21, true, [3202], [], 431) &&
            !Full.Zantetsuken(40000, 50000, 0, true, [3202, 1301], [], 431) &&
            !Full.Zantetsuken(40000, 50000, 0, true, [3202], [1345], 431),
            "SAM observes the marked damage ceiling, immunity and bind");
        check(Full.Zantetsuken(10000, 50000, 0, false, [], [], 431) &&
            !Full.Zantetsuken(10000, 50000, 10, false, [], [], 431) &&
            !Full.Zantetsuken(10000, 50000, 0, false, [], [3256], 431) &&
            !Full.Zantetsuken(13000, 50000, 0, false, [], [], 1116),
            "SAM unmarked fallback accounts for barriers, weakness, mode and existing low-HP rule");

        var guard = new PvpGuardWatch();
        guard.Observe(42, 20, 1000, true);
        guard.Observe(42, 20, 1200, false);
        var opened = guard.Priority(42, 1200, 1) == 2;
        var step = Full.Step(20, 41446, 1);
        check(opened && Full.MonkFollow(step, 5.9f, false, opened, []) == 29478 &&
            Full.MonkFollow(29475, 5, false, opened, []) == 29475 &&
            Full.MonkFollow(29475, 5.1f, false, opened, []) == 41448 &&
            Full.MonkFollow(29475, 5, false, false, []) == 0,
            "MNK restores the live combo immediately after Guard and switches to a ranged hit across a gap");
        check(Full.MonkFollow(step, 6, false, false, [3170]) == 29478 &&
            Full.MonkFollow(41445, 4, true, false, []) == 41445 &&
            Full.MonkFollow(41445, 20, true, false, []) == 41448 &&
            Full.MonkFollow(41445, 20.1f, true, false, []) == 0,
            "MNK spends Fire on Phantom Rush and follows its own Pressure Point within actual reach");
        check(Full.MonkFollow(29476, 14, false, false, [1345]) == 41448 &&
            Full.MonkFollow(29476, 14, true, true, [1343]) == 0 &&
            Full.MonkFollow(29476, 14, true, true, [3085]) == 0 &&
            Full.MonkFollow(29476, 14, true, true, [3219]) == 0 &&
            Full.MonkFollow(29476, float.NaN, false, true, []) == 0 &&
            Full.MonkFollow(29484, 2, true, true, []) == 0,
            "MNK can attack at range while bound and rejects hard control or a non-combo button");
    }
}
