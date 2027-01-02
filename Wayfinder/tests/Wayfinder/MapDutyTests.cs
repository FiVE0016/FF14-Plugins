using System.Numerics;

namespace Wayfinder.OfflineTests;

internal static partial class Program
{
    private static void MapDutyTests()
    {
        var local = new MapSweep(19, 1185);
        var bard = new CatalogQuest(0x80000000u | 10765293, "副本解锁 · 异国的诗人", 1185, 0,
            1048548, "异国的诗人", new(10, 0, 10), false, false, false, true, "", "副本解锁")
            { DutyEventId = 721793, IssuerLevel = 10765293, MarkerConfirmed = true, AvailableIcon = 71141 };
        var quest = bard with { Id = 71005, DutyEventId = 0, Name = "预计可接", MarkerConfirmed = false,
            Position = new(2, 0, 2) };
        var trueQuest = quest with { Id = 70401, MarkerConfirmed = true };
        var distant = bard with { Territory = 1186, Id = bard.Id + 7 };
        var origin = Vector3.Zero;
        local.RememberDuties([distant, quest, bard with { MarkerConfirmed = false }]);
        Check(local.PrioritizeDuty(null, origin, 1185, true, true, 0) == null, "未确认、异区或普通任务不能充当副本入口");
        local.RememberDuties([bard]);
        Check(local.PrioritizeDuty(quest, origin, 1185, false, true, 0) == quest, "关闭自动解锁时保留普通清图");
        Check(local.PrioritizeDuty(quest, origin, 1185, true, true, 0) == bard, "现场副本入口先于更近的预计任务");
        Check(local.PrioritizeDuty(trueQuest, origin, 1185, true, true, 0) == trueQuest &&
              local.PrioritizeDuty(trueQuest, bard.Position, 1185, true, true, 0) == bard,
            "现场确认的两类入口按距离决定先后");
        Check(local.PrioritizeDuty(trueQuest, origin, 1185, true, false, 0) == bard,
            "日志已满仍可处理独立的副本入口");
        local.PostponeDuty(bard, 100);
        Check(local.WaitingDuty && local.PrioritizeDuty(quest, origin, 1185, true, true, 101) == quest &&
            local.PrioritizeDuty(quest, origin, 1185, true, true, 100000) == bard,
            "服务未响应时先做其他任务，稍后复核");
        var duty = new DutyOption(12, 833, 20094, "艳翼蛇鸟歼殛战", "艳翼蛇鸟歼殛战");
        var visit = new DutyVisit(new(bard, 721793, [duty]), 19, 81, 500);
        var bind = visit.Binding;
        Check(visit.PageEvidence("异国的诗人", "来讲故事吧。") && visit.PageEvidence("来讲故事吧。", "异国的诗人") &&
            !visit.PageEvidence("其他人", "来讲故事吧。") && !visit.PageEvidence("异国的诗人", ""),
            "对白节点对调仍能核实说话人，其他人或只有姓名不翻页");
        Check(visit.Owns(0, 0, false, false, true) && visit.Owns(0, 0, false, true, false) &&
            !visit.Owns(0, 0, false, false, false) && !visit.Owns(0, 0, true, false, true),
            "重放 0/0 无目标对话，需要真实页面或对象关联，冲突时让行");
        Check(visit.Owns(bind.Event, 0, false, false, false) &&
            !visit.Owns(bind.Event, 721747, false, true, true) &&
            !visit.Owns(70540, 0, false, true, true) && !visit.Owns(0, 327904, false, false, true),
            "同一角色发放的普通任务、其他服务与城市传送不能借用入口");
        Check(!visit.CanAdvance(44, 500, 1000) && !visit.CanAdvance(44, 500, 1499) &&
            visit.CanAdvance(44, 500, 1500) && visit.CanAdvance(44, 500, 1600),
            "稳定阅读到期可翻页，未发送时能重新核对");
        visit.Advanced(44, 1600);
        visit.PauseReading();
        Check(!visit.CanAdvance(44, 500, 2000) && !visit.CanAdvance(44, 500, 2800) &&
            !visit.CanAdvance(45, 500, 3100) && visit.CanAdvance(45, 500, 3600),
            "暂停及手动输入后不重复翻同一页，下一页重新计时");
        visit.Replies.Add(78);
        visit.StoryActive = visit.SubmenuSent = visit.Entered = true;
        visit.StartConversation(4000);
        Check(!visit.Entered && !visit.SubmenuSent && !visit.StoryActive && visit.Replies.Count == 0 &&
            !visit.CanAdvance(44, 500, 4000) && visit.CanAdvance(44, 500, 4600),
            "回执后再次交互同一问候，独立处理新对话");
        var speed6 = QuestInteraction.ReadingTime(26, 6);
        Check(speed6 == 4334 && !visit.CanAdvance(46, speed6, 5000, true) &&
            !visit.CanAdvance(46, speed6, 5109, true) && visit.CanAdvance(46, speed6, 5110, true),
            "复现诗人 4334 毫秒问候，快速翻页不等字数阅读时间");
        visit.Advanced(46, 5110);
        Check(!visit.CanAdvance(46, 0, 5300, true) && !visit.CanAdvance(47, 0, 5310, true) &&
            !visit.CanAdvance(47, 0, 5400, true) && visit.CanAdvance(47, 0, 5420, true),
            "同一解锁页只翻一次，新页核对稳定时间");
        visit.Advanced(47, 5420);
        Check(!visit.CanAdvance(48, 0, 5421, true) && !visit.CanAdvance(48, 0, 5531, true) &&
            visit.CanAdvance(48, 0, 5600, true), "不同解锁页间保留最小点击间隔");
        visit.PauseReading();
        Check(!visit.CanAdvance(48, speed6, 6000) && !visit.CanAdvance(48, speed6, 10333) &&
            visit.CanAdvance(48, speed6, 10334), "恢复普通阅读后使用设置的速度");
        visit.SawTalk = true;
        Check(visit.Result.Contains("未出现") && !visit.Result.Contains("对方表示"), "只看到对白不推断无候选");
        visit.NoContent = true;
        Check(visit.Result.Contains("对方表示"), "只在明确无候选对白后报告没有可解锁内容");
        Check(visit.Matches(bind) && !visit.Matches(bind with { Player = 11 }) && !visit.Matches(bind with { Event = 721747 }) &&
            !visit.Matches(bind with { Actor = 9 }) && !visit.Matches(bind with { Base = 9 }) && !visit.Matches(bind with { Area = 1186 }),
            "绑定角色、地点、事件和精确对象，其他窗口不能借用回执");
        Check(visit.Count == 0 && !visit.Allows(30000) && visit.Allows(duty.Instance), "只允许本次未解锁的候选");
        visit.Confirm(30000);
        visit.Confirm(duty.Instance);
        visit.Confirm(duty.Instance);
        Check(visit.Count == 1 && !visit.Allows(duty.Instance), "同一实例只记一次，忽略无关回执");
        local.RecordDuty(bard, visit.Count, "已解锁");
        local.RecordDuty(bard, 4, "重复");
        local.RememberDuties([bard]);
        Check(!local.WaitingDuty && local.Completed == 0 && local.DutyResults.Count == 1 && local.Opened == 1 &&
            local.PrioritizeDuty(quest, origin, 1185, true, true, 100000) == quest,
            "同一轮不重复点击，副本回执不记入已完成任务");
        const string label = "异国的诗人";
        Check(DutyVisit.Submenu(["商店", label, "取消"], 0, label) == 1 &&
            DutyVisit.Submenu(["商店", label], 2, label) == -1 &&
            DutyVisit.Submenu([label, label], 0, label) == -1 &&
            DutyVisit.Submenu(["异国的诗人？"], 0, label) == -1 && DutyVisit.Submenu(["对话"], 0, "对话") == -1,
            "副菜单只接受同一事件唯一且可用的准确标题");
    }
}
