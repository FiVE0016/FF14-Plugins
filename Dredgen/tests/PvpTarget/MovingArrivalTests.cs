using LocalToolkit;
using System.Numerics;
using Rank = LocalToolkit.PvpTargetPolicy.Rank;
using Verdict = LocalToolkit.PvpMovingSight.Verdict;

internal static class MovingArrivalTests
{
    internal static void Run(Action<bool, string> check)
    {
        Trajectories(check);
        Forecasts(check);
        Arrival(check);
    }

    private static void Trajectories(Action<bool, string> check)
    {
        // 2026-12-27, three CC replays. Only pre-request displacement goes
        // into the predictor. The next 120 ms is the held-out outcome. These
        // files do not contain collision results, so never infer a blocked ray.
        (int Seq, float X, float Z, float TX, float TZ, float AX, float AZ, float BX, float BZ)[] traces =
        [
            (1895, 0.615f, -0.051f, -1.618f, -0.455f, 0.759f, -0.113f, -1.814f, -0.510f),
            (1896, 0.675f, -0.101f, -0.722f, -0.038f, 0.757f, -0.114f, -0.422f, -0.172f),
            (1909, 0.788f, -0.367f, 0.811f, -0.339f, 0.884f, -0.390f, 0.900f, -0.377f),
            (1914, 0.055f, -1.389f, 1.122f, 0.354f, 0.302f, -1.440f, 0.763f, 0.355f),
            (1950, -0.201f, 0.568f, -0.657f, 2.006f, -0.320f, 1.086f, -0.771f, 1.894f),
            (1951, -0.270f, 1.338f, -0.900f, -0.292f, -0.243f, 1.518f, -1.013f, -0.330f),
            (2223, 0.000f, 0.000f, 0.979f, -0.051f, 0.000f, 0.000f, 2.218f, -0.499f),
        ];
        float oldFrom = 0, newFrom = 0, oldTo = 0, newTo = 0;
        foreach (var r in traces)
        {
            var s = new PvpMovingSight();
            var target = new Vector3(20, 0, 0);
            s.Sample(880, 1, new(-r.X, 0, -r.Z));
            s.Sample(880, 2, target - new Vector3(r.TX, 0, r.TZ));
            s.Sample(1000, 1, default);
            s.Sample(1000, 2, target);
            Vector3 a = default, b = default;
            var pred = s.Check(1000, 1, 2, default, target, true, (p, q) => { a = p; b = q - target; return false; });
            check(pred.Result == Verdict.Clear && Math.Max(pred.SelfShift, pred.TargetShift) <= 1.501f,
                "可见时不能因移动拦截 " + r.Seq);
            var actualFrom = new Vector3(r.AX, 0, r.AZ);
            var actualTo = new Vector3(r.BX, 0, r.BZ);
            oldFrom += actualFrom.Length();
            newFrom += (a - actualFrom).Length();
            oldTo += actualTo.Length();
            newTo += (b - actualTo).Length();
        }
        check(newFrom < oldFrom && newTo < oldTo && newFrom / 7 < .20f && newTo / 7 < .46f,
            "七次视线拒绝的双端位置预测误差");
    }

    private static void Forecasts(Action<bool, string> check)
    {
        var s = new PvpMovingSight();
        var p = new Vector3(20, 0, 0);
        s.Sample(100, 1, default);
        s.Sample(100, 2, p);
        var hits = 0;
        bool Block(Vector3 a, Vector3 b) { ++hits; return true; }
        check(s.Check(100, 1, 2, default, p, true, Block).Result == Verdict.Unknown && hits == 0,
            "采样不足不预测");
        check(s.Check(200, 1, 2, default, p, true, Block).Result == Verdict.Still && hits == 0,
            "静止时跳过额外射线");
        var forecast = s.Check(220, 1, 2, default, p + Vector3.UnitZ, false, Block);
        check(forecast.Result == Verdict.Closing && hits == 2, "本人已停而目标仍在移动");
        check(s.Check(230, 1, 2, default, p + Vector3.UnitZ, true, Block) == forecast && hits == 2,
            "同帧候选和提交共用预测");
        check(!s.Defer(220, 2, 29391, forecast) && !s.Defer(220, 2, 29402, forecast),
            "移动射击不得因预测被暂缓");
        check(s.Defer(220, 2, 41431, forecast) && s.Defer(280, 2, 41431, forecast) &&
            !s.Defer(315, 2, 41431, forecast) && !s.Defer(510, 2, 41431, forecast),
            "预测等待不逐帧续期");
        check(s.Defer(330, 3, 41431, forecast) && s.Defer(330, 2, 41468, forecast),
            "暂缓按技能和目标隔离");
        var edge = s.Check(226, 1, 2, default, p + Vector3.UnitX, true, (_, to) => to.X > 21.8f);
        check(edge.Result == Verdict.Edge && !s.Defer(230, 2, 29062, edge), "仅远端受挡不延后");
        check(s.Check(240, 1, 2, default, p + 10 * Vector3.UnitZ, true, Block).Result == Verdict.Unknown,
            "异常跃迁不预测");
        check(s.Check(450, 1, 2, default, p, true, Block).Result == Verdict.Unknown, "过期轨迹失效");
        s.Clear();
        check(s.Check(500, 1, 2, default, p, true, Block).Result == Verdict.Unknown, "切图清空");
    }

