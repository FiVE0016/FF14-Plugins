using LocalToolkit;
using T = LocalToolkit.PvpTeamPolicy;
using Rank = LocalToolkit.PvpTargetPolicy.Rank;

internal static class TeamPolicyTests
{
    internal static void Run(Action<bool, string> check)
    {
        var snapshot = new PvpAwareness();
        void Scan(long at, bool friend = true)
        {
            snapshot.Begin(at, 0);
            snapshot.Add(1, 34, 1, 0, 100, true, false, false, false);
            snapshot.Add(2, 33, 1, 0, 100, true, false, false, false);
            if (!friend) return;
            snapshot.Add(3, 21, 1, 0, 100, false, false, false, false);
            snapshot.Add(4, 32, 1, 0, 100, false, false, false, false);
        }
        Scan(2000);
        snapshot.AllyAim(3, 1);
        snapshot.AllyAim(4, 1);
        snapshot.AllyAim(2, 1);
        snapshot.TeamHit(1500, 3, 1);
        snapshot.TeamHit(1600, 3, 1);
        snapshot.TeamHit(1800, 4, 2);
        snapshot.TeamHit(1799, 4, 1);
        snapshot.TeamHit(1650, 2, 1);
        snapshot.TeamHit(1750, 55, 1);
        snapshot.Used(1900, 1, PvpAbilityPolicy.Guard, 85);
        snapshot.Complete(100);
        var s = snapshot.Evidence(1, 2050);
        check(s.Aiming == 2 && s.Striking == 1 && snapshot.Evidence(2, 2050).Striking == 1,
            "latest ally strike once per ally, not an enemy, bystander or stale update");
        check(snapshot.Evidence(1, 2351) == default, "old team observation ignored");
        Scan(3500);
        snapshot.Complete(100);
        check(snapshot.Evidence(1, 3500).Striking == 0, "expired hit does not stick");
        snapshot.Used(3500, 1, 29056, 7);
        Scan(7500, false);
        snapshot.Used(7500, 1, 29056, 8);
        snapshot.Complete(100);
        check(snapshot.Evidence(1, 7500).PurifyAgo == 0, "second real Purify after four seconds is visible");
        Scan(7550, false);
        snapshot.Complete(100);
        check(snapshot.Evidence(1, 7600).Aiming == 0, "despawn drops vote");
        check(T.Team(0, new(1, 0, -1, -1, -1), false) == 0 &&
            T.Team(0, new(2, 0, -1, -1, -1), false) < T.Team(1, default, false), "passive lock weighs less than a hit");
        check(T.Team(1, s, false) == T.Team(0, s, false) && T.Team(3, s, true) == 0, "no double votes and no bonus on doomed targets");
        check(T.Opening(default, 0, 0, 17000, false) == 0 && T.Opening(s, 0, 10000, 17000, true) == 0 &&
            T.Opening(s, 1999, 10000, 17000, false) > T.Opening(s, 2000, 10000, 17000, false), "MP availability and unknown sample");
        check(T.Opening(new(0, 0, 5, 3, 2), 5000, 10000, 35000, false) == 5 &&
            T.Opening(new(0, 0, 38, 20, 50), 5000, 10000, 35000, false) == 0, "recent defensive use is a temporary tie-break");
        check(T.Follow(2500, 2000, 4900, true, false) == 3 && T.Follow(2500, 2000, 4900, true, true) == 0 &&
            T.Follow(3300, 2000, 4900, true, false) == 0, "fire map 04:19:37, danger or expired suppresses bonus");
        foreach (uint job in new uint[]{19,20,21,22,23,24,25,27,28,30,31,32,33,34,35,37,38,39,40,41,42})
        {
            var normal = new Rank(15500, false, 3, 8);
            var assist = new Rank(26000, false, 3, 9, Team: 10);
            check(PvpTargetPolicy.BasicAttack(job) != 0 && !PvpFullRotation.Buttons(job).IsEmpty &&
                assist.BetterThan(normal, true) && !(assist with { Late = true }).BetterThan(normal, true) &&
                !assist.BetterThan(normal with { Lethal = true }, true) &&
                !assist.BetterThan(normal with { Elixir = true }, true) &&
                !assist.BetterThan(normal with { Current = true }, true), $"shared job {job} order");
        }
        var old = new Rank(12000, false, 6, 1);
        check(!(old with { Opening = 6, Hp = 25000 }).BetterThan(old, true) &&
            (old with { Opening = 6, Hp = 15000 }).BetterThan(old, true), "resource judgement cannot erase a major HP difference");
        check((old with { Follow = 1, Hp = 13000 }).BetterThan(old, true) &&
            !(old with { Follow = 3, Hp = 5500 }).BetterThan(old with { Current = true }, true),
            "stable and low HP follow still yield to manual selection");
        var timing = new PvpImpactTiming();
        timing.Track(100, 29415, 12, 2, automatic: true);
        timing.Receive(200, 29415, 12, 0, 20, []);
        check(timing.LastHit.Target == 0, "empty ack cannot create follow");
        timing.Receive(1540, 29415, 0, 0, 21, [new(3,0,true), new(2,1,true)]);
        check(timing.LastHit is { Target: 2, Inferred: true, Applied: false, Sequence: 12 }, "matched second effect on primary only");
        timing.Confirm(new(1550, 2, 21, 0));
        check(!timing.LastHit.Applied, "other effect index ignored");
        timing.Confirm(new(1550, 2, 21, 1));
        check(timing.LastHit.Applied, "effect confirmation recorded separately");
        timing.Track(1600, 29402, 13, 3);
        timing.Receive(1699, 29402, 13, 0, 22, [new(3,0,true)]);
        timing.Track(1800, 29402, 14, 3, automatic: true);
        timing.Receive(1880, 29402, 14, 0, 23, [new(3,0,false)]);
        check(timing.LastHit.Sequence == 12, "manual and zero damage never start auto follow");
        check(T.Build(true,false,false,false,false,29407,6.9f,0,900) &&
            !T.Build(false,false,false,false,false,29407,6.9f,0,900) &&
            !T.Build(true,true,false,false,false,29407,6.9f,0,900) &&
            !T.Build(true,false,false,true,false,29407,6.9f,0,900) &&
            !T.Build(true,false,false,false,true,29407,6.9f,0,900) &&
            !T.Build(true,false,false,false,false,29407,.8f,0,900), "own wildfire only, timely, no crowding protected priorities");
    }
}
