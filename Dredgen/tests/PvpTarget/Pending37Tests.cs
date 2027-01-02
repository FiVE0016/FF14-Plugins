using LocalToolkit;
using Signal = LocalToolkit.PvpArrivalPolicy.Signal;

internal static class Pending37Tests
{
    internal static void Run(Action<bool, string> check)
    {
        const uint target = 6, zone = 1116;
        const long now = 2000;
        check(PvpArrivalPolicy.Primary(2, 1, target, target, 1, 1332) &&
            !PvpArrivalPolicy.Primary(2, 1, target, 5, 1, 1332) &&
            !PvpArrivalPolicy.Primary(2, 1, target, target, 2, 1332) &&
            !PvpArrivalPolicy.Primary(2, 1, target, target, 1, 0) &&
            !PvpArrivalPolicy.Primary(1, 1, target, target, 1, 1332) &&
            !PvpArrivalPolicy.Primary(2, 1, 1, 1, 1, 1332),
            "友方待结算只取其他施放者的有编号单一主目标，不猜范围副目标");
        check(!PvpArrivalPolicy.Settles(true, 29495, 0, 0, 0) &&
            !PvpArrivalPolicy.Settles(true, 29393, 0x1B, 0x80, 29393) &&
            PvpArrivalPolicy.Settles(true, 29392, 0x1B, 0x80, 0) &&
            PvpArrivalPolicy.Settles(true, 29393, 3, 0, 0) &&
            PvpArrivalPolicy.Settles(true, 29393, 1, 0, 0) &&
            PvpArrivalPolicy.Settles(true, 29393, 7, 0, 0),
            "天龙点睛空首包、绝峰箭来源连击与零伤害、未命中、免疫的实际结算分开");
        // BMR 00:52:04.782 #4129. Only what was visible before the request.
        var history = new PvpFinisherPolicy();
        history.Sample(1180, 61500, 61500);
        history.Sample(1273, 57689, 61500);
        history.Sample(1392, 54570, 61500);
        history.Sample(1700, 54570, 61500);
        history.Sample(1955, 37245, 61500);
        var ledger = history.Arrival = new PvpArrivalPolicy();
        var eye = new Signal(1511, 2, target, 29495, 1332, false);
        var necro = new Signal(1511, 5, target, 41483, 319, false);
        var arrow = new Signal(1837, 3, target, 29393, 291, false);
        ledger.Observe(eye);
        ledger.Observe(necro);
        ledger.Observe(arrow);
        ledger.Observe(arrow with { At = 1900 });
        var risk = ledger.Assess(now, target, 37245, 61500, 0, 1500, [], zone, history.RecentLoss(now));
        check(history.RecentLoss(now) == 24255 && risk is { Sources: 3, Estimated: 18900,
            LastMs: 937, Strong: true, Focus: true }, "#4129 三名友方动作已确认、近期快速净掉血，暂缓魔弹");
        check(history.Sources(now) == 0 && !ledger.Assess(now, target, 37245, 61500, 0, 1500, [], zone, 0).Strong,
            "已确认未结算不计作伤害来源，不从现有血量二次扣除");
        check(!ledger.Assess(now, target, 37245, 61500, 10, 1500, [], zone, 24255).Strong &&
            !ledger.Assess(now, target, 37245, 61500, 0, 800, [], zone, 24255).Strong &&
            !ledger.Assess(now, target, 37245, 61500, 0, 1500, [3119], zone, 24255).Strong &&
            !ledger.Assess(now, target, 37245, 61500, 0, 1500, [3054], zone, 24255).Strong &&
            !ledger.Assess(now, target, 37245, 61500, 0, 1500, [], 431, 24255).Strong &&
            !ledger.Assess(now, 7, 37245, 61500, 0, 1500, [], zone, 24255).Strong,
            "考虑护盾、防御、结界、战场和目标，快速攻击无新等待");
        history.Sample(2001, 53245, 61500);
        check(history.RecentLoss(2001) == 8255, "治疗抵消近期掉血");
        ledger.Observe(necro with { At = 2014, Sequence = 0, Settled = true });
        ledger.Observe(necro with { At = 2016 });
        ledger.Observe(eye with { At = 2025, Sequence = 0, Settled = true });
        check(ledger.Assess(2030, target, 31470, 61500, 0, 1500, [], zone, 25000) is
            { Sources: 1, Estimated: 7200, Strong: false }, "落地即移除，重复确认不能复活已结算项");
        ledger.Observe(arrow with { At = 2040, Settled = true });
        check(!ledger.HasPending(2040), "含零伤害、未命中、免疫的目标效果都应清除待结算");
        var shots = new PvpArrivalPolicy();
        shots.Observe(new(now, 3, target, 29415, 0, false));
        shots.Observe(new(now, 4, target, 29711, 345, false));
        shots.Observe(new(now, 4, target, 29055, 346, false));
        shots.Observe(new(now, 8, target, uint.MaxValue, 22, false));
        check(!shots.HasPending(now), "空序号、治疗和未知技能不参与预测");
        shots.Observe(new(now, 3, target, 29415, 55, false));
        shots.Observe(new(now, 3, target, 29405, 56, false));
        check(shots.Assess(2300, target, 12000, 61500, 0, 1500, [], zone, 0) is
            { Sources: 1, Estimated: 36000, Strong: true }, "同一人多招只取最强一笔");
        check(!shots.HasPending(3700) && !shots.HasPending(1999) &&
            !shots.Assess(2100, target, 12000, 61500, 0, 1100, [], zone, 0).Strong,
            "未来信号、过期、晚于自身的魔弹不得挡住攻击");
        history.Sample(2050, 0, 61500);
        check(history.Arrival == null && history.RecentLoss(2050) == 0, "死亡后清空同一目标的近期历史");
        var later = new PvpArrivalPolicy();
        later.Observe(new(now + 65, 7, 61, 29405, 2681, false));
        check(!later.Assess(now, 61, 9850, 64500, 0, 1500, [], 431, 36602).Strong,
            "#3950 请求后 65 毫秒才确认的友方钻头不可提前借用");
        var landed = new PvpArrivalPolicy();
        landed.Observe(new(now - 207, 5, target, 29668, 390, false));
        check(!landed.Assess(now, target, 34591, 61500, 0, 1500, [], zone, 0).Strong,
            "#4209 仅见一人的深红强袭，不阻止能击倒目标的魔弹");
    }
}
