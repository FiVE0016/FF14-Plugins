namespace Wayfinder.OfflineTests;

internal static partial class Program
{
    private static void CatalogStatusChecks(Dictionary<uint, QuestCatalog.Entry> entries, QuestCatalog.Profile p, QuestSeries series)
    {
        var progress = new QuestCatalog.CharacterProgress([
            new(38, "舞者", 100, true), new(9, "锻铁匠", 99, true), new(8, "刻木匠", 78, true),
            new(16, "采矿工", 100, true), new(26, "秘术师", 100, true), new(27, "召唤师", 100, true),
            new(28, "学者", 100, false), new(43, "驯兽师", 50, true)
        ]);
        var city = p with { Area = 1185, Progress = progress };
        CatalogQuest Read(uint id, QuestCatalog.Profile profile, HashSet<uint> done, uint icon = 0) =>
            QuestCatalog.Evaluate(entries[id], profile, entries, done, [], [], icon, series);

        var switchable = Read(70502, city, [70418, 67631], 71151);
        Check(switchable is { Status: QuestStatus.SwitchJob, CanOffer: false, PendingOffer: false } &&
            switchable.EligibleJobs.SequenceEqual(new uint[] { 16, 9 }) && switchable.JobDetail.Contains("锻铁匠 99级") &&
            !switchable.JobDetail.Contains("刻木匠"), "当前职业不合时只列达标且已解锁的可切换职业，不授权接取");
        var craft = city with { Job = 9, Level = 99 };
        Check(Read(70539, city, [70400], 71151) is { Status: QuestStatus.SwitchJob, CanOffer: false } &&
            Read(70539, city, [70400]).Status == QuestStatus.Pending &&
            Read(70539, city, [70400], 71143).Status == QuestStatus.Locked &&
            Read(70539, craft, [70400], 71151).Status == QuestStatus.Locked &&
            Read(70539, craft, [70400]).Status == QuestStatus.Pending &&
            Read(70539, craft, [70400], 71141).Status == QuestStatus.Confirmed,
            "理符服务解锁仅在本地红锁有证据时建议换职，换职后仍需核对标记");
        Check(Read(70502, craft, [70418, 67631], 71151).Status == QuestStatus.Locked &&
            Read(70502, craft, [70418], 71141).Status == QuestStatus.Confirmed &&
            Read(70502, city, []).Status == QuestStatus.Prerequisite,
            "换职后仍核对现场红锁和可接标记，切换建议不得覆盖缺失前置");
        Check(Read(70502, craft, [70418]) is { Status: QuestStatus.Prerequisite, Reason: var missing } &&
            missing.Contains("一流工匠的新工作") && Read(70502, craft, [70418, 67631]).Status == QuestStatus.Estimated &&
            Read(70502, city, [70418], 71151).Status == QuestStatus.Prerequisite,
            "万货街缺少前置时不预报可接或建议换职");
        var novice = city with { Progress = new QuestCatalog.CharacterProgress([new(8, "刻木匠", 78, true)]) };
        Check(Read(70502, novice, [70418]) is { Status: QuestStatus.Level, Reason: var both } &&
            both.Contains("90") && both.Contains("一流工匠的新工作"), "额外前置与职业等级不足同时保留");
        var normal = Read(70701, city, [70473]);
        Check(normal.Status == QuestStatus.Estimated && normal.EligibleJobs.Contains(27u) &&
            !normal.EligibleJobs.Contains(28u) && !normal.EligibleJobs.Contains(43u) &&
            Read(70701, p with { Level = 89 }, [70473]) is { Status: QuestStatus.Level, EligibleJobs.Length: 0 },
            "共享经验不代表学者已解锁，设限特职不参与普通任务，低等级单独说明");
        Check(Read(67093, city, [67060]).Status == QuestStatus.Pending &&
            Read(67923, city, [67092]).Status == QuestStatus.Pending &&
            Read(70701, city, [70701]).Status == QuestStatus.Completed &&
            QuestCatalog.Evaluate(entries[70701], city, entries, [], new() { [70701] = 1 }, [], 0, series).Status == QuestStatus.Active,
            "深层迷宫解锁仍需核实，完成与日志中任务保留独立状态");
        var serpent = city with { Company = 2, Rank = 8 };
        Check(Read(67925, city, [66967]).Reason.Contains("双蛇党") &&
            Read(67925, serpent, [66967]) is { Status: QuestStatus.Locked, Reason: var rank } && rank.Contains("军衔") &&
            Read(67925, serpent with { Rank = 9 }, [66967]).Status == QuestStatus.Pending,
            "军队和军衔分别核实，满足后仍需核实服务解锁任务标记");
        progress.Mounts[1] = false;
        Check(Read(66698, city, [66236, 66237, 66238]).Status == QuestStatus.Locked, "未解锁所需坐骑时不列为预计可接");
        progress.Mounts[1] = true;
        Check(Read(66698, city, [66236, 66237, 66238]).Status == QuestStatus.Estimated, "所需坐骑解锁后重新判断");
        var flags = new QuestCatalog.CharacterProgress([.. progress.Jobs]);
        var extra = city with { Progress = flags };
        Check(Read(69307, extra, [69306, 66031]).Status == QuestStatus.Pending, "未知骑乘解锁不派发混合条件任务");
        flags.Links[17] = false;
        Check(Read(69307, extra, [69306, 66031]).Status == QuestStatus.Locked, "已完成额外主线仍需核对解锁标志");
        flags.Links[17] = true;
        Check(Read(69307, extra, [69306]).Status == QuestStatus.Prerequisite &&
            Read(69307, extra, [69306, 66031]).Status == QuestStatus.Estimated, "混合条件均满足时可规划");
        foreach (var id in new uint[] { 65968, 67086, 68736, 69593, 70331, 71005 })
        {
            var prior = entries[id].Row.PreviousQuest.Where(x => x.RowId != 0).Select(x => x.RowId).ToHashSet();
            var area = extra with { Area = entries[id].Item.Territory };
            Check(Read(id, area, prior) is { Status: QuestStatus.Pending, Reason: var message } &&
                message.Contains("坐骑") && Read(id, area, prior, entries[id].Item.AvailableIcon).MarkerConfirmed,
                $"终极坐骑任务 {id} 缺收集证据不预报，真实现场标记放行");
        }
        foreach (var id in new uint[] { 345, 346, 363, 389, 407, 422, 444 }) flags.Mounts[id] = true;
        flags.Mounts[444] = false;
        flags.MountNames[444] = "虚王之翼";
        Check(Read(71005, extra, [71008]) is { Status: QuestStatus.Locked, Reason: var wings } &&
            wings.Contains("虚王之翼") && wings.Contains("6/7"), "英雄添翼具体列出尚缺的当期魔法之翼");
        flags.Mounts[444] = true;
        Check(Read(71005, extra, [71008]) is { Status: QuestStatus.Pending, Reason: var complete } &&
            complete.Contains("7/7") && Read(71005, extra, [71008], entries[71005].Item.AvailableIcon).MarkerConfirmed,
            "当期七翼与旧奖励独立，全部收集后核对现场标记");
        var harvest = city with { Job = 16 };
        Check(Read(70796, harvest, [70795]).Status == QuestStatus.Pending, "读不到友好部族声望保持待核实");
        progress.Ranks[19] = new(7, 1200, 1730);
        Check(Read(70796, harvest, [70795]).Status == QuestStatus.Locked, "声望晋级任务核对本级是否已满");
        progress.Ranks[19] = new(7, 1730, 1730);
        Check(Read(70796, harvest, [70795]).Status == QuestStatus.Estimated, "声望已满可预计接取");
        var tamer = city with { Job = 43, Level = 50 };
        progress.Duties[56001] = false;
        Check(Read(71031, tamer, [71030]).Status == QuestStatus.Locked, "驯兽师任务核实副本完成情况");
        progress.Duties[56001] = true;
        Check(Read(71031, tamer, [71030]) is { Status: QuestStatus.Estimated, EligibleJobs: [43] },
            "国服第 43 职业与对应专属任务类别");
        var same = new QuestCatalog.CharacterProgress([.. progress.Jobs]);
        same.Duties[56001] = true;
        same.Mounts[1] = true;
        same.Ranks[19] = progress.Ranks[19];
        Check(same.Same(progress), "进度内容相同时复用职业结果，不因新数组或资格缓存而重建");
        same.Ranks[19] = new(8, 0, 0);
        Check(!same.Same(progress), "声望变化触发重建");
    }
}
