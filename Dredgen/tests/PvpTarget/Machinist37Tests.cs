using LocalToolkit;
using static LocalToolkit.PvpMachinistPolicy;
using Rank = LocalToolkit.PvpTargetPolicy.Rank;

internal static class Machinist37Tests
{
    internal static void Run(Action<bool, string> check)
    {
        check(RifleRisk(18.5f, RifleSpeed(18.5f, 11.9f, 480)) &&
              RifleRisk(22, RifleSpeed(22, 19.5f, 480)) &&
              RifleRisk(20.6f, RifleSpeed(20.6f, 16.6f, 480)),
            "3913, 3922, 4021 opening distances under 24m, rapid separation");
        check(!RifleRisk(24.7f, RifleSpeed(24.7f, 26.4f, 480)) &&
              !RifleRisk(24.7f, RifleSpeed(24.7f, 24.6f, 460)) &&
              !RifleRisk(22.3f, RifleSpeed(22.3f, 21.4f, 490)),
            "closing pair, jitter and slow movement do not block walking fire");
        check(RifleSpeed(24, 18, 150) == 0 && RifleSpeed(24, 18, 970) == 0 &&
              RifleSpeed(24, float.NaN, 450) == 0 && RifleSpeed(24, 1, 480) == 0,
            "ignore undersampled, stale and impossible deltas");
        check(PoorOpening(25.1f, -2.1f) && PoorOpening(22.5f, 5) &&
              !PoorOpening(19, -2) && !PoorOpening(24.9f, -6),
            "4339 marginal Wildfire and opening separation vs 4306 and reliable closing");
        check(UsefulDetonation(1, .9f) && UsefulDetonation(3, .8f) &&
              !UsefulDetonation(4, .8f) && !UsefulDetonation(0, 1.25f) &&
              !UsefulDetonation(2, 5) && !UsefulDetonation(3, 0),
            "4306 stacks 0,2,3,4; 4339 and 4374 never stacked");
        foreach (var id in new uint[] { Basic, Blazing, Drill, Bio, Anchor, Saw, FullMetal })
            check(RiflePriority(id, false, true, 3, 0, 0) == 1 &&
                  RiflePriority(id, false, false, 7, 1, 0) == 0 &&
                  RiflePriority(id, false, true, 1, 1, 1300) == 0 &&
                  RiflePriority(id, false, true, 5, 4, 0) == 0,
                $"own source, active and stackable until impact, skill {id}");
        foreach (var id in new uint[] { Wildfire, Spite, Analysis, Turret, Detonate, 43251 })
            check(RiflePriority(id, false, true, 6, 2, 0) == 0,
                $"no mark preference for other buttons {id}");
        check(RiflePriority(Basic, false, true, 1.1f, 2, 0) == 0 &&
              RiflePriority(Bio, false, true, 1.1f, 2, 0) == 1,
            "short mark allows a fast weapon but not a late Blast Charge");
        var open = new Rank(11000, false, 11, 1, Focus: 2);
        var follow = new Rank(28000, false, 20, 2,
            RiflePriority: RiflePriority(Basic, false, true, 4, 1, 0));
        var risk = new Rank(6000, false, 23, 3,
            RiflePriority: RiflePriority(Basic, true, true, 4, 1, 0));
        check(follow.BetterThan(open, true) && open.BetterThan(risk, true) && risk.BetterThan(default, true),
            "Wildfire follow then stable alternatives then sole risky fallback");
        check(!follow.BetterThan(open with { Current = true }, true) &&
              !follow.BetterThan(open with { Elixir = true }, true) &&
              !follow.BetterThan(open with { Lethal = true }, true) &&
              !(follow with { CoverRisk = true }).BetterThan(open, true) &&
              !(follow with { Late = true }).BetterThan(open, true),
            "manual selection, elixir, execute, sight and death guards outrank Wildfire");
    }
}
