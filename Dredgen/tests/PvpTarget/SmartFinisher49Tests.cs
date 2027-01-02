using LocalToolkit;
using Risk = LocalToolkit.PvpFinisherPolicy.Risk;
using Limit = LocalToolkit.PvpLimitSafety.Reason;

internal static class SmartFinisher49Tests
{
    internal static void Run(Action<bool, string> check)
    {
        const int delay = 1500;
        var hp = new PvpFinisherPolicy();
        // BMR 03:48:14.854. A single large loss, two actual sources.
        hp.Sample(600, 42540, 52500, 0);
        hp.ObservePressure(650, 10);
        hp.ObservePressure(790, 11);
        hp.Sample(850, 5040, 52500, 0);
        hp.Sample(1108, 5040, 52500, 0);
        check(!hp.LikelyGone(1108, delay, 0, out _) &&
              hp.ShortRisk(1108, 0, delay, true, default) == Risk.LowAndFalling,
            "大型战场的少量残血仍在被多方攻击，无需等到第二波掉血");
        check(hp.ShortRisk(1108, 0, delay, false, default) == Risk.Clear &&
              hp.ShortRisk(1108, 0, 750, true, default) == Risk.Clear &&
              hp.ShortRisk(1108, 30, delay, true, default) == Risk.Clear,
            "不沿用到水晶冲突、快速技能、已有足量护盾的目标");
        hp.Sample(1400, 5040, 52500, 0);
        hp.Sample(1700, 5040, 52500, 0);
        check(hp.ShortRisk(1700, 0, delay, true, default) == Risk.Clear, "短时风险及时释放");

        hp.Sample(3000, 22000, 58500, 0);
        for (uint i = 1; i <= 4; i++) hp.ObservePressure(3000, 1);
        check(hp.Sources(3000) == 1 && hp.ShortRisk(3000, 0, delay, true, default) == Risk.Clear,
            "同一来源重复回执不计为多人");
        for (uint i = 2; i <= 4; i++) hp.ObservePressure(3000, i);
        check(hp.ShortRisk(3000, 0, delay, true, default) == Risk.Crossfire &&
              hp.ShortRisk(3000, 20, delay, true, default) == Risk.Clear,
            "大范围集火与当前体力、护盾共同判断");
        hp.Sample(3500, 22000, 58500, 0);
        hp.ObservePressure(3450, 2);
        hp.ObservePressure(3490, 3);
        hp.Sample(3540, 22000, 58500, 0);
        var watch = hp.ShortRisk(3540, 0, delay, true, default);
        check(watch == Risk.Watch && !PvpFinisherPolicy.DelaySpender(watch) &&
              PvpFinisherPolicy.DelaySpender(Risk.Crossfire), "四个来源中只有两人仍在攻击时保留唯一目标");
        hp.Sample(3999, 22000, 58500, 0);
        hp.Sample(4400, 22000, 58500, 0);
        check(hp.Sources(4400) == 4 && hp.ShortRisk(4400, 0, delay, true, default) == Risk.Clear,
            "旧集火不能只凭人数暂缓极限技");
        hp.Sample(4401, 15000, 58500, 0);
        var pending = new PvpArrivalPolicy.Forecast(1, 13500, 450, false, false);
        check(hp.ShortRisk(4401, 0, delay, true, pending) == Risk.InFlight &&
              hp.ShortRisk(4401, 0, delay, true, pending with { Estimated = 7500 }) == Risk.Clear &&
              hp.ShortRisk(4401, 10, delay, true, pending) == Risk.Clear,
            "待结算只作为独立证据，不重复叠加近期已扣血或忽略当前护盾");
        hp.Sample(4450, 0, 58500, 0);
        hp.Sample(4490, 15000, 58500, 0);
        check(hp.Sources(4490) == 0 && hp.ShortRisk(4490, 0, delay, true, pending) == Risk.Clear,
            "阵亡复活不保留短时集火");

        hp.Sample(5000, 33000, 60000, 0);
        check(hp.RecoveryRisk(5000, delay, 5500, 33000, 40000) &&
              !hp.RecoveryRisk(5000, delay, 1000, 33000, 40000) &&
              !hp.RecoveryRisk(5000, 700, 5500, 33000, 40000),
            "有余量自愈时只标记长延迟的临界斩杀");
        hp.Sample(5100, 33000, 60000, 8);
        check(hp.RecoveryRisk(5100, delay, 0, 37800, 40000), "获盾后余量小需重新比较");
        hp.Sample(5500, 33000, 60000, 8);
        hp.Sample(5601, 33000, 60000, 8);
        check(!hp.RecoveryRisk(5601, delay, 0, 37800, 40000), "持续同一护盾不当作重复获盾");
        hp.Sample(5700, 0, 60000, 0);
        hp.Sample(5800, 33000, 60000, 8);
        check(!hp.RecoveryRisk(5800, delay, 0, 37800, 40000), "复活不保留护盾风险");

        var safety = new PvpLimitSafety();
        safety.Sample(100, 60000, 60000);
        safety.Sample(450, 36000, 60000);
        check(safety.Assess(450, 36000, 60000, 0, 0, delay, 3, 4, false) == Limit.Clear &&
              safety.Assess(450, 36000, 60000, 0, 0, delay, 3, 4, false, true) == Limit.Collapse,
            "本人在半血以上仍可能被急速集火提前击倒，旧策略可独立恢复");
        check(safety.Assess(450, 36000, 60000, 0, 0, delay, 0, 4, false, true) == Limit.Clear &&
              safety.Assess(450, 36000, 60000, 20, 0, delay, 3, 4, false, true) == Limit.Clear &&
              safety.Assess(450, 36000, 60000, 0, 0, 700, 3, 4, false, true) == Limit.Clear,
            "只有锁定、护盾充足、快速结算时保留出手机会");
    }
}
