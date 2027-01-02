namespace Wayfinder;

// Completion is a property of the selected character and scope. Search text,
// automation support and the temporary state filter never shrink its denominator.
internal readonly record struct QuestScope(int Total, int Done, int Active, int Confirmed, int Estimated,
    int Switchable, int Pending, int Excluded)
{
    internal static QuestScope Count(IEnumerable<CatalogQuest> source)
    {
        int total = 0, done = 0, active = 0, confirmed = 0, estimated = 0, switchable = 0, pending = 0, excluded = 0;
        foreach (var q in source)
        {
            if (q.Status == QuestStatus.Unobtainable) { excluded++; continue; }
            total++;
            if (q.Completed) { done++; continue; }
            switch (q.Status)
            {
                case QuestStatus.Active: active++; break;
                case QuestStatus.Confirmed: confirmed++; break;
                case QuestStatus.Estimated: estimated++; break;
                case QuestStatus.SwitchJob: switchable++; break;
                case QuestStatus.Pending: pending++; break;
            }
        }
        return new(total, done, active, confirmed, estimated, switchable, pending, excluded);
    }

    internal static string Label(QuestStatus status) => status switch
    {
        QuestStatus.Completed => "已完成", QuestStatus.Active => "进行中",
        QuestStatus.Confirmed => "确认可接", QuestStatus.Estimated => "预计可接",
        QuestStatus.SwitchJob => "可切职业", QuestStatus.Level => "等级不足",
        QuestStatus.Prerequisite => "缺少前置", QuestStatus.Locked => "条件未满足",
        QuestStatus.Unobtainable => "不可获得", _ => "待核实",
    };
}

internal sealed partial class MapSweep
{
    private readonly Dictionary<uint, string> skipped = [];
    private readonly HashSet<uint> reviewed = [];
    internal void Skip(uint id, string why) => skipped[id] = why;
    internal string? Skipped(uint id) => skipped.GetValueOrDefault(id);
    internal void Reviewed(uint id) => reviewed.Add(id);
    internal bool Eligible(CatalogQuest item) => !item.Completed && item.Status != QuestStatus.Unobtainable &&
        !handled.Contains(item.Id) && !attempted.Contains(item.Id) &&
        (item.Accepted || !registered.Contains(item.Id) && !skipped.ContainsKey(item.Id) &&
            (!reviewed.Contains(item.Id) || item.MarkerConfirmed));

    internal IEnumerable<CatalogQuest> Additional(CatalogQuest[] rows, bool switchJobs, bool external,
        Func<uint, CatalogQuest?> prerequisite)
    {
        // First exhaust local jobs. Only a dependency of an original-area
        // quest may lead outside this area, never another area's whole queue.
        if (switchJobs)
            foreach (var item in rows)
                if (item.Territory == Area && item.Status == QuestStatus.SwitchJob && Eligible(item))
                    yield return item;
        if (!external) yield break;
        var seen = new HashSet<uint>();
        foreach (var item in rows)
        {
            if (item.Territory != Area || item.Status is not (QuestStatus.Prerequisite or QuestStatus.Level) || !Eligible(item)) continue;
            var first = prerequisite(item.Id);
            if (first == null || first.Territory == Area || !seen.Add(first.Id) || !Eligible(first)) continue;
            if (first.Accepted || first.CanOffer || switchJobs && first.Status == QuestStatus.SwitchJob)
                yield return first;
        }
    }

    internal bool Shelved(uint id) => shelved.Contains(id);
}
