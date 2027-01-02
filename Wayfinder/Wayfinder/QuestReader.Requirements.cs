using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using NativePlayer = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;
using NativeUI = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState;

namespace Wayfinder;

internal sealed unsafe partial class QuestCatalog
{
    internal readonly record struct JobLevel(uint Id, string Name, int Level, bool Unlocked);
    internal readonly record struct Reputation(int Rank, int Current, int Needed);
    internal readonly record struct JobResult(uint[] Eligible, bool UnderLevel, string Detail);
    internal sealed class CharacterProgress(JobLevel[] jobs)
    {
        internal JobLevel[] Jobs { get; } = jobs;
        internal Dictionary<uint, Reputation> Ranks { get; } = [];
        internal Dictionary<uint, bool> Mounts { get; } = [];
        internal Dictionary<uint, string> MountNames { get; } = [];
        internal Dictionary<ushort, bool> Links { get; } = [];
        internal Dictionary<uint, bool> Duties { get; } = [];
        internal Dictionary<(uint Job, int Level, uint Category, int Required), JobResult> Checks { get; } = [];

        internal bool Same(CharacterProgress prior) => Jobs.AsSpan().SequenceEqual(prior.Jobs) &&
            Same(Ranks, prior.Ranks) && Same(Mounts, prior.Mounts) && Same(Duties, prior.Duties) &&
            Links.Count == prior.Links.Count && Links.All(p => prior.Links.TryGetValue(p.Key, out var seen) && p.Value == seen);

        private static bool Same<T>(Dictionary<uint, T> values, Dictionary<uint, T> prior) where T : IEquatable<T> =>
            values.Count == prior.Count && values.All(x => prior.TryGetValue(x.Key, out var other) && x.Value.Equals(other));
    }

    // CN terminal rewards identify the six trial collections. The MOUNT_*
    // quest-script arguments are earlier rewards used by dialogue, not the
    // set for the current quest. Check the individual mounts, not whistles.
    private static readonly Dictionary<uint, uint[]> TrialCollections = new()
    {
        [10080] = [28, 29, 30, 31, 40, 43],        // 妖马 → 麒麟
        [17008] = [75, 76, 77, 78, 90, 98, 104],    // 猎鹰 → 凤凰
        [24625] = [115, 116, 133, 144, 158, 172, 182], // 神威 → 九尾神威
        [33218] = [189, 192, 205, 217, 226, 238, 249], // 玲龙 → 黑钢机龙
        [41489] = [261, 262, 293, 306, 315, 325, 332], // 猞猁 → 巴哈姆特
        [52259] = [345, 346, 363, 389, 407, 422, 444], // 魔法之翼 → 遗辉之翼
    };

    private static uint[]? CollectionFor(Quest q) => q.ClassJobCategory0.RowId == 1 && q.ClassJobLevel[0] == 1
        ? TrialCollections.GetValueOrDefault(q.Reward[0].RowId) : null;
    internal bool MountCollection(uint id) => entries.TryGetValue(id, out var entry) && CollectionFor(entry.Row) != null;

    private long progressAt;
    private (ClassJob Row, string Name)[]? classes;
    private uint[]? tribes, mounts, duties;

    private CharacterProgress ReadProgress(IDataManager data, IPlayerState player, IUnlockState? unlocks,
        NativePlayer* state, Profile current)
    {
        // Index static sheet data once. Never read a character's native state
        // from a filter, render callback or an individual quest row.
        classes ??= data.GetExcelSheet<ClassJob>().Where(c => c.RowId is > 0 and <= 43 &&
            c.ExpArrayIndex >= 0 && !c.Name.IsEmpty).Select(c => (c, c.Name.ToString())).ToArray();
        tribes ??= order.Select(e => e.Row.BeastTribe.RowId).Where(id => id is > 0 and <= byte.MaxValue)
            .Distinct().ToArray();
        mounts ??= order.Select(e => e.Row.MountRequired.RowId).Where(id => id != 0)
            .Concat(TrialCollections.Values.SelectMany(set => set)).Distinct().ToArray();
        duties ??= order.SelectMany(e => e.Row.InstanceContent.Select(c => c.RowId))
            .Where(id => id != 0).Distinct().ToArray();

        var jobs = new JobLevel[classes.Length];
        for (int i = 0; i < classes.Length; ++i)
        {
            var (row, name) = classes[i];
            int level = row.RowId == current.Job ? current.Level :
                row.ExpArrayIndex < state->ClassJobLevels.Length ? player.GetClassJobLevel(row) : 0;
            // Arcanist, Summoner and Scholar share one experience slot.
            // A positive level alone does not unlock either specialist.
            uint quest = row.UnlockQuest.RowId;
            bool unlocked = row.RowId == current.Job || level > 0 && (unlocks?.IsClassJobUnlocked(row) ?? true) &&
                (quest == 0 || quest is > 0x10000 and <= 0x1FFFF && QuestManager.IsQuestComplete((ushort)quest));
            jobs[i] = new(row.RowId, name, level, unlocked);
        }
        var result = new CharacterProgress(jobs);
        if (NativePlayer.MemberFunctionPointers.GetBeastTribeRank != null)
        {
            bool hasValues = NativePlayer.MemberFunctionPointers.GetBeastTribeCurrentReputation != null &&
                NativePlayer.MemberFunctionPointers.GetBeastTribeNeededReputation != null;
            foreach (var id in tribes)
            {
                byte tribe = (byte)id;
                int rank = state->GetBeastTribeRank(tribe) & 0x7f;
                result.Ranks[id] = new(rank, hasValues ? state->GetBeastTribeCurrentReputation(tribe) : 0,
                    hasValues ? state->GetBeastTribeNeededReputation(tribe) : 0);
            }
        }
        if (unlocks != null)
        {
            var sheet = data.GetExcelSheet<Mount>();
            foreach (uint id in mounts)
                if (sheet.GetRowOrDefault(id) is { } row)
                {
                    result.Mounts[id] = unlocks.IsMountUnlocked(row);
                    result.MountNames[id] = row.Singular.ToString();
                }
            if (series != null)
                foreach (var id in series.UnlockLinks) result.Links[id] = unlocks.IsUnlockLinkUnlocked(id);
        }
        if (NativeUI.MemberFunctionPointers.IsInstanceContentCompleted != null)
            foreach (var id in duties) result.Duties[id] = NativeUI.IsInstanceContentCompleted(id);
        return current.Progress is { } prior && result.Same(prior) ? prior : result;
    }

