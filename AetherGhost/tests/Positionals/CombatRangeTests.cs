using LocalToolkit;

internal static class CombatRangeTests
{
    internal static void Run(Action<bool, string> check)
    {
        const ulong hit = 0x40000001;
        check(CombatRangePolicy.Matches(hit, 0, 0) && CombatRangePolicy.Matches(hit, hit, hit) &&
            CombatRangePolicy.Matches(hit, 0xE0000000, hit), "range: actual attack survives empty or matching selection");
        check(!CombatRangePolicy.Matches(hit, hit + 1, 0) && !CombatRangePolicy.Matches(hit, hit, hit + 1) &&
            !CombatRangePolicy.Matches(0, 0, 0) && !CombatRangePolicy.Matches(0xE0000000, 0, 0),
            "range: selection alone, switched target or missing hit cannot request movement");
        foreach (var (job, action) in new (uint,uint)[] { (19,9),(21,31),(32,3617),(37,16137),
            (24,119),(28,163),(33,3596),(40,24283),(20,53),(22,75),(30,2240),(34,7477),(39,24373),
            (41,34606),(23,97),(31,2866),(38,15989),(25,142),(27,163),(35,7503),(42,34650) })
            check(CombatRangePolicy.Primary(job) == action, "CN primary range reference job " + job);
        check(CombatRangePolicy.Primary(0) == 0 && CombatRangePolicy.Primary(16) == 0,
            "unsupported or gathering job cannot supply range");
        check(CombatRangePolicy.MayResume(true, true, true, false, false, -1) &&
            CombatRangePolicy.MayResume(true, true, false, true, false, -1),
            "out of range first hit: engaged duty, running rotation and either skill or enmity");
        check(!CombatRangePolicy.MayResume(true, true, false, false, false, -1) &&
            !CombatRangePolicy.MayResume(false, true, true, true, false, -1) &&
            !CombatRangePolicy.MayResume(true, false, true, true, true, 6000),
            "selection alone, overworld and paused rotation do not authorize a new chase");
        var vpr = new CombatRangePolicy.Strike(34606, 3);
        foreach (uint job in new uint[] { 20, 22, 30, 34, 39, 41 })
        {
            var primary = new CombatRangePolicy.Strike(CombatRangePolicy.Primary(job), 3);
            check(CombatRangePolicy.PreferMelee(job, primary, 2.4f, 0) &&
                CombatRangePolicy.PreferMelee(job, primary, -1, 0) &&
                CombatRangePolicy.PreferMelee(job, primary, 7.4f, 566), "maintain and recover melee " + job);
        }
        check(!CombatRangePolicy.PreferMelee(41, new(34633, 20), 7.4f, 0) &&
            !CombatRangePolicy.PreferMelee(41, vpr, 7.4f, 562) &&
            !CombatRangePolicy.PreferMelee(41, vpr, 7.4f, 0) &&
            !CombatRangePolicy.PreferMelee(41, vpr, 31, 566) &&
            !CombatRangePolicy.PreferMelee(41, vpr, float.NaN, 0) &&
            !CombatRangePolicy.PreferMelee(19, new(9, 3), 2.4f, 0) &&
            !CombatRangePolicy.PreferMelee(23, vpr, 2.4f, 0), "no forced melee for a real ranged phase, blocked, invalid or other job");
        const ulong ally = 0x10000002;
        var damage = new CombatRangeEvidence.Sample(hit, 34632, 100, true);
        check(CombatRangePolicy.CanTrackThroughAlly(ally, ally, hit, damage, 3600) &&
            CombatRangePolicy.CanTrackThroughAlly(ally, 0, 0, damage, 300) &&
            !CombatRangePolicy.CanTrackThroughAlly(ally, ally, 0, damage, 3601) &&
            !CombatRangePolicy.CanTrackThroughAlly(ally, ally, 0, damage with { Confirmed = false }, 300) &&
            !CombatRangePolicy.CanTrackThroughAlly(ally, hit + 1, 0, damage, 300) &&
            !CombatRangePolicy.CanTrackThroughAlly(ally, ally, hit + 1, damage, 300) &&
            !CombatRangePolicy.CanTrackThroughAlly(ally, ally, 0, default, 300),
            "selected party member: follow only fresh actual damage with no other enemy lock or proposal");
        var evidence = new CombatRangeEvidence();
        evidence.SetScope(111, 781, 35);
        var recording = evidence.Watch(111)!;
        recording.Effect(24609, 7524, 1, 1, hit, [(hit, 500)]);
        var previous = evidence.Read(111, 781, 35, 30951, pursuit: true);
        check(previous.Action == 7524 && previous.Confirmed && evidence.Read(111, 781, 35, 30951) == default &&
            CombatRangePolicy.MayResume(true, true, false, false, previous.Confirmed, 30951 - previous.At) &&
            CombatRangePolicy.Matches(previous.Target, 0, 0) && !CombatRangePolicy.Matches(previous.Target, hit + 1, 0) &&
            CombatRangePolicy.Approach(new(7524,25), 26.21f, 566) && !CombatRangePolicy.Approach(new(7524,25), 26.21f, 0),
            "Soroban 6342ms attack gap: real distance, synthetic native results, no effect on evasion evidence");
        check(evidence.Read(111, 781, 35, 32610, true) == default &&
            !CombatRangePolicy.MayResume(true, true, false, false, true, 8001),
            "pursuit does not keep a stale effect");
        recording.Accepted(33000, 7507, hit);
        check(evidence.Read(111, 781, 35, 34201, true) == default, "never extend unconfirmed requests");
        var melee = new CombatRangePolicy.Strike(9, 3);
        var shield = new CombatRangePolicy.Strike(24, 20);
        var magic = new CombatRangePolicy.Strike(7384, 25);
        var sam = new CombatRangePolicy.Strike(7487, 6);
        check(CombatRangePolicy.Choose(19, melee, shield, melee) == melee &&
            CombatRangePolicy.Choose(19, default, shield, melee) == melee &&
            CombatRangePolicy.Choose(19, melee, magic, default) == magic, "PLD filler vs real ranged phase");
        check(CombatRangePolicy.Choose(34, default, sam, default) == sam &&
            CombatRangePolicy.Choose(19, default, default, default) == default,
            "job has variable ranges, unknown action stays put");
        foreach (var (job, action, actual) in new (uint,uint,uint)[] { (19,24,9),(21,46,31),(32,3624,3617),
            (37,16143,16137),(22,90,75),(30,2247,2240),(34,7486,7477),(39,24386,24373),(41,34632,34606) })
            check(CombatRangePolicy.ReturnAction(job, action) == actual, "recovery after fallback " + action);
        check(CombatRangePolicy.ReturnAction(19, 25748) == 0 && CombatRangePolicy.ReturnAction(41, 34633) == 0 &&
            CombatRangePolicy.ReturnAction(20, 36950) == 0, "ranged bursts never classified as fillers");
        check(CombatRangePolicy.Approach(melee, 14.5f - 1.5f, 566) &&
            !CombatRangePolicy.Approach(melee, 10.6f - 8f, 565) && !CombatRangePolicy.Approach(magic, 14.5f, 0) &&
            !CombatRangePolicy.Approach(melee, 17.7f, 0) && CombatRangePolicy.Approach(sam, 6.1f, 565) &&
            !CombatRangePolicy.Approach(sam, 5.9f, 565), "native range, target hitbox, six metre ability");
        check(!CombatRangePolicy.Approach(melee, float.NaN, 566) && !CombatRangePolicy.Approach(melee, 30.1f, 566) &&
            !CombatRangePolicy.Approach(melee, 10, 562) && !CombatRangePolicy.Approach(melee, 10, 563) &&
            !CombatRangePolicy.Approach(default, 10, 566), "no chase on blocked sight, long distance or bad data");
        foreach (uint a in new uint[] {56,3554,3563,7482,24382,34610,34611,34621,36947,36970})
            check(CombatRangePolicy.Side(a) == MeleeSide.Flank, "CN flank " + a);
        foreach (uint a in new uint[] {66,88,2255,2258,3556,7481,24383,25772,34612,34613,34622,36971})
            check(CombatRangePolicy.Side(a) == MeleeSide.Rear, "CN rear " + a);
        var hint = new MeleeHint(MeleeSide.Rear, 7481, 1, 0, false);
        check(CombatRangePolicy.CanPrepare(new(7481, 3), hint) &&
            !CombatRangePolicy.CanPrepare(new(7482, 3), hint) && !CombatRangePolicy.CanPrepare(sam, hint) &&
            !CombatRangePolicy.CanPrepare(magic, hint with { Lead = 2 }) &&
            CombatRangePolicy.CanPrepare(new(7477, 3), hint with { Lead = 2 }),
            "matching positional wins, no stale hint over ranged or opposite positional");
    }
}
