using Gearsets = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule;

namespace Wayfinder.OfflineTests;

internal static partial class Program
{
    private static unsafe void QuestJobTests()
    {
        Gearsets.GearsetEntry set = default;
        set.Id = 7;
        set.ClassJob = 19;
        set.Flags = Gearsets.GearsetFlag.Exists;
        set.Items[0].ItemId = 1_000_123;
        set.Items[11].ItemId = 31;
        set.Items[12].ItemId = 32;
        set.Items[13].ItemId = 456;
        Check(QuestGear.Suitable(&set, 7, 19, 456) && !QuestGear.Suitable(&set, 6, 19, 456) &&
            !QuestGear.Suitable(&set, 7, 20, 456) && !QuestGear.Suitable(&set, 7, 19, 457),
            "候选套装核对原生编号、职业与专属水晶");
        var original = QuestGear.Capture(&set);
        set.Flags |= Gearsets.GearsetFlag.MainHandMissing;
        Check(!original.Registered(&set), "主手缺失的套装不可恢复");
        set.Flags = Gearsets.GearsetFlag.Exists;
        set.Items[11].Flags = Gearsets.GearsetItemFlag.ItemMissing;
        Check(!original.Registered(&set), "不能自动装备缺失配件的套装");
        set.Items[11].Flags = default;
        set.Items[13].ItemId = 0;
        Check(!QuestGear.Suitable(&set, 7, 19, 456), "缺少职业水晶不尝试切换");
        set.ClassJob = 8;
        Check(QuestGear.Suitable(&set, 7, 8, 457), "生产职业可不带专家证书");
        set.ClassJob = 19;
        set.Items[13].ItemId = 456;
        set.Items[0].ItemId = 123;
        Check(!original.Registered(&set), "同槽套装被更新后不使用旧快照换装");
        var first = new uint[QuestGear.Slots];
        first[0] = 1_000_123;
        first[11] = 32;
        first[12] = 31;
        first[13] = 456;
        var second = new uint[QuestGear.Slots];
        second[0] = 10;
        var third = new uint[QuestGear.Slots];
        third[0] = 20;
        var b = new QuestGear(12, 8, 0, second);
        var c = new QuestGear(15, 9, 0, third);
        const ulong owner = 77;
        QuestJobPolicy Start()
        {
            var session = new QuestJobPolicy(owner, original);
            session.Select(b, 100);
            return session;
        }

        var state = Start();
        Check(original.Worn(first) && state.Observe(owner, 7, 19, first, false, 110) == QuestJobStep.Wait &&
            !state.Submitted && state.Observe(owner, 7, 19, first, true, 120) == QuestJobStep.Equip &&
            state.Observe(owner, 7, 19, first, true, 121) == QuestJobStep.Wait,
            "戒指对调仍可核对原套装，忙碌时等待且切职仅提交一次");
        Check(state.Observe(owner, 12, 19, first, true, 130) == QuestJobStep.Wait &&
            state.Observe(owner, 12, 8, first, true, 140) == QuestJobStep.Wait &&
            state.Observe(owner, 12, 8, second, true, 150) == QuestJobStep.Wait &&
            state.Observe(owner, 12, 8, second, true, 150) == QuestJobStep.Wait &&
            state.Observe(owner, -1, 8, second, false, 151) == QuestJobStep.Wait &&
            state.Observe(owner, 12, 8, second, true, 160) == QuestJobStep.Wait &&
            state.Observe(owner, 12, 8, second, true, 170) == QuestJobStep.Ready,
            "职业、套装及穿戴可分帧变化，连续两次实际读回才放行");
        Check(state.Observe(owner, 12, 8, first, true, 171) == QuestJobStep.Wait &&
            state.Observe(owner, 12, 8, second, true, 173) == QuestJobStep.Ready && state.Interruption == null,
            "穿戴数据瞬时不一致时仅暂停，不误判玩家接管");
        state.Select(c, 180);
        Check(state.Observe(owner, 12, 8, second, true, 190) == QuestJobStep.Equip &&
            state.Observe(owner, 15, 9, third, true, 200) == QuestJobStep.Wait &&
            state.Observe(owner, 15, 9, third, true, 210) == QuestJobStep.Ready &&
            state.End(true, 220) && state.Pending == original && state.Current == c,
            "连续切换两个任务职业仍只记录最初套装");
        Check(state.Observe(owner, 15, 9, third, false, 230) == QuestJobStep.Wait &&
            state.Observe(owner, 15, 9, third, true, 240) == QuestJobStep.Equip &&
            state.End(true, 250) && state.Observe(owner, 15, 9, third, true, 260) == QuestJobStep.Wait &&
            state.Observe(owner, 7, 19, first, true, 270) == QuestJobStep.Wait &&
            state.Observe(owner, 7, 19, first, true, 280) == QuestJobStep.Done,
            "恢复只发一次，确认原套装实际穿戴后释放");
        state = Start();
        Check(state.Observe(owner, 7, 19, first, true, 110) == QuestJobStep.Equip &&
            state.End(true, 120) && state.Observe(owner, 12, 8, second, true, 130) == QuestJobStep.Wait &&
            state.Observe(owner, 12, 8, second, true, 140) == QuestJobStep.Wait &&
            state.Pending == original && state.Observe(owner, 12, 8, second, true, 150) == QuestJobStep.Equip,
            "请求在途时停止，迟到的成功读回仍触发安全恢复");
        state = Start();
        Check(state.Observe(owner, 7, 19, first, true, 110) == QuestJobStep.Equip &&
            state.Observe(owner, 15, 9, third, true, 120) == QuestJobStep.Blocked &&
            state.Observe(owner, 12, 8, second, true, 130) == QuestJobStep.Blocked && !state.End(true, 140),
            "玩家换到其他套装后不再抢回或恢复");
        state = Start();
        Check(state.Observe(owner + 1, 7, 19, first, true, 110) == QuestJobStep.Blocked &&
            !state.End(true, 120), "另一角色即使职业、穿戴和套装编号相同也不能换装");
        state = Start();
        Check(state.Observe(owner, 7, 19, first, true, 110) == QuestJobStep.Equip &&
            state.Observe(owner, 12, 8, second, true, 120) == QuestJobStep.Wait &&
            state.Observe(owner, 12, 8, second, true, 130) == QuestJobStep.Ready &&
            state.End(true, 140) && state.Observe(owner, 12, 8, third, true, 150) == QuestJobStep.Wait &&
            state.Observe(owner, 12, 8, third, true, 650) == QuestJobStep.Blocked && !state.Submitted,
            "等待恢复时手动改穿装备，即使职业和套装编号未变也不抢回");
        state = Start();
        Check(state.Observe(owner, 7, 19, first, true, 110) == QuestJobStep.Equip &&
            state.Observe(owner, 7, 19, first, true, 6150) == QuestJobStep.Blocked &&
            !state.End(true, 6200), "没有实际切换回执时超时，不补发也不猜测恢复");
        state = Start();
        Check(!state.End(true, 110) && !Start().End(false, 110), "未提交及明确放弃恢复均不产生恢复指令");
    }
}
