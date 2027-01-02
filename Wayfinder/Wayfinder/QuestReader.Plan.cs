using Lumina.Excel.Sheets;

namespace Wayfinder;

internal sealed record QuestPlanRow(int Depth, uint Id, string Name, string Detail, bool Satisfied, bool Optional);
internal sealed record QuestPlan(IReadOnlyList<QuestPlanRow> Rows, CatalogQuest? Next, string Reason,
    bool BlockedByBlacklist = false);

internal sealed unsafe partial class QuestCatalog
{
    private int planVersion = -1;
    private readonly Dictionary<uint, CatalogQuest> planIndex = [];
    private (uint Target, bool SkipWeapons, bool Switch) planKey;
    private QuestPlan? lastPlan;
    private readonly Dictionary<uint, Choice> nextSteps = [];
    private (bool SkipWeapons, bool Switch) nextPolicy;

    private void ResetPlanCache()
    {
        planIndex.Clear();
        nextSteps.Clear();
        lastPlan = null;
        planVersion = -1;
    }

    private void IndexSnapshot()
    {
        if (planVersion == Version) return;
        ResetPlanCache();
        foreach (var item in Rows) planIndex.Add(item.Id, item);
        planVersion = Version;
    }

    internal CatalogQuest? Find(uint id)
    {
        IndexSnapshot();
        return planIndex.GetValueOrDefault(id);
    }

    internal QuestPlan Plan(uint target, bool skipWeapons = false, bool allowJobSwitch = false)
    {
        IndexSnapshot();
        if (!Ready) return new([], null, "正在读取当前角色的任务进度");
        if (lastPlan != null && planKey == (target, skipWeapons, allowJobSwitch)) return lastPlan;
        planKey = (target, skipWeapons, allowJobSwitch);
        return lastPlan = BuildPlan(entries, planIndex, publishedDone, publishedActive, series,
            target, skipWeapons, allowJobSwitch, blacklist);
    }

    // A map sweep can query many targets with the same prerequisites.
    // Cache only the decision per quest, never a tree per target.
    internal CatalogQuest? PlanNext(uint target, bool skipWeapons = false, bool allowJobSwitch = false)
    {
        IndexSnapshot();
        if (!Ready) return null;
        if (nextPolicy != (skipWeapons, allowJobSwitch))
        {
            nextSteps.Clear();
            nextPolicy = (skipWeapons, allowJobSwitch);
        }
        if (nextSteps.TryGetValue(target, out var cached)) return cached.Next;
        return Trace(entries, planIndex, publishedDone, publishedActive, series,
            target, skipWeapons, allowJobSwitch, nextSteps, blacklist).Next;
    }

    // A stage requirement belongs to an edge. The same quest may also be
    // required in full by another branch of this tree.
    private sealed class Step(uint id, int depth, bool optional = false, byte stage = 0, bool extra = false)
    {
        internal readonly uint Id = id;
        internal readonly int Depth = depth;
        internal readonly bool Optional = optional;
        internal readonly byte Stage = stage;
        internal readonly bool Extra = extra;
        internal readonly List<Step> Children = [];
        internal bool Satisfied;
        internal Choice Result;
    }

    private readonly record struct Choice(CatalogQuest? Next, string Reason, bool Impossible = false, int Distance = 0,
        bool BlockedByBlacklist = false);

    internal static QuestPlan BuildPlan(Dictionary<uint, Entry> source, Dictionary<uint, CatalogQuest> snapshot,
        HashSet<uint> finished, Dictionary<uint, byte> journal, QuestSeries? chapters,
        uint target, bool skipWeapons = false, bool allowJobSwitch = false, IReadOnlySet<uint>? blacklist = null) =>
        Trace(source, snapshot, finished, journal, chapters, target, skipWeapons, allowJobSwitch, null, blacklist);

