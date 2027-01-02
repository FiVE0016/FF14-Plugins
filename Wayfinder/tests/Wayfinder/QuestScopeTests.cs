using System.Numerics;

namespace Wayfinder.OfflineTests;

internal static partial class Program
{
    private static void QuestScopeTests()
    {
        CatalogQuest Row(uint id, QuestStatus status, ushort zone = 5) =>
            new(id, $"任务{id}", zone, 30, 900, "发放人", new(id % 12 + 1, 0, 1),
                status == QuestStatus.Completed, status == QuestStatus.Active, false,
                status is QuestStatus.Confirmed or QuestStatus.Estimated, "原因", "支线")
            {
                Status = status, MarkerConfirmed = status == QuestStatus.Confirmed,
                PendingOffer = status == QuestStatus.Pending, Expansion = 2,
            };
        var rows = Enum.GetValues<QuestStatus>().Select((status, i) => Row(66001u + (uint)i, status)).ToArray();
        var scope = QuestScope.Count(rows);
        Check(scope == new QuestScope(9, 1, 1, 1, 1, 1, 1, 1), "完成率排除角色不可得，保留条件不足、待核实及其他职业");
        Check(QuestScope.Count([rows[1] with { Completed = true, Repeatable = true }]) is { Total: 1, Done: 1, Active: 0 },
            "已完成且重接的重复任务只计一次");
        var run = new MapSweep(1, 5);
        var first = run.Next(rows, [], Vector3.Zero, 5);
        Check(first?.Status == QuestStatus.Confirmed, "现场已确认先于预计可接");
        run.Reviewed(first!.Id);
        run.Withdraw(first.Id);
        Check(run.Next([first with { MarkerConfirmed = false, Status = QuestStatus.Estimated }], [], Vector3.Zero, 5) == null &&
            run.Next([first], [], Vector3.Zero, 5) == first, "切职后不能靠旧估计重试，重新确认才允许");
        var outside = Row(67000, QuestStatus.Estimated, 6);
        Check(!run.Additional(rows, false, false, _ => outside).Any(), "不开启选项不切职业或追溯外地");
        var more = run.Additional(rows, true, true, _ => outside).ToArray();
        Check(more.Length == 2 && more[0].Status == QuestStatus.SwitchJob && more[1] == outside, "其他职业先于外地前置");
        run.Skip(more[0].Id, "没有完整套装");
        Check(!run.Additional(rows, true, true, _ => null).Any(), "缺少套装不反复换职");
        run.Defer(outside.Id, 100);
        Check(!run.Revisit([outside], [], _ => false, 900000, 6) &&
            run.Revisit([outside], [], _ => false, 900000, 6, true) && run.TryOffer(outside.Id),
            "外地前置失败后按原轮次退避、只恢复原目标");
        run.Shelve(outside.Id);
        run.EndRound([outside.Id], [outside.Id]);
        Check(!run.CanRetry && run.Shelved(outside.Id), "需要副本的前置本轮暂放");
        run.Skip(outside.Id, "等待重试");
        run.Exclude(outside.Id);
        QuestEntry[] log = [new(outside.Id, outside.Name, 1)];
        Check(run.Deferred == 0 && run.Completed == 0 && !run.CanRetry && run.Attempts(outside.Id) == 0 &&
            run.Skipped(outside.Id) == null && !run.Shelved(outside.Id) &&
            !run.Revisit([], log, _ => false, 999999) && run.Accepted([], log).Length == 0 &&
            run.Eligible(outside), "加入黑名单清除旧接取登记与重试，任务不会被算作已完成");
        run.EndRound([first.Id], []);
        run.Exclude(first.Id);
        Check(run.Completed == 1 && run.Handled.Contains(first.Id), "真正确认过的完成回执仍计入清图结果");
    }
}
