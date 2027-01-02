using Lumina.Excel.Sheets;
using Links = Wayfinder.QuestCatalog.GroupLinks;

namespace Wayfinder.OfflineTests;

internal static partial class Program
{
    private static void QuestGroupTests(Lumina.GameData game)
    {
        var quests = game.Excel.GetSheet<Quest>();
        var npcs = game.Excel.GetSheet<ENpcResident>();
        var objects = game.Excel.GetSheet<EObjName>();
        var series = new QuestSeries(game.Excel.GetSheet<QuestRedo>(), game.Excel.GetSheet<QuestRedoChapterUI>(),
            game.Excel.GetSheet<QuestAcceptAdditionCondition>(), quests);
        CatalogQuest Real(uint id, QuestStatus status) =>
            QuestCatalog.Describe(quests.GetRow(id), npcs, objects)!.Item with
            {
                Status = status, Completed = status == QuestStatus.Completed,
            };

        // The finale is numbered before all five branches. Include an unmet
        // out-of-area requirement and the completed sixth link of the finale.
        var street = Real(70502, QuestStatus.Level);
        var branches = Enumerable.Range(70503, 36).Select(id => Real((uint)id, QuestStatus.Prerequisite)).ToArray();
        CatalogQuest[] snapshot = [Real(67631, QuestStatus.SwitchJob), .. branches.Reverse(), street,
            Real(70786, QuestStatus.Completed), Real(70539, QuestStatus.Level)];
        var all = snapshot.ToDictionary(q => q.Id);
        var done = snapshot.Where(q => q.Completed).Select(q => q.Id).ToHashSet();
        foreach (var branch in branches)
            foreach (var id in series.Requirements(branch.Id))
                if (!all.ContainsKey(id)) done.Add(id);
        Links? Native(uint id) => Links.From(quests.GetRow(id), series.Requirements(id), series.Alternatives(id));
        var local = snapshot.Where(q => q.Territory == street.Territory).ToArray();
        Check(street.Name == "珠串万货街" && street.Territory == 1185 && series.Requires(70502, 67631) &&
            !done.Contains(67631) && all[67631].Status == QuestStatus.SwitchJob &&
            series.Requirements(70503).Contains(70531u) && series.Requirements(70503).Contains(70538u),
            "国服原表保留珠串万货街未完成的额外前置及最终汇合分支");
        foreach (var filtered in new[] { local, snapshot })
        {
            var before = filtered.ToArray();
            var stats = QuestScope.Count(filtered);
            var groups = QuestCatalog.GroupRows(filtered, all, done, [], Native);
            Check(groups.Length == 1 && groups[0].Root == street &&
                groups[0].Children.SequenceEqual(branches.Reverse()) &&
                groups[0].Children.Select(q => q.Id).Distinct().Count() == 36,
                "图莱尤拉与全目录均收起五条七项支线及感恩大酬宾，保留入口和原排序");
            Check(before.SequenceEqual(filtered) && stats == QuestScope.Count(filtered),
                "前置折叠不改动原始行和完成率");
        }
        Check(new QuestCatalog().Groups(local).Length == 0 &&
            QuestCatalog.GroupRows(branches, all, done, [], Native).Length == 0,
            "人工目录没有来源或过滤后入口不在列表时，不注入表外任务");

        CatalogQuest Row(uint id, QuestStatus status = QuestStatus.Prerequisite) =>
            new(id, $"任务{id}", 1, 1, 1, "发放人", default, false, status == QuestStatus.Active,
                false, status == QuestStatus.Confirmed, "", "同一类")
            { Status = status, MarkerConfirmed = status == QuestStatus.Confirmed };
        QuestGroup[] Fold(CatalogQuest[] rows, Dictionary<uint, Links> links, Dictionary<uint, byte>? journal = null) =>
            QuestCatalog.GroupRows(rows, rows.ToDictionary(q => q.Id), [], journal ?? [],
                id => links.TryGetValue(id, out var value) ? value : new Links([]));

        var root = Row(1, QuestStatus.Confirmed);
        var entry = Row(2);
        CatalogQuest[] fork = [root, entry, Row(3), Row(4), Row(5)];
        var paths = new Dictionary<uint, Links> { [2] = new([1]), [3] = new([2]), [4] = new([2]), [5] = new([3, 4]) };
        var split = Fold(fork, paths);
        Check(split.Length == 1 && split[0].Root == entry && split[0].Children.SequenceEqual(fork[2..]),
            "最近分叉入口保留在表内，下游全部汇合，不把整条上游归为一组");
        paths[5] = new([3, 4], Any: true);
        Check(Fold(fork, paths).Single().Children.SequenceEqual(fork[2..]), "任一分支均回到同一入口时可归组");
        var other = Row(6, QuestStatus.SwitchJob);
        foreach (var any in new[] { false, true })
            Check(Fold([root, other, entry], new() { [2] = new([1, 6], Any: any) }).Length == 0,
                "全部或任一前置来自不同入口时保留汇合项");
        var complete = Row(7) with { Completed = true };
        var extra = Fold([root, other, entry, complete], new() { [2] = new([1, 7], Any: true, Extra: [6]) });
        Check(extra.Length == 1 && extra[0].Root == other && extra[0].Children.Single() == entry &&
            Fold([root, other, entry, complete], new() { [2] = new([1], Extra: [6, 7], ExtraAny: true) })
                .Single().Root == root, "已经满足的任一关系不能越过另一组必需前置");
        var active = Row(1, QuestStatus.Active);
        Dictionary<uint, Links> partial = new() { [2] = new([1], Stage: 2) };
        Check(Fold([active, entry], partial, new() { [1] = 1 }).Single().Root == active &&
            Fold([active, entry], partial, new() { [1] = 2 }).Length == 0 &&
            Fold([active, entry], partial).Length == 0, "按边核对首前置要求的阶段，不隐藏未知或已满足的进度");
        Check(Fold([root, entry], new() { [2] = new([1, 999], Any: true) }).Length == 0 &&
            Fold([root, entry], new() { [2] = new([1], Exclusive: true) }).Length == 0 &&
            Fold([Row(1, QuestStatus.Pending), entry], new() { [2] = new([1]) }).Length == 0 &&
            Fold([Row(1, QuestStatus.Unobtainable), entry], new() { [2] = new([1]) }).Length == 0,
            "缺失、互斥、待核实、不可获得的入口不折叠");
        Check(Fold([root, entry, Row(3), Row(4)], new()
            { [2] = new([1, 3]), [3] = new([2]), [4] = new([3]) }).Length == 0,
            "存在循环时循环节点及其下游均保留独立行");
        var localEntry = entry with { Territory = 2 };
        var localChild = Row(3) with { Territory = 2 };
        Check(Fold([root, localEntry, localChild], new() { [2] = new([1]), [3] = new([2]) }).Single().Root == localEntry &&
            Fold([root, entry with { Category = "另一类" }], new() { [2] = new([1]) }).Length == 0,
            "跨区域或日志分类的连接不吞并当前任务链");
    }
}
