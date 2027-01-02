using LocalToolkit;

internal static class GaugeProbeTests
{
    internal static void Run(Action<bool, string> check)
    {
        const int self = 300001, enemy = 500003, ally = 700007;
        var probe = new PvpGaugeProbe();
        var values = new int[48];
        values[3] = self;
        values[20] = enemy;
        values[38] = ally;
        PvpAwareness.Contact[] contacts =
        [
            default(PvpAwareness.Contact) with { Id = enemy, Job = 19, Enemy = true, LimitAgo = -1 },
            default(PvpAwareness.Contact) with { Id = ally, Job = 32, Enemy = false, LimitAgo = -1 },
        ];
        var now = 0L;
        string? Tick(int mine, int theirs, bool duplicate = false)
        {
            values[6] = mine;
            values[23] = theirs;
            values[7] = duplicate ? mine : 0;
            return probe.Sample(now += 250, self, mine * 100, 10000, values, contacts);
        }
        bool Unknown() => probe.Describe(enemy, now) == "未知";
        for (int i = 0; i < 10; ++i) Tick(100, 100);
        check(Unknown(), "A static full gauge cannot identify a CC HUD column");
        for (int i = 0; i < 10; ++i) Tick(10 + i * 3, 80 + i, true);
        check(Unknown(), "Two equally plausible UI columns stay unknown");
        probe.Invalidate();
        for (int i = 0; i < 5; ++i) Tick(40 + i * 3, 90 + i);
        for (int i = 0; i < 8; ++i) Tick(52, 95);
        check(Unknown(), "Repeated samples of one charge bucket cannot replace six independent changes");
        Tick(55, 99);
        var candidate = probe.Describe(enemy, now);
        check(candidate.Contains("99%") && candidate.Contains("未核实") && !candidate.Contains("可用"),
            "A unique provisional column reports a candidate only");
        check(probe.Describe(ally, now) == "未知" && probe.Describe(0, now) == "未知",
            "Teammates and invalid entities never receive an enemy estimate");
        check(probe.Describe(enemy, now + 750) == candidate && probe.Describe(enemy, now + 751) == "未知" &&
            probe.Describe(enemy, now - 1) == "未知", "Expire stale and out-of-order CC candidates");
        contacts[0] = contacts[0] with { LimitAgo = 0.10f };
        var observed = Tick(57, 1);
        check(observed != null && observed.Contains("99%") && observed.Contains("1%") && observed.Contains("未核实") &&
            !observed.Contains(enemy.ToString()) && !probe.Summary.Contains(self.ToString()) &&
            !probe.Summary.Contains(enemy.ToString()), "Anonymous candidate comparison around a limit action");
        check(Tick(58, 1) == null, "Deduplicate the same limit action");
        var snapshot = probe.Periodic(now, _ => "骑士");
        check(snapshot != null && snapshot.Contains("对手1 骑士") && !snapshot.Contains(enemy.ToString()) &&
            probe.Periodic(now + 250, _ => "骑士") == null && probe.Snapshot(now + 751, _ => "骑士") == "",
            "Sample snapshots are anonymous, rate limited, and expire promptly");
        contacts[0] = contacts[0] with { LimitAgo = -1 };
        values[43] = enemy;
        Tick(60, 2);
        check(Unknown(), "Duplicate enemy identifiers cannot identify a player row");
        values[43] = 0;
        Tick(62, 101);
        check(Unknown(), "Do not clamp invalid enemy charge to full");
        Tick(64, -1);
        check(Unknown(), "Reject negative UI sentinels");
        values[38] = 0;
        values[22] = ally;
        Tick(66, 4);
        check(Unknown(), "An inferred column cannot cross another known player");
        values[22] = 0;
        Tick(68, 5);
        check(!Unknown(), "A unique row can be sampled again");
        values[43] = self;
        Tick(70, 6);
        check(Unknown(), "Losing the unique self anchor invalidates previous readings");
        values[43] = 0;
        Tick(72, 7);
        check(Unknown(), "Calibrate again after anchor loss");
        for (int i = 0; i < 6; ++i) Tick(74 + i * 2, 10 + i);
        check(!Unknown(), "Recover after six independent samples");
        Tick(88, 100);
        contacts[0] = contacts[0] with { LimitAgo = 0.12f };
        check(Tick(90, 100) == null, "Allow the visible gauge to lag a limit action");
        contacts[0] = contacts[0] with { LimitAgo = 0.37f };
        check(Tick(92, 1)?.Contains("100% → 1%") == true, "Keep the last pre-use value until the HUD updates");
        string? Presence(bool dead, bool visible) =>
            probe.TrackPresence(now, visible ? contacts : [], _ => dead, _ => "骑士");
        check(Presence(false, true)?.Contains("候选约1%") == true && Presence(false, true) == null,
            "Presence diagnostics keep one anonymous slot per contact");
        check(Presence(false, false)?.Contains("离开观察") == true &&
            Presence(false, true)?.Contains("重新进入观察") == true, "Contact loss alone does not prove death");
        check(Presence(true, false)?.Contains("观察到倒地") == true && Presence(false, true)?.Contains("倒地后再次存活") == true,
            "Only a corroborated death can label a later return to life");
        probe.Sample(now, self, 9200, 10000, values, contacts, now - 1000);
        check(Unknown(), "Stale battle observations cannot identify a HUD row");
        probe.Sample(now += 250, self, 8500, 10000, new int[PvpGaugeProbe.SizeLimit + 1], contacts);
        check(Unknown(), "A malformed HUD cannot leave a stale reading behind");
        probe.Invalidate();
        check(Unknown() && new PvpGaugeProbe().Summary.Contains("未知"), "No evidence is unknown");
    }
}