    private static QuestPlan Trace(Dictionary<uint, Entry> source, Dictionary<uint, CatalogQuest> snapshot,
        HashSet<uint> finished, Dictionary<uint, byte> journal, QuestSeries? chapters, uint target,
        bool skipWeapons, bool allowJobSwitch, Dictionary<uint, Choice>? cache, IReadOnlySet<uint>? blacklist)
    {
        var rows = cache == null ? new List<QuestPlanRow>() : null;
        var root = new Step(target, 0);
        var stack = new Stack<(Step Step, bool Resolve, bool Overview)>();
        var visiting = new HashSet<uint>();
        var resolved = cache ?? [];
        stack.Push((root, false, false));

        // Use an explicit stack for the main scenario. Shared ancestors are
        // shown at each incoming edge, but their subtree is solved only once.
        while (stack.TryPop(out var frame))
        {
            var node = frame.Step;
            var id = node.Id;
            var item = snapshot.GetValueOrDefault(id);
            if (frame.Resolve)
            {
                visiting.Remove(id);
                node.Result = resolved[id] = Resolve(node, item!);
                continue;
            }

            var current = journal.GetValueOrDefault(id);
            var complete = finished.Contains(id) || item?.Completed == true;
            node.Satisfied = complete || node.Stage != 0 && current >= node.Stage;
            var name = item?.Name ?? source.GetValueOrDefault(id)?.Item.Name ?? $"任务 #{id}";
            var state = complete ? "已完成" : item == null ? "目录缺失，待核实" :
                skipWeapons && item.WeaponTask ? "已设置跳过武器任务" : DescribeStatus(item);
            if (rows != null)
            {
                var relation = node.Depth == 0 ? "目标" : node.Extra
                    ? node.Optional ? "额外前置任选其一" : "额外前置"
                    : node.Optional ? "任一前置" : "全部前置";
                if (node.Stage != 0)
                    state += $" · 要求{StageName(node.Stage)}" + (current == 0 || complete ? "" : $"，当前{StageName(current)}") +
                        (node.Satisfied ? "（已满足）" : "");
                if (!node.Satisfied && visiting.Contains(id)) state = "前置关系循环，待核实";
                else if (!node.Satisfied && resolved.ContainsKey(id)) state += " · 前置见上文";
                if (blacklist?.Contains(id) == true) state += " · 已加入黑名单";
                rows.Add(new(node.Depth, id, name, $"{relation} · {state}", node.Satisfied, node.Optional));
            }
            if (frame.Overview) continue;
            if (node.Satisfied)
            {
                node.Result = new(null, state);
                continue;
            }
            if (resolved.TryGetValue(id, out node.Result)) continue;
            // A satisfied stage still counts. Otherwise only the details
            // view needs to expand a blocked branch for inspection.
            if (rows == null && blacklist?.Contains(id) == true)
            {
                node.Result = resolved[id] = Blocked(name);
                continue;
            }
            if (item == null || !source.TryGetValue(id, out var entry) || !visiting.Add(id))
            {
                node.Result = blacklist?.Contains(id) == true ? Blocked(name) : new(null, $"「{name}」{state}", true);
                continue;
            }

            stack.Push((node, true, false));
            var quest = entry.Row;
            var any = quest.PreviousQuestJoin == 2;
            for (var i = 0; i < quest.PreviousQuest.Count; i++)
            {
                var previous = quest.PreviousQuest[i].RowId;
                if (previous != 0) node.Children.Add(new(previous, node.Depth + 1, any, i == 0 ? quest.Unknown7 : (byte)0));
            }
            var anyExtra = chapters?.Alternatives(id) == true;
            if (chapters != null)
                foreach (var extra in chapters.Requirements(id))
                    node.Children.Add(new(extra, node.Depth + 1, anyExtra, extra: true));
            // Show the options, but do not pursue a bypassed or already
            // satisfied branch. A live marker can supersede old story links.
            var chosen = any && Prerequisites(quest, finished, journal);
            var chosenExtra = anyExtra && chapters!.Ready(id, finished);
            var terminal = item.Accepted || item.CanOffer && (item.MarkerConfirmed || chapters?.Ready(id, finished) != false) ||
                item.Status == QuestStatus.Unobtainable || skipWeapons && item.WeaponTask;
            for (var i = node.Children.Count - 1; i >= 0; i--)
            {
                var child = node.Children[i];
                stack.Push((child, false, terminal || child.Optional && (child.Extra ? chosenExtra : chosen)));
            }
        }
        return new(rows ?? [], root.Result.Next, root.Result.Reason, root.Result.BlockedByBlacklist);

        static Choice Blocked(string name) => new(null, $"「{name}」已加入任务黑名单", true, BlockedByBlacklist: true);

        Choice Resolve(Step node, CatalogQuest item)
        {
            if (blacklist?.Contains(item.Id) == true) return Blocked(item.Name);
            if (item.Status == QuestStatus.Unobtainable || skipWeapons && item.WeaponTask)
                return new(null, $"「{item.Name}」" + (skipWeapons && item.WeaponTask ? "已设置跳过武器任务" : DescribeStatus(item)), true);
            if (item.Accepted != journal.ContainsKey(item.Id)) return new(null, $"等待核对「{item.Name}」的任务日志");
            if (item.Accepted) return Play(item);

            if (item.CanOffer && (item.MarkerConfirmed || chapters?.Ready(item.Id, finished) != false)) return Play(item);
            var chosen = node.Children.Any(c => !c.Extra && c.Optional && c.Satisfied);
            var chosenExtra = node.Children.Any(c => c.Extra && c.Optional && c.Satisfied);
            var pending = node.Children.Where(c => !c.Satisfied &&
                (!c.Optional || !(c.Extra ? chosenExtra : chosen))).ToArray();
            if (pending.Length == 0)
            {
                if (item.Status == QuestStatus.SwitchJob && allowJobSwitch && item.EligibleJobs.Length > 0)
                    return Play(item);
                return new(null, $"「{item.Name}」{DescribeStatus(item)}");
            }
            // An under-level crafter can still finish a lower-level
            // prerequisite. Never treat that as permission to take the target.
            var levelGate = item.Status == QuestStatus.Level && pending.Any(c => c.Extra);
            foreach (var candidate in pending)
                if (candidate.Result.BlockedByBlacklist && (!candidate.Optional ||
                    !pending.Any(c => c.Optional && c.Extra == candidate.Extra && !c.Result.Impossible)))
                    return candidate.Result;
            if (item.Status != QuestStatus.Prerequisite && !levelGate)
                return new(null, $"「{item.Name}」{DescribeStatus(item)}");

            // An ordinary alternative cannot satisfy an additional group.
            if (pending.FirstOrDefault(c => !c.Optional && c.Result.Impossible) is { } blocked)
                return blocked.Result;
            foreach (var candidate in pending)
                if (candidate.Optional && candidate.Result.Impossible &&
                    !pending.Any(c => c.Optional && c.Extra == candidate.Extra && !c.Result.Impossible))
                    return candidate.Result;
            var choices = pending.Where(c => c.Result.Next != null).ToArray();
            if (choices.Length == 0)
                return pending.FirstOrDefault(c => !c.Result.Impossible)?.Result ?? pending[0].Result;

            var best = choices.MinBy(c => (Priority(c.Result.Next!), c.Result.Distance))!;
            foreach (var other in choices)
            {
                if (best == other || !Conflict(best.Id, other.Id) &&
                    !Conflict(best.Result.Next!.Id, other.Result.Next!.Id)) continue;
                // An accepted ancestor of a branch is not proof that the
                // character chose that mutually exclusive branch.
                if (best.Optional && other.Optional && best.Extra == other.Extra &&
                    journal.ContainsKey(best.Id) && !journal.ContainsKey(other.Id)) continue;
                return new(null, $"「{item.Name}」有互斥前置，需先选定一条分支");
            }
            return best.Result with
            {
                Distance = best.Result.Distance + 1,
                Reason = levelGate
                    ? $"{best.Result.Reason}。接取「{item.Name}」仍需符合条件的职业达到 {item.Level} 级"
                    : best.Result.Reason,
            };
        }

        bool Conflict(uint left, uint right) => left != right &&
            (source[left].Row.QuestLock.Any(l => l.RowId == right) || source[right].Row.QuestLock.Any(l => l.RowId == left));

        static int Priority(CatalogQuest item) => item.Accepted ? 0 : item.MarkerConfirmed ? 1 : item.CanOffer ? 2 : 3;
        static Choice Play(CatalogQuest item) => new(item, $"「{item.Name}」{DescribeStatus(item)}");
        static string StageName(byte stage) => stage == 255 ? "待交付" : $"第 {stage} 阶段";
        static string DescribeStatus(CatalogQuest item) => item.Status switch
        {
            QuestStatus.Active => "已接取",
            QuestStatus.Confirmed => "现场已确认可接取",
            QuestStatus.Estimated => "预计可接取，到达后复核",
            QuestStatus.SwitchJob => $"需切换职业 {item.JobDetail}".TrimEnd(),
            QuestStatus.Pending => $"待核实 · {item.Reason}",
            QuestStatus.Unobtainable => $"不可获得 · {item.Reason}",
            _ => item.Reason.Length == 0 ? "待核实" : item.Reason,
        };
    }
}
