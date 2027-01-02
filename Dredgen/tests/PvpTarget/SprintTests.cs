using LocalToolkit;
using static LocalToolkit.PvpAbilityPolicy;
using static LocalToolkit.SprintChoice;

internal static class SprintTests
{
    internal static void Run(Action<bool, string> check)
    {
        var w = new PvpSprintWindow();
        w.Sample(0,19,new(0,0,0),true);
        w.Sample(100,19,new(.6f,1,0),true);
        check(w.AwayFrom(new(-4,0,0)) && !w.Approaching(new(-4,0,0)), "actual movement away");
        check(!w.AwayFrom(new(4,0,0)) && w.Approaching(new(4,0,0)), "approach is not retreat");
        check(!w.AwayFrom(new(.6f,0,4)) && !w.AwayFrom(new(-40,0,0)), "ignore strafing and remote contacts");
        w.Sample(200,19,new(.6f,10,0),true);
        check(!w.AwayFrom(new(-2,0,0)), "enemy displacement and height are not self movement");
        w.Sample(300,19,new(9,0,0),true);
        check(!w.AwayFrom(new(-2,0,0)), "dash rejected");
        w.Sample(600,19,new(10,0,0),true);
        check(!w.AwayFrom(new(-2,0,0)), "stale sample excluded");
        w.Sample(700,40,new(10.6f,0,0),true);
        check(!w.AwayFrom(new(-2,0,0)), "job switch invalidates motion");
        w.CancelByHand();
        w.Reset();
        check(w.ManualCancel, "manual sprint cancel survives an animation lock");
        w.Sample(800,40,new(10.6f,0,0),false);
        check(!w.ManualCancel, "stop then run re-arms sprint");
        check(w.Decide(800,false,true,false,true,0,true)==AttackSoon, "available attack wins even during retreat");
        check(w.Decide(801,false,false,true,false,0,false)==AttackSoon, "reserve approaching attack");
        check(w.Decide(802,false,false,false,false,0,false)==Travel, "no extra waiting after haste");
        check(w.Decide(900,false,true,false,false,0,true)==Retreat, "in range withdrawal without blocking skill");
        w.Reset();
        check(w.Decide(1000,false,true,false,false,0,false)==BriefGap &&
              w.Decide(1199,false,true,false,false,0,false)==BriefGap &&
              w.Decide(1200,false,true,false,false,0,false)==Gap, "normal gap filters short movement");
        check(w.Decide(1201,true,false,false,false,0,true)==Obstructed &&
              w.Decide(1350,true,false,false,false,0,true)==Obstructed &&
              w.Decide(1351,true,false,false,false,0,true)==Retreat, "real LOS grace");
        foreach (var gcd in new[] { .001f,.75f,1.5f,2.4f,float.NaN,float.PositiveInfinity })
            check(w.Decide(1400,false,true,false,false,gcd,true)==Cooldown &&
                  w.Decide(1400,false,false,false,false,gcd,false)==Cooldown, "shared cooldown cannot be skipped");
        var stats = new PvpMatchStats();
        // PLD game replay relative to the Elixir confirmation.
        stats.Submit(210,Sprint,3390,true);
        check(stats.Receive(new(308,Sprint,3390,582)) && stats.SprintRetryAt == 608 &&
              stats.SprintLatency == 98 && !stats.Waiting(411,3390), "582 releases only Sprint after 300 ms");
        check(!stats.Receive(new(330,Sprint,3390,582)) && stats.SprintRetryAt == null, "duplicate reply");
        stats.Submit(640,Sprint,3391,true);
        check(stats.Receive(new(740,Sprint,3391,582)) && stats.SprintRetryAt == null, "no fast retry loop");
        stats.Submit(2450,Sprint,3392,true);
        check(stats.Receive(new(2550,Sprint,3392)) && stats.SprintLatency == 100 &&
            stats.SprintRetryAt == null && !stats.Receive(new(2680,Sprint,0)) &&
            stats.Rows[Sprint].Confirmed == 1, "only numbered confirmation counted");
        foreach (var reply in new PvpMatchStats.Reply[] { new(1100,Sprint,0,582), new(1100,Sprint,22,582),
                     new(2001,Sprint,21,582), new(1100,Sprint,21,579), new(1100,Guard,21,582) })
        {
            var test = new PvpMatchStats();
            test.Submit(1000,Sprint,21,true);
            test.Receive(reply);
            check(test.SprintRetryAt == null, $"do not shorten sprint backoff for {reply}");
        }
        foreach (var accepted in new[]{true,false})
        {
            var other = new PvpMatchStats();
            other.Submit(1000,Sprint,21,true);
            other.Submit(1100,Recuperate,22,accepted);
            check(other.Receive(new(1190,Sprint,21,582)) && other.SprintRetryAt == null,
                "late rejection cannot unlock another request");
        }
        Console.WriteLine("Sprint direction, cooldown, attack priority and rejection tests passed.");
    }
}
