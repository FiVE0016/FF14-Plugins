using LocalToolkit;
using static LocalToolkit.PvpProtectionLog;

internal static class Receipts37Tests
{
    internal static void Run(Action<bool, string> check)
    {
        const uint foe = 12345678, side = 12345679, scatter = 29404;
        static PvpProtectionLog Track(uint id, bool confirm = true)
        {
            var log = new PvpProtectionLog();
            log.Track(1000, id, 4393, foe, false, 37, State.None, "");
            if (confirm) log.Receive(new(1086, id, 4393));
            return log;
        }

        // CN 1116 #4393. The first packet only confirmed the request. In
        // event 16D6 a separate victim took 6000. Test both slot orders.
        var main = new Effect(2070, scatter, 0, Target: foe, Damage: 10000, Global: 0x16D6, Primary: foe);
        var splash = main with { Target = side, Damage = 6000 };
        foreach (var reversed in new[] { true, false })
        {
            var log = Track(scatter);
            log.Receive(reversed ? splash : main);
            log.Receive(reversed ? main : splash);
            log.Receive(main with { Damage = 5000, Global = 0x16D7 });
            var row = log.Close(2300, false)!;
            check(row is { Damage: 10000, OutcomeEvent: 0x16D6, Inferred: true, Confirmed: 1086, OutcomeAt: 2070 } &&
                log.Summary().Contains("未见匹配伤害项 0"), "霰弹枪主目标首包只取一次，与副目标顺序无关");
            var text = row.Describe("霰弹枪", "绝枪战士", "");
            check(text.Contains("请求序号 4393") && text.Contains("效果事件 16D6") && text.Contains("无序号推定") &&
                !text.Contains(foe.ToString()) && !log.LogDetail(row, 2400) && log.LogDetail(row, 2400, true),
                "主目标明细用事件与请求序号核对，正伤害只在诊断开启时追加");
        }

        // A single-target Scattergun can put two damage entries in ONE
        // slot. The receiver has already summed the entries for that slot.
        var single = Track(scatter);
        single.Receive(main with { Damage = 20000 });
        check(single.Close(2300, false) is { Damage: 20000 }, "霰弹枪单体双段只记该目标本包合计");
        foreach (var id in new uint[] { scatter, 41509, 43248, 41458 })
        {
            var log = Track(id);
            var hit = main with { Action = id };
            log.Receive(hit with { Primary = side });
            log.Receive(hit with { Primary = 0 });
            log.Receive(hit with { Global = 0 });
            log.Receive(hit with { Source = side });
            log.Receive(hit with { Target = side, Primary = side });
            log.Receive(hit with { At = 4600 });
            check(log.Pending.Single().Damage == null && !CanInferFirstHit(id) &&
                PvpExecution.Estimate(id, [], 0) == 0, $"回执 {id} 排除错配、来源不符、超时和处决资格");
            log.Receive(hit with { At = 4800, Sequence = 4393, Damage = 0 });
            check(log.Pending.Single() is { Damage: 0, Inferred: false }, $"编号明确的零伤害独立保留 {id}");
            var positive = Track(id);
            positive.Receive(hit);
            check(positive.Pending.Single() is { Damage: 10000, Inferred: true }, $"验证主目标后按实际伤害项推定 {id}");
        }

        var unconfirmed = Track(scatter, false);
        unconfirmed.Receive(main);
        check(unconfirmed.Pending.Single() is { Confirmed: 0, Damage: null }, "后续包不能伪造确认");
        var duplicate = Track(scatter);
        duplicate.Track(1300, scatter, 4394, foe, true, 37, State.None, "");
        duplicate.Receive(new(1400, scatter, 4394));
        duplicate.Receive(main);
        check(duplicate.Pending.All(r => r.Damage == null), "同招同目标多个候选不得归属");
        foreach (var id in new uint[] { 29409, 29412, 29413, 41470, 29549, 29673, 29130, 29422, 41464 })
            check(!CanMatchReceipt(id, foe, foe), $"主目标相同也不能推定宠物、引爆或持续多次攻击 {id}");
    }
}
