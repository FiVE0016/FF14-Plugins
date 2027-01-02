using Lumina.Excel.Sheets;

namespace Wayfinder.OfflineTests;

internal static partial class Program
{
    private static void QuestPlanTests(Lumina.GameData game)
    {
        var quests = game.Excel.GetSheet<Quest>();
        var npcs = game.Excel.GetSheet<ENpcResident>();
        var objects = game.Excel.GetSheet<EObjName>();
        var series = new QuestSeries(game.Excel.GetSheet<QuestRedo>(), game.Excel.GetSheet<QuestRedoChapterUI>(),
            game.Excel.GetSheet<QuestAcceptAdditionCondition>(), quests);
        var entries = new Dictionary<uint, QuestCatalog.Entry>();
        CatalogQuest Item(uint id, QuestStatus status)
        {
            if (!entries.ContainsKey(id)) entries[id] = QuestCatalog.Describe(quests.GetRow(id), npcs, objects)!;
            return entries[id].Item with
            {
                Status = status, Completed = status == QuestStatus.Completed, Accepted = status == QuestStatus.Active,
                CanOffer = status is QuestStatus.Estimated or QuestStatus.Confirmed, MarkerConfirmed = status == QuestStatus.Confirmed,
                PendingOffer = status == QuestStatus.Pending, EligibleJobs = [19],
            };
        }
        CatalogQuest Need(uint id) => Item(id, QuestStatus.Prerequisite);
        CatalogQuest Ready(uint id) => Item(id, QuestStatus.Estimated);
        CatalogQuest Active(uint id) => Item(id, QuestStatus.Active);
        CatalogQuest Done(uint id) => Item(id, QuestStatus.Completed);
        QuestPlan Plan(CatalogQuest[] rows, byte sequence = 1, bool skip = false, bool change = false,
            HashSet<uint>? blacklist = null) =>
            QuestCatalog.BuildPlan(entries, rows.ToDictionary(q => q.Id), rows.Where(q => q.Completed).Select(q => q.Id).ToHashSet(),
                rows.Where(q => q.Accepted).ToDictionary(q => q.Id, _ => sequence), series, rows[0].Id, skip, change, blacklist);

        var start = Plan([Need(70971), Need(70830), Ready(70829), Done(70828)]);
        Check(start.Next?.Id == 70829 && start.Rows.Select(r => r.Id).SequenceEqual([70971u, 70830u, 70829u, 70828u])
            && start.Rows[^1] is { Satisfied: true, Depth: 3 }, "从指定阿卡狄亚任务向前展开，选择首个可接前置");
        Check(Plan([Need(70971), Active(70830), Done(70829)]).Next?.Id == 70830 &&
            Plan([Ready(70971), Done(70830)]).Next?.Id == 70971 && Plan([Done(70971)]).Next == null,
            "交付后按新快照重算，已接继续、解锁目标、完成停止");
        var all = Plan([Need(70709), Ready(70480), Done(70479), Active(70690)]);
        Check(all.Next?.Id == 70690 && all.Rows.Count(r => r.Depth == 1 && !r.Optional) == 2,
            "饥饿之旅要求全部前置，优先推进已接任务");
        Check(Plan([Need(70709), Active(70480), Done(70690)], 254).Next?.Id == 70480 &&
            Plan([Ready(70709), Active(70480), Done(70690)], 255).Next?.Id == 70709,
            "首前置必须达到待交付，不能因正在进行便认定已满足");
        var stage = Plan([Ready(70701), Active(70473)], 2);
        Check(Plan([Need(70701), Active(70473)]).Next?.Id == 70473 && stage.Next?.Id == 70701 &&
            stage.Rows.Any(r => r.Id == 70473 && r.Satisfied && r.Detail.Contains("第 2 阶段")),
            "映射人心的小巷在主线达到指定阶段后可提前解锁");
        var low = Item(70502, QuestStatus.Level) with { EligibleJobs = [], Reason = "需达到 90 级，另需完成额外前置" };
        var training = Plan([low, Done(70418), Ready(67631), Done(67118)]);
        Check(training.Next?.Id == 67631 && training.Reason.Contains("90 级") &&
            Plan([Need(70504), low, Done(70418), Active(67631)]).Next?.Id == 67631 &&
            Plan([low, Done(70418), Done(67631)]).Next == null &&
            Plan([low, Done(70418), Item(67631, QuestStatus.Pending)]).Next == null,
            "万货街等级不足仍可推进低等级额外前置，完成后不越级接取");
        var market = Plan([Need(70504), Need(70502), Done(70418), Active(67631)]);
        Check(market.Next?.Id == 67631 && market.Rows.Any(r => r.Depth == 2 && r.Id == 67631 &&
            r.Detail.Contains("额外前置")), "从万货街支线回溯到一流工匠的新工作");
        Check(Plan([Need(70546), Done(70545), Active(70433)]).Next?.Id == 70433 &&
            Plan([Need(70546), Done(70545), Item(70433, QuestStatus.Pending)]).Next == null,
            "怪物狩猎等待真实额外主线，不跳入待核实任务");
        var city = Plan([Item(70858, QuestStatus.Pending), Done(66043)]);
        Check(city.Next == null && city.Rows.Count(r => r.Optional) == 3 && city.Rows.Count == 4,
            "三都任选不重复展开，活动仍需现场确认");
        var merge = Plan([Need(70724), Done(70359), Done(70365), Done(70371), Done(70377), Active(70383), Done(70495)]);
        Check(merge.Next?.Id == 70383 && merge.Rows.Count(r => r.Depth == 1) == 6 &&
            merge.Rows.Any(r => r.Id == 70383 && r.Detail.Contains("额外")), "职能线合流纳入全部额外前置");
        var any = Plan([Ready(65550), Done(66229), Active(65756), Need(66223)]);
        Check(any.Next?.Id == 65550 && any.Rows.Count(r => r.Depth == 1 && r.Optional) == 3,
            "任一理符前置满足即跳过其他分支，包括另一条进行中分支");
        Check(Plan([Need(65550), Ready(66229), Done(66005), Item(65756, QuestStatus.Confirmed), Done(65665)]).Next?.Id == 65756,
            "任一前置优先现场可接标记，不选缺失的第三支");
        Check(Plan([Need(65550), Need(66229), Active(66005), Active(65756)]).Next?.Id == 65756,
            "同为已接取时优先足以直接解锁的分支");
        Check(Plan([Item(70709, QuestStatus.Confirmed), Active(70480)]).Next?.Id == 70709,
            "现场可接标记优先于旧的普通任务链，不回跑另一支");
        var conflict = Plan([Need(66698), Ready(66236), Ready(66237), Ready(66238)]);
        Check(conflict.Next == null && conflict.Reason.Contains("互斥") &&
            Plan([Need(66698), Ready(66236), Active(66237), Ready(66238)]).Next?.Id == 66237,
            "三军团专属陆行鸟分支不擅自选，已接取时沿既定分支推进");
        CatalogQuest[] changeOnly = [Need(70830), Item(70829, QuestStatus.SwitchJob), Done(70828)];
        Check(Plan(changeOnly).Next == null && Plan(changeOnly, change: true).Next?.Id == 70829,
            "只有允许切换职业时才安排换职接取");
        Check(Plan([Need(70830), Active(70829) with { WeaponTask = true }], skip: true).Next == null &&
            Plan([Need(70830), Item(70829, QuestStatus.Pending)]).Next == null &&
            Plan([Need(70830), Item(70829, QuestStatus.Unobtainable)]).Next == null &&
            Plan([Need(70830)]).Next == null, "跳过武器、待核实、不可获得、缺失前置均不派发");
        var book = QuestCatalog.FromSnapshot(entries, series, Need(70830), Ready(70829), Done(70828),
            Active(70480), Ready(70473) with { WeaponTask = true });
        var before = book.Version;
        bool CanContinue() => book.Plan(70830).Next?.Id == 70829 && book.PlanNext(70830)?.Id == 70829 &&
            book.Successor(70828, [], default, 1186)?.Id == 70829;
        Check(CanContinue() && book.ForAutomation(false).Length == 5 &&
            book.ForAutomation(true).All(q => !q.WeaponTask), "先建立前置、续接和批量候选缓存");
        book.SetBlacklist(new HashSet<uint> { 70829, 70480 });
        var blocked = book.Plan(70830);
        Check(blocked is { Next: null, BlockedByBlacklist: true } && blocked.Reason.Contains("黑名单") &&
            blocked.Rows.Any(r => r.Id == 70829 && !r.Satisfied && r.Detail.Contains("黑名单")) &&
            book.PlanNext(70830) == null && book.Successor(70828, [], default, 1186) == null &&
            book.Plan(70480).BlockedByBlacklist && book.PlanNext(70480) == null,
            "黑名单即时拦截已接任务、未接前置和章节续接，仍可查看路径和原因");
        Check(book.ForAutomation(false).Length == 3 && book.ForAutomation(true).All(q =>
            !q.WeaponTask && q.Id is not (70829 or 70480)) && book.ForAutomation(false).Any(q => q.WeaponTask) &&
            book.Rows.Length == 5 && book.Find(70480)?.Accepted == true && book.Find(70829)?.CanOffer == true &&
            book.Version == before, "黑名单与武器筛选独立，保留原始任务状态及目录回执版本");
        book.SetBlacklist(new HashSet<uint>());
        Check(CanContinue() && book.ForAutomation(false).Length == 5 && book.PlanNext(70480)?.Id == 70480,
            "移出黑名单立即重算当前快照");
        Check(Plan([Need(70709), Active(70480), Ready(70690)], blacklist: [70480]).BlockedByBlacklist &&
            Plan([Need(70546), Done(70545), Active(70433)], blacklist: [70433]).BlockedByBlacklist &&
            Plan(changeOnly, change: true, blacklist: [70829]).BlockedByBlacklist,
            "普通、额外及换职前置只要必需且被禁止就不派发");
        Check(Plan([Need(65550), Ready(66229), Done(66005), Active(65756)], blacklist: [65756]).Next?.Id == 66229 &&
            Plan([Need(70709), Done(70480), Ready(70690)], blacklist: [70480]).Next?.Id == 70690 &&
            Plan([Ready(70701), Active(70473)], sequence: 2, blacklist: [70473]).Next?.Id == 70701,
            "可改走合法任选分支，保留真实完成或已达阶段的前置条件");
        // Current CN junctions are all-of only. Combine two real groups to
        // make sure an optional branch never bypasses a required extra link.
        entries[70724] = entries[70724] with { Row = entries[65550].Row };
        Check(Plan([Need(70724), Done(65756), Done(70377), Active(70383), Done(70495)]).Next?.Id == 70383 &&
            Plan([Need(70724), Active(65756), Done(70377), Done(70383), Done(70495)]).Next?.Id == 65756,
            "任一普通前置与额外必需前置相互独立");
        entries[70829] = entries[70829] with { Row = entries[70971].Row };
        var cycle = Plan([Need(70830), Need(70829)]);
        Check(cycle.Next == null && cycle.Rows.Count == 3 && cycle.Reason.Contains("循环"), "数据异常形成环时停止回溯");
    }
}
