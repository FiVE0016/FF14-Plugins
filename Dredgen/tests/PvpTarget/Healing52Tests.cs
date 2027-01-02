using System.Numerics;
using LocalToolkit;
using Whm = LocalToolkit.PvpWhiteMagePolicy;

internal static class Healing52Tests
{
    internal static void Run(Action<bool, string> check)
    {
        var cast = new PvpWhiteMageCast();
        cast.Sample(100, 1, 1033, Vector3.Zero, true);
        bool Instant(bool proc) => PvpCastSafety.Instant(Whm.Cure, 0, proc, false);
        check(!cast.Ready(Whm.Cure, 100, false, true, Instant(false)) &&
            cast.Ready(Whm.Cure, 100, false, true, Instant(true)), "救疗只信真实瞬发，单独调整到零不能放行");
        check(cast.Ready(Whm.CureArea, 100, false, true, false) &&
            PvpCastSafety.Mobile(29391) && PvpCastSafety.Mobile(29402), "愈疗、强劲射击与蓄力冲击保留移动使用");

        // 火山之心 18:19:19.835 请求，19.930 确认，20.461 自愈，20.541 观察到愈疗。
        var t = new PvpHealingTiming();
        var s = new PvpFocusDefense.Sample(46152, 55500, 2000, 0, 0, 5670, 421, 1, 1, true, false, false, false);
        t.Submit(19835, Whm.CureArea, 495, 13, 1);
        t.Reply(19930, Whm.CureArea, 333, 0, false);
        check(!t.Reserve(20461, s, false), "别人的序号及未确认的愈疗均不占用自愈窗口");
        t.Reply(19930, Whm.CureArea, 495, 0, false);
        check(t.Reserve(20461, s, false) && t.InRange(new(-36.5f, 0, -5.9f), new(-39.6f, 0, -5.2f), 10),
            "回放 #495，愈疗覆盖本人，先保留最后一次自愈");
        check(!t.InRange(Vector3.Zero, new(9.8f, 0, 0), 10) &&
              !t.InRange(Vector3.Zero, new(0, 11, 0), 10), "覆盖边缘和高差超界不保留");
        check(!t.Reserve(20461, s with { Hp = 19744 }, false) && !t.Reserve(20461, s with { Pending = 42000 }, false) &&
              !t.Reserve(20461, s with { Attackers = 2 }, false) && !t.Reserve(20461, s with { Fresh = false }, false) &&
              !t.Reserve(20461, s with { Mp = 4000 }, false) && !t.Reserve(20461, s, true),
            "残血、威胁、过期快照、多余魔力与集火正常自愈");
        t.Reply(20541, Whm.CureArea, 0, 0, true);
        check(t.Reserve(20541, s, false) && !t.Reserve(20672, s, false), "治疗回执后只短暂等候血量同步");
        t.Submit(100, Whm.CureArea, 6, 13, 1);
        t.Reply(180, Whm.CureArea, 6, 0, false);
        check(!t.Reserve(961, s, false), "无效果超时释放");
        t.Reply(800, Whm.CureArea, 0, 0, false);
        check(!t.Reserve(801, s, false), "愈疗最终没有覆盖本人即解除保留");
        t.Submit(100, Whm.Cure, 7, 13, 1);
        t.Reply(180, Whm.Cure, 7, 0, false);
        check(!t.Reserve(200, s with { Hp = 50000 }, false), "单体救疗给队友不计本人");
        t.Submit(100, Whm.CureArea, 8, 13, 1);
        t.Reply(180, 0, 8, 562, false);
        check(t.Sequence == 0, "游戏拒绝立即清除待结算治疗");
        t.Submit(100, Whm.Cure, 9, 1, 1);
        t.Reply(1100, Whm.Cure, 9, 0, false);
        check(t.Reserve(2070, s with { Hp = 50000 }, false) && !t.Reserve(2201, s with { Hp = 50000 }, false),
            "单体救疗确认到效果约 970 毫秒，单独限制等待，不沿用愈疗窗口");

        const uint spite = PvpExecutionDefense.Spite;
        check(PvpHealingTiming.Barrier(24, spite, 140, 0, []) == 29227 &&
            PvpHealingTiming.Barrier(24, spite, 341, 0, []) == 0 &&
            PvpHealingTiming.Barrier(24, spite, 140, 1, []) == 0 &&
            PvpHealingTiming.Barrier(24, spite, 140, 0, [3086]) == 0 &&
            PvpHealingTiming.Barrier(24, PvpExecutionDefense.Opener, 140, 0, []) == 0,
            "魔弹 #2154 早期可补盾，已有护盾、太晚及天诛不交盾");
        foreach (var (job, skill) in new (uint, uint)[] { (19, 29067), (27, 29670), (32, 29093),
            (35, 41496), (39, 29552), (42, 39211), (37, 0), (31, 0) })
            check(PvpHealingTiming.Barrier(job, spite, 140, 0, []) == skill &&
                  PvpHealingTiming.Barrier(job, spite, 140, 0, [1420]) == 0, $"职业 {job} 瞬发护盾白名单与载具保护");
    }
}