    private static void Arrival(Action<bool, string> check)
    {
        check(PvpArrivalPolicy.Delay(41429, 0, 0) == 1200 && PvpArrivalPolicy.Delay(41429, 1281, 0) == 1281 &&
            PvpOffensePolicy.Delay(41429, 0, 0) == 800, "关闭新增预测保留原有冷启动延迟");
        var p = new PvpArrivalPolicy();
        p.Observe(new(501, 1, 4, 41495, 220, false));
        p.Observe(new(883, 2, 4, 29515, 623, false));
        p.Observe(new(883, 3, 4, 29421, 295, false));
        p.Observe(new(883, 3, 4, 29421, 295, false));
        check(p.AtRisk(1000, 4, 23635, 61500, 0, 1281, out var n, out var execute) &&
            n == 3 && execute, "葬送剑 2034 出手前的三名待结算来源");
        check(!p.AtRisk(1000, 4, 23635, 61500, 0, 760, out _, out _) &&
            !p.AtRisk(1000, 3, 23635, 61500, 0, 1281, out _, out _), "快招和其他目标不受影响");
        check(!p.AtRisk(1000, 4, 30750, 61500, 0, 1281, out _, out _), "正好一半体力不按处决计算");
        check(!p.AtRisk(3000, 4, 1000, 61500, 0, 1281, out _, out _), "缺少后续回执也会过期");
        p.Observe(new(1020, 2, 4, 29515, 0, true));
        check(p.AtRisk(1025, 4, 23635, 61500, 0, 1281, out n, out execute) && n == 2 && !execute,
            "处决有结果后只剩普通攻击");
        check(!p.AtRisk(1025, 4, 23635, 61500, 10, 1281, out _, out _), "普通攻击考虑护盾");
        p.Observe(new(1030, 1, 4, 41495, 0, true));
        p.Observe(new(1031, 3, 4, 41492, 334, false));
        check(!p.AtRisk(1040, 4, 23635, 61500, 0, 1281, out n, out _) && n == 1, "同一来源多招只计一次");
        var good = new PvpArrivalPolicy();
        good.Observe(new(950, 1, 4, 29421, 490, false));
        check(!good.AtRisk(1000, 4, 25837, 61500, 0, 1281, out n, out _) && n == 1,
            "葬送剑 2090 只有一招待结算，不能因为此前三人输出而跳过");
        good.Observe(new(1713, 2, 4, 29515, 644, false));
        check(!good.AtRisk(1000, 4, 25837, 61500, 0, 1281, out _, out _), "事后动作不得用于出手判断");
        check(!PvpArrivalPolicy.Tracks(29711) && !PvpArrivalPolicy.Tracks(29055), "自愈和圣灵药不作为伤害");
        check(PvpArrivalPolicy.PreferHoly(10, 1281, 735) && !PvpArrivalPolicy.PreferHoly(3.4f, 1281, 735) &&
            !PvpArrivalPolicy.PreferHoly(5, 1020, 850), "预备充足且能明显早到才优先试用圣灵");
        var normal = new Rank(45000, false, 3, 1);
        var late = new Rank(15000, false, 2, 2, Focus: 3, Lethal: true, Late: true);
        var cover = late with { Late = false, CoverRisk = true };
        foreach (var risk in new[] { late, cover })
            check(normal.BetterThan(risk, true) && !risk.BetterThan(normal, true) &&
                risk.BetterThan(default, true) && (risk with { Current = true }).BetterThan(normal, true) &&
                (risk with { Elixir = true }).BetterThan(normal, true) &&
                (normal with { Current = true }).BetterThan(risk with { Elixir = true }, true),
                "同级目标优先安全选项，保留手选、圣灵药与唯一候选");
    }
}
