using LocalToolkit;
using V = LocalToolkit.PvpThreatView;
using Rank = LocalToolkit.PvpTargetPolicy.Rank;

internal static class ThreatViewTests
{
    private static readonly V.Options All = new(true, true, true, true, true);
    internal static void Run(Action<bool, string> check)
    {
        var v = new V();
        void Begin(long t) => v.Begin(t, 1, 31, 7, All);
        void AddMage(bool guarding = false, bool blocked = false, uint cast = 0) =>
            v.Add(7, 25, true, 1, 16, guarding, blocked, default, cast);
        check(!v.Fresh(0) && v.Detail(0, 0) == "", "blank view");
        Begin(1000);
        AddMage(true);
        v.Complete();
        check(v.CooldownCount == 0 && v.Priority(7, 1000) == 0, "first sight of existing guard cannot date start");
        Begin(1100);
        AddMage();
        v.Effect(1010, 7, 29056, 66, 0);
        v.Effect(1020, 7, 29409, 67, 0);
        v.Effect(1030, 7, 29657, 0, 0);
        v.Effect(1600, 7, 29657, 10, 0);
        v.Complete();
        check(v.Summary is { Id: 7, Purify: 4, Key: 0, Guard: 0, Selected: true },
            "job filter, unconfirmed use and future effect rejected");
        Begin(1200);
        AddMage(true);
        v.Effect(1180, 7, 29054, 11, 0);
        v.Effect(1190, 7, 29657, 12, 0);
        v.Complete();
        check(v.Summary is { Key: 20, Guard: 30, Purify: 4 } && v.Detail(7, 1200).Contains("磁暴"), "three concurrent timers");
        for (var i = 1300; i <= 5200; i += 100)
        {
            Begin(i);
            AddMage();
            if (i == 3700) v.Effect(i, 7, 29657, 12, 0);
            v.Complete();
        }
        check(v.Summary is { Key: 16, Guard: 26, Purify: 0 }, "duplicate cannot restart a timer and Purify expires");
        check(v.Fresh(5550) && !v.Fresh(5551) && v.Detail(7, 5551) == "", "stale draw expiry");
        Begin(5300); v.Complete();
        Begin(5400); AddMage(cast:41480); v.Complete();
        check(!v.Summary.Timed && v.Summary.Burst == "耀星" && v.Priority(7,5400)==2,
            "absent player discarded and casting now visible");
        Begin(5500); AddMage(); v.Complete();
        check(v.Bursts.Length == 0 && v.Priority(7,5500)==0, "ended cast not sticky");
        Begin(5600); AddMage(blocked:true,cast:41480); v.Complete();
        check(v.Bursts.Length == 1 && v.Priority(7,5600)==0, "display cannot bypass protection");
        var cast = V.Receipt(29409,0,123,true);
        check(cast > uint.MaxValue && V.Receipt(29409, 9,123,true) == 9 &&
            V.Receipt(29409,0,0,true) == 0 && V.Receipt(29409,0,123,false)==0 &&
            V.Receipt(29415,10,43,true)==0, "packet namespace, no active threat from LB confirmation");
        check(V.Primary(2,2,3) && !V.Primary(2,5,1) && !V.Primary(2,0,4) &&
            !V.Primary(0xE0000000,0,1), "splash and invalid actor are not a primary");
        v.Reset();
        Begin(10000);
        AddMage();
        v.Add(2,24,false,7,100,false,false,default,0);
        v.Add(8,31,true,1,144,false,false,[2018],0);
        v.Add(9,31,true,8,64,false,false,default,0);
        v.Add(10,31,true,81,64,false,false,default,0);
        v.Effect(9900,7,0,0,1);
        v.Effect(9950,7,0,0,1);
        v.Effect(9900,2,0,0,7);
        v.Effect(9940,2,0,0,7);
        v.Effect(9950,9,0,0,8);
        v.Complete();
        check(v.Links.Length == 4 && v.LockCount == 4 && v.FocusCount == 0, "locks, repeats, unloaded targets and same-side hits");
        Begin(10100);
        AddMage();
        v.Add(2,24,false,7,100,false,false,default,0);
        v.Add(8,31,true,1,144,false,false,[2018],0);
        v.Effect(10050,8,0,0,1);
        v.Effect(10040,1,0,0,7);
        v.Complete();
        check(v.FocusCount == 2 && v.Links.Length == 4 && v.Detail(7,10100).Contains("被集火 2人"),
            "both sides count distinct players including self");
        var friendly = 0;
        foreach(var l in v.Links)
        {
            check(l.Hit && (l.Hostile ? l.Target == 0 : l.Target == 7), "direction from source to victim");
            if(!l.Hostile) friendly++;
        }
        check(friendly==2,"balanced sides");
        v.Begin(10200,1,31,7,new(false,false,false,true,true));
        AddMage(cast:41480);
        v.Add(2,24,false,7,100,false,false,default,0);
        v.Complete();
        check(v.LockCount == 0 && v.Links.Length == 2 && v.Bursts.IsEmpty && v.Summary == default &&
            v.Priority(7,10200)==2, "show focus only while retaining separate priority");
        v.Begin(10300,1,31,7,new(true,true,true,false,false));
        AddMage(cast:41480);
        v.Add(2,24,false,7,100,false,false,default,0);
        v.Effect(10290,7,29657,123,0);
        v.Complete();
        check(v.FocusCount == 0 && v.Links.Length == 3 && v.Bursts.Length == 1 && v.Priority(7,10300)==0 &&
            v.Summary.Key == 20, "watch-only mode");
        Begin(10400);
        v.Add(7,31,true,1,16,false,false,[2018],0);
        v.Complete();
        check(v.Summary is {Job:31,Key:0,Rank:2}, "job identity resets observations");
        Begin(11000); AddMage(); v.Complete();
        check(v.Summary == default && !v.Fresh(10900), "long pause and clock reversal");
        v.Reset();
        check(v.Links.Length == 0 && v.Bursts.Length == 0 && !v.HasFrame,"zone and logout clear");
        var raised = new Rank(33500, false, 12, 3) { Threat = 2 };
        var normal = new Rank(30300, false, 10, 2);
        check(raised.BetterThan(normal,true) && !(raised with { Threat=0 }).BetterThan(normal,true),
            "threat breaks similar effective-HP tie only");
        foreach(var better in new Rank[]{normal with { Lethal=true },normal with { Current=true },
            normal with { Elixir=true },normal with { Cluster=1 },normal with { Coverage=1 },
            normal with { RiflePriority=1 },normal with { Team=1 },normal with { Focus=1 },
            normal with { Follow=2 },normal with { LimitPriority=1 },normal with { Hp=9000 }})
            check(!raised.BetterThan(better,true) && better.BetterThan(raised,true), "existing strategy outranks threat");
        check(!(raised with { Late=true }).BetterThan(normal,true) && !(raised with { CoverRisk=true }).BetterThan(normal,true),
            "arrival and sight override priority");
        for (int i=0;i<128;i++) Crowd(v,20000+i*100);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i=0;i<1000;i++) Crowd(v,32800+i*100);
        var bytes = GC.GetAllocatedBytesForCurrentThread()-before;
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        check(v.Links.Length==6 && v.Bursts.Length==3 && v.ObservedBursts==48 && v.FocusCount==2,"72 players bounded links and flags");
        check(bytes==0, "no allocations in warmed 72-player threat model");
        Console.WriteLine($"Threat snapshot: 1000 x 72 players, {bytes} allocated bytes, {elapsed.TotalMilliseconds:F2} ms total");
    }

    private static void Crowd(V v,long now)
    {
        v.Begin(now,1,31,25,All);
        for (uint i=2;i<=72;i++)
            v.Add(i,25,i>24,i>24?1u:25u,i*i,false,false,[3222],0);
        for (uint i=1;i<=72;i++)
            v.Effect(now-1,i,0,0,i>24?1u:25u);
        v.Complete();
    }
}
