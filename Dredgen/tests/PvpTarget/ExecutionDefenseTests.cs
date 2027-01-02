using Policy = LocalToolkit.PvpExecutionDefense;
using Result = LocalToolkit.PvpExecutionDefense.Outcome;
using Signal = LocalToolkit.PvpExecutionDefense.Signal;

internal static class ExecutionDefenseTests
{
    internal static void Run(Action<bool, string> check)
    {
        const uint self = 100, source = 11, third = 12;
        const uint shot = 29415, first = 29515, chain = 29516;
        foreach (var action in new[] { shot, first, chain })
            check(Policy.ToSelf(self, source, action, self, self, 1) &&
                !Policy.ToSelf(self, source, action, self, third, 1) &&
                !Policy.ToSelf(self, source, action, self, self, 2) &&
                !Policy.ToSelf(self, source, action, 0, self, 1) &&
                !Policy.ToSelf(self, self, action, self, self, 1) &&
                !Policy.ToSelf(self, 0xE0000000, action, self, self, 1),
                $"只处理指向本人的单目标斩杀 {action}");
        check(Policy.ToSelf(self, source, shot, third, self, 1) &&
            !Policy.ToSelf(self, source, shot, source, self, 1) &&
            !Policy.ToSelf(self, source, first, third, self, 1) &&
            !Policy.ToSelf(self, source, chain, third, self, 1) &&
            !Policy.ToSelf(self, source, 29405, self, self, 1), "魔弹转移受击只认本人的效果槽");

        var metadata = Policy.Decode(shot, Result.Warning, 0x1B, 0x80, 29415);
        check(metadata == Result.Warning && Policy.Decode(first, Result.Warning, 0, 0, 0) == Result.Warning &&
            Policy.Decode(shot, metadata, 0x1B, 0, 29415) == Result.Other &&
            Policy.Decode(shot, metadata, 0x1B, 0x80, 29405) == Result.Other &&
            Policy.Decode(shot, metadata, 3, 0x80, 5000) == Result.Other,
            "忽略空槽和来源连段 1B，错配连段与来源伤害都不能触发预警");
        foreach (byte type in new byte[] { 3, 5, 6 })
            check(Policy.Decode(shot, metadata, type, 0, 0) == Result.Damage,
                $"受击数值为零也结束魔弹预警 {type}");
        foreach (byte type in new byte[] { 1, 2, 7 })
            check(Policy.Decode(chain, Result.Warning, type, 0, 0) == Result.Avoided,
                $"未命中、抵抗和免疫均结束追击预警 {type}");
        check(Policy.Decode(first, Result.Damage, 61, 0, 0) == Result.Execute &&
            Policy.Decode(chain, Result.Warning, 61, 0, 0) == Result.Execute &&
            Policy.Decode(first, Result.Execute, 3, 0, 500) == Result.Execute &&
            Policy.Decode(first, Result.Warning, 61, 0x80, 0) == Result.Other &&
            Policy.Decode(shot, Result.Warning, 61, 0, 0) == Result.Other,
            "效果 61 仅判定天诛目标处决，不虚构扣血");

        var ledger = new Policy();
        // 02:06:15.172 #1306 / 4683 -> 02:06:16.518 #0 / 4722.
        var spite = new Signal(1000, 66, shot, 1306, metadata);
        check(!ledger.Observe(spite with { Sequence = 0 }, out _) &&
            !ledger.Observe(spite with { Source = 0 }, out _) &&
            !ledger.Observe(spite with { Action = 29405 }, out _) &&
            ledger.Observe(spite, out _) && !ledger.Observe(spite with { At = 1800 }, out _),
            "首段必须有效并带序号，重复包不能刷新时限");
        check(ledger.Current(999, true, true) == default &&
            ledger.Current(2000, true, true) == spite && ledger.Current(2001, true, true) == default &&
            Policy.HealWindow(spite, 1820, 49400, 58500, 4500) &&
            !Policy.HealWindow(spite, 1821, 49400, 58500, 4500), "魔弹防御截止 1000 毫秒，自愈截止 820 毫秒");
        var hit = new Signal(2346, 66, shot, 0, Policy.Decode(shot, metadata, 3, 0, 28000), 28000);
        check(ledger.Observe(hit, out var shotTime) && shotTime == 1346 &&
            !ledger.Observe(hit, out _) && !ledger.Observe(spite with { At = 2350 }, out _) &&
            !Policy.HealWindow(hit, 2346, 55000, 58500, 4500), "魔弹 1346 毫秒后收到 28000 伤害项，无序号回执只收口一次");

        // 23:24:04.132 #569 / 5465 -> 23:24:05.521 #0 / 5487.
        var ninja = new Signal(3000, 9, first, 569, Result.Warning);
        check(ledger.Observe(ninja, out _) && Policy.HealWindow(ninja, 3000, 28260, 61500, 2000) &&
            ledger.Current(3820, false, true) == ninja && ledger.Current(3821, true, true) == default &&
            !ledger.Observe(ninja with { At = 3900, Result = Result.Damage, Sequence = 570 }, out _),
            "首发实际体力低于一半仍可自愈，错序号不能结算");
        var execute = new Signal(4389, 9, first, 0, Policy.Decode(first, Result.Warning, 61, 0, 0));
        check(ledger.Observe(execute, out var ninjaTime) && ninjaTime == 1389 && execute.Damage == 0 &&
            !Policy.HealWindow(execute, 4389, 37260, 61500, 2000),
            "天诛 1389 毫秒后收到处决项，观察到体力回升不证明处决被逆转");

        ledger.Reset();
        var follow = new Signal(1000, 12, chain, 8, Result.Warning);
        var other = new Signal(1350, 19, shot, 1306, Result.Warning);
        check(ledger.Observe(follow, out _) && ledger.Observe(other, out _) && ledger.Observe(spite, out _) &&
            ledger.Current(1400, true, true) == spite && ledger.Current(1400, false, true) == follow &&
            ledger.Current(1400, false, false) == default, "并发时魔弹优先，同类取最早，两个来源可使用相同序号");
        check(ledger.Observe(spite with { At = 1410, Result = Result.Avoided, Sequence = 0 }, out _) &&
            ledger.Current(1411, true, true) == other &&
            ledger.Observe(other with { At = 1420, Result = Result.Damage }, out _) &&
            ledger.Current(1421, true, true) == follow &&
            !ledger.Observe(follow with { At = 3501, Result = Result.Execute }, out _) &&
            ledger.Current(3501, true, true) == default, "独立结算，过期追击不跨时段匹配");
        ledger.Reset();
        check(ledger.Current(1450, true, true) == default && ledger.Observe(follow, out _),
            "重置释放旧场次与重复记录");

        static bool Active(bool auto = true, bool active = true, bool guard = true, bool heal = true,
            bool spite = true, bool ninja = true, bool preheal = true) =>
            Policy.CanRespond(auto, active, guard, heal, spite, ninja, preheal);
        check(Active() && !Active(auto: false) && !Active(active: false) && !Active(guard: false, heal: false) &&
            !Active(spite: false, ninja: false, preheal: false) && !Active(heal: false, spite: false) &&
            Active(heal: false, ninja: false, preheal: false) && Active(guard: false, ninja: false, preheal: false) &&
            Active(guard: false, spite: false, ninja: false) && Active(guard: false, spite: false, preheal: false),
            "仅正式自动循环，按两个技能开关和三个独立选项判断");
        check(!Policy.HealWindow(follow, 999, 1, 61500, 2000) &&
            !Policy.HealWindow(follow, 1100, 1, 61500, 1999) && !Policy.HealWindow(follow, 1100, 0, 61500, 2000) &&
            !Policy.HealWindow(follow, 1100, 61500, 61500, 2000) &&
            !Policy.HealWindow(default, 50, 1, 61500, 2000), "点名自愈要求缺血、存活、足够 MP 和有效时间");

        static bool Lock(bool enemy = true, bool aimed = true, bool spent = false, bool chainReady = false,
            float edge = 20) => Policy.CredibleLock(enemy, aimed, spent, chainReady, edge, []);
        check(Lock() && !Lock(enemy: false) && !Lock(aimed: false) && !Lock(spent: true) &&
            Lock(spent: true, chainReady: true) && !Lock(edge: -1) && !Lock(edge: float.NaN) &&
            !Lock(edge: 20.01f), "只认 20 米内真实敌人锁定，近期交过天诛须有追击预备");
        foreach (uint status in new uint[] { 3054, 3673, 1343, 3024, 1345 })
            check(!Policy.CredibleLock(true, true, false, true, 5, [status]),
                $"忍者防御或无法突进时不预支自愈 {status}");
        static bool Pre(uint hp, int shield = 0, long pending = 0, uint mp = 2000, bool chainReady = false) =>
            Policy.Preheal(hp, 60000, shield, pending, mp, chainReady);
        check(Pre(36000) && !Pre(36001) && Pre(42000, chainReady: true) && !Pre(42001, chainReady: true) &&
            !Pre(42000) && !Pre(36000, mp: 1999) && !Pre(60000, pending: 40000) && !Pre(0),
            "预计体力 60% 或追击预备 70% 含等号，满血、死亡和缺蓝不触发");
        check(Pre(29999, 100) && Pre(42000, 10, 12000) && !Pre(42000, 10, 11999) &&
            !Pre(42000, 20, 12000) && !Pre(42000, 0, -500) && !Pre(30000, -1) && !Pre(30000, 101),
            "护盾只抵扣待结算伤害，不能抬升处决线实际体力");
    }
}
