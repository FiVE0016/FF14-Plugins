using LocalToolkit;

internal static class MountTests
{
    internal static void Run(Action<bool, string> check)
    {
        foreach (var flag in Enumerable.Range(0, 32))
            check(PvpMountWindow.Enabled((flag & 1) != 0, (flag & 2) != 0, (flag & 4) != 0,
                (flag & 8) != 0, (flag & 16) != 0) == (flag == 15),
                $"any rideable PvP map / active match / both switches {flag}");

        RideProtectionTests.Run(check);
        var origin = new System.Numerics.Vector3(100, 30, -100);
        check(PvpMountWindow.InsideRadius(origin, new(100, 30, -100), 1), "overlapping enemy");
        check(PvpMountWindow.InsideRadius(origin, new(0.01f, 30, -100), 100), "enemy beyond the 50y combat scan");
        check(PvpMountWindow.InsideRadius(origin, new(200, 30, -100), 100), "exactly 100y");
        check(PvpMountWindow.InsideRadius(origin, new(119.5f, 400, -100), 19.5f) &&
            !PvpMountWindow.InsideRadius(origin, new(119.51f, 400, -100), 19.5f), "fractional native zoom boundary");
        check(PvpMountWindow.InsideRadius(origin, new(40, -55, -180), 100), "horizontal 60/80 boundary on different floors");
        check(!PvpMountWindow.InsideRadius(origin, new(200.01f, 30, -100), 100), "just outside the radius");
        check(!PvpMountWindow.InsideRadius(origin, new(180, 30, -180), 100), "radial rather than square check");
        foreach (var radius in new[] { 1, 15, 25, 60, 100, 280, 1000 })
            check(PvpMountWindow.InsideRadius(origin, new(100 + radius, 600, -100), radius) &&
                !PvpMountWindow.InsideRadius(origin, new(100.01f + radius, 30, -100), radius),
                $"mount radius {radius} has an inclusive horizontal boundary without a 100 m cap");
        var threats = new PvpMatchDiagnostics();
        threats.Mount.HoldForEnemy(175);
        check(threats.HasChecks && threats.Mount.Attempts == 0 && !threats.Mount.Pending &&
            threats.RotationText().Contains("175 米内有敌人，跳过 1 次检查"), "enemy hold is not a mount request");
        threats.Mount.HoldForEnemy(38);
        check(threats.RotationText().Contains("跳过 2 次检查（最近一次 38 米）"),
            "changes mid-match do not mislabel past holds with the new radius");
        check(threats.Mount.CanRequest(100, false), "no extra delay once the enemy leaves");
        var mixed = new PvpMatchDiagnostics();
        var holds = mixed.Mount;
        holds.HoldForResource(19.5f);
        check(mixed.HasChecks && holds.ResourceHolds == 1 && holds.EnemyHolds == 0 &&
            mixed.RotationText().Contains($"{19.5f:0.#} 米内有可攻击资源，跳过 1 次检查"),
            "resource alone reports an inclusive radius hold");
        holds.HoldForEnemy(75);
        holds.HoldForResource(80);
        var summary = mixed.RotationText();
        check(summary.Contains("75 米内有敌人，跳过 1 次检查") &&
            summary.Contains("因附近有可攻击资源跳过 2 次检查（最近一次 80 米）"),
            "resource range changes do not relabel or increment enemy holds");
        holds.HoldForEnemy(110);
        check(holds.EnemyHolds == 2 && holds.ResourceHolds == 2 &&
            holds.Summary.Contains("因附近有敌人跳过 2 次检查（最近一次 110 米）") &&
            holds.Summary.Contains("因附近有可攻击资源跳过 2 次检查（最近一次 80 米）"),
            "independent last radii and counts when both reasons change");
        check(holds.Attempts == 0 && holds.Unconfirmed == 0 && !holds.Pending && holds.CanRequest(1, false),
            "resource and enemy checks neither submit nor delay the first clear opportunity");
        var diag = new PvpMatchDiagnostics();
        var w = diag.Mount;
        check(w.Summary == "" && !w.ProtectOpening(100), "no spurious protection on entry");
        check(!w.CanRequest(100, true), "busy");
        check(w.CanRequest(100, false), "movement is not required to ride");
        var active = new PvpMountWindow();
        active.Attacked(100);
        check(!active.CanRequest(1599, false) && active.CanRequest(1600, false),
            "brief loss of an attack target does not trigger a remount");
        active.Observe(1700, false, 50000);
        active.Observe(1800, false, 49000);
        active.Observe(1900, false, 50000);
        check(!active.CanRequest(3299, false) && active.CanRequest(3300, false),
            "recent HP loss delays mounting even if no attacker is visible");
        w.Submitted(100, true);
        check(diag.HasChecks, "rides alone are reportable");
        check(w.Pending && w.Attempts == 1 && w.Unconfirmed == 1 && w.Confirmed == 0, "not confirmed on submission");
        foreach (var t in new long[] { 190, 1100, 1600, 1700 })
        {
            w.Observe(t, false);
            check(!w.CanRequest(t, false), "no duplicate requests during mount cast or acknowledgement gap");
        }
        w.Observe(1840, true);
        w.Observe(2200, true);
        check(w.Confirmed == 1 && !w.Pending && !w.CanRequest(2200, false), "one confirmation at 1.74 seconds");
        w.Observe(3100, false);
        check(w.ProtectOpening(3100) && w.ProtectOpening(4099) && !w.ProtectOpening(4100),
            "leave the first second after dismount for attacks instead of Sprint");
        check(!w.CanRequest(6099, false) && w.CanRequest(6100, false), "dismount grace ends at 3s");
        w.Submitted(6100, false);
        check(!w.Pending && w.Rejected == 1 && !w.CanRequest(9099, false), "local rejection backoff");
        w.Observe(9100, true);
        w.Observe(9200, false);
        check(w.Confirmed == 1 && !w.CanRequest(12199, false), "manual rides only start grace");
        w.Submitted(12200, true);
        w.Observe(14700, false);
        check(!w.Pending && !w.CanRequest(17699, false) && w.CanRequest(17700, false),
            "missing acknowledgement times out and backs off");
        w.Observe(18000, true);
        check(w.Attempts == 3 && w.Confirmed == 1 && w.Rejected == 1 && w.Unconfirmed == 1 &&
            diag.RotationText().Contains("尝试 3　确认上坐骑 1　本地拒绝 1　未确认 1"), "late rides are not attributed");
        diag.SampleGauge(100, 3000, 3000);
        diag.SampleGauge(200, 3000, 3000, true);
        diag.SampleGauge(500, 3000, 3000, true);
        diag.SampleGauge(1200, 3000, 3000);
        diag.SampleGauge(1500, 0, 3000);
        check(diag.FullMs == 1400 && diag.MountedFullMs == 1000 && diag.GaugeText.Contains("其中骑乘"),
            "mounted time is a subset of full gauge time");
        check(new PvpMatchDiagnostics().Mount.Attempts == 0, "fresh match");
    }
}