    private static JobResult CheckJobs(Quest q, Profile p)
    {
        uint category = q.ClassJobCategory0.RowId;
        // LevelMax is a level-sync cap, not an upper bound on acceptance.
        int required = q.ClassJobLevel[0];
        var key = (p.Job, p.Level, category, required);
        var progress = p.Progress;
        if (progress != null && progress.Checks.TryGetValue(key, out var cached)) return cached;
        var row = q.ClassJobCategory0.ValueNullable;
        bool Allows(uint job) => category == 0 || row is { } c && Includes(c, job);
        var roles = progress?.Jobs ?? [new JobLevel(p.Job, "当前职业", p.Level, true)];
        var available = roles.Where(j => Allows(j.Id) && (j.Id == p.Job || j.Unlocked && j.Level > 0))
            .Select(j => j.Id == p.Job ? j with { Level = p.Level } : j)
            .OrderByDescending(j => j.Id == p.Job).ThenByDescending(j => j.Id >= 19 && j.Id is not (26 or 29))
            .ThenByDescending(j => j.Level).ThenBy(j => j.Id).ToArray();
        var eligible = available.Where(j => j.Level >= required).ToArray();
        string detail;
        if (eligible.Length > 0)
            detail = "可用 " + string.Join("、", eligible.Select(j => $"{j.Name} {j.Level}级"));
        else if (available.Length > 0)
            detail = $"需 {required}级，" + string.Join("、", available.Select(j => $"{j.Name} {j.Level}级"));
        else
            detail = $"需 {row?.Name.ToString() ?? "指定职业"} {required}级，尚无可用职业";
        var result = new JobResult(eligible.Select(j => j.Id).ToArray(), available.Length != 0, detail);
        if (progress != null) progress.Checks[key] = result;
        return result;
    }

    private static (bool Pending, string Reason)? ExtraRequirements(Quest q, CharacterProgress? progress)
    {
        if (q.BeastReputationRank.RowId is > 0 and var required)
        {
            if (progress == null || !progress.Ranks.TryGetValue(q.BeastTribe.RowId, out var rep))
                return (true, "待确认友好部族声望");
            if (rep.Rank < required) return (false, $"友好部族声望需 {required} 级，当前 {rep.Rank} 级");
            // CN advancement quests use 65535 for a full bar. The same
            // sentinel without a tribe rank is not a reputation condition.
            if (rep.Rank == required && q.BeastReputationValue == ushort.MaxValue)
            {
                if (rep.Needed <= 0) return (true, "待确认友好部族声望进度");
                if (rep.Current < rep.Needed) return (false, $"声望尚未满，当前 {rep.Current}/{rep.Needed}");
            }
        }
        if (q.MountRequired.RowId is > 0 and var mount)
        {
            if (progress == null || !progress.Mounts.TryGetValue(mount, out var unlocked))
                return (true, "待确认所需坐骑");
            if (!unlocked) return (false, "所需坐骑尚未解锁");
        }
        if (CollectionFor(q) is { } set)
        {
            if (progress == null || set.Any(id => !progress.Mounts.ContainsKey(id)))
                return (true, $"待核实 {set.Length} 只讨伐战坐骑的收集进度");
            var missing = set.Where(id => !progress.Mounts[id]).ToArray();
            if (missing.Length != 0)
            {
                var names = missing.Select(id => progress.MountNames.GetValueOrDefault(id, $"坐骑 #{id}"));
                return (false, $"讨伐战坐骑已收集 {set.Length - missing.Length}/{set.Length}，尚缺{string.Join("、", names)}");
            }
            return (true, $"讨伐战坐骑已收集 {set.Length}/{set.Length}，待核实现场接取标记");
        }
        int count = 0, cleared = 0, unknown = 0;
        foreach (var content in q.InstanceContent)
        {
            if (content.RowId == 0) continue;
            count++;
            if (progress == null || !progress.Duties.TryGetValue(content.RowId, out var complete)) unknown++;
            else if (complete) cleared++;
        }
        int need = q.InstanceContentJoin == 2 && count > 0 ? 1 : count;
        if (cleared + unknown < need) return (false, "所需任务副本尚未完成");
        if (cleared < need) return (true, "待确认任务副本进度");
        if (q.ClassJobCategory1.RowId != 0 && (progress == null || q.ClassJobCategory1.ValueNullable is not { } second ||
            !progress.Jobs.Any(j => j.Unlocked && Includes(second, j.Id) && j.Level >= q.ClassJobLevel[1])))
            return (true, "待确认第二职业条件");
        return null;
    }
}
