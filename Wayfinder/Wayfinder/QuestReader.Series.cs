using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Wayfinder;

// QuestRedo groups quests into story chapters. Its ordering alone cannot
// authorize a pickup: alternate starts and mutually exclusive paths coexist.
internal sealed class QuestSeries
{
    private readonly Dictionary<uint, (uint Chapter, string Name)> chapters = [];
    private readonly HashSet<(uint, uint)> adjacent = [];

    private sealed record Additional(uint[] Quests, ushort[] Links, bool Any, bool Unknown);
    private readonly Dictionary<uint, Additional> conditions = [];
    internal ushort[] UnlockLinks { get; }

    internal QuestSeries(IEnumerable<QuestRedo> data, ExcelSheet<QuestRedoChapterUI> names,
        IEnumerable<QuestAcceptAdditionCondition> conditions, ExcelSheet<Quest> quests)
    {
        // The three slots share the client unlock-link namespace. Values
        // above 0x10000 are quests. Unknown1 is not a presence bit: ordinary
        // story gates on crafts, hunts and jobs usually have both bits clear.
        foreach (var extra in conditions)
        {
            if (quests.GetRowOrDefault(extra.RowId) is not { } quest) continue;
            uint[] values = [extra.Requirement0.RowId, extra.Requirement1.RowId, extra.Unknown0];
            var ids = values.Where(id => id is > 0x10000 and <= 0x1ffff &&
                quests.GetRowOrDefault(id) != null).Distinct().ToArray();
            var links = values.Where(id => id is > 0 and <= ushort.MaxValue).Select(id => (ushort)id).Distinct().ToArray();
            bool unknown = values.Any(id => id > ushort.MaxValue && !ids.Contains(id));
            // The CN city variant repeats the same three alternatives as the
            // main sheet. Never fold those alternatives into an all-of gate.
            if (extra.Unknown2 && quest.PreviousQuestJoin == 2 && !unknown && links.Length == 0 &&
                ids.ToHashSet().SetEquals(quest.PreviousQuest.Select(p => p.RowId).Where(id => id != 0))) continue;
            if (ids.Length == 0 && links.Length == 0 && !unknown) continue;
            this.conditions[extra.RowId] = new(ids, links, extra.Unknown2, unknown);
        }
        UnlockLinks = this.conditions.Values.SelectMany(g => g.Links).Distinct().ToArray();
        foreach (var row in data)
        {
            var chapter = row.Chapter.RowId;
            if (chapter == 0) continue;
            var name = names.GetRowOrDefault(chapter)?.ChapterName.ToString().Trim() ?? "";
            uint previous = 0;
            foreach (var step in row.QuestRedoParam)
            {
                var id = step.Quest.RowId;
                if (id == 0) continue;
                chapters.TryAdd(id, (chapter, name));
                if (previous != 0) adjacent.Add((previous, id));
                previous = id;
            }
        }
    }

    internal ReadOnlySpan<uint> Requirements(uint quest) => conditions.GetValueOrDefault(quest)?.Quests;
    internal bool Alternatives(uint quest) => conditions.GetValueOrDefault(quest)?.Any == true;
    internal bool Requires(uint quest, uint source) => Requirements(quest).Contains(source);
    internal bool HasUnlockCondition(uint quest) =>
        conditions.GetValueOrDefault(quest) is { Links.Length: > 0 } or { Unknown: true };
    internal bool NewlySatisfied(uint quest, uint source, HashSet<uint> done) =>
        conditions.TryGetValue(quest, out var extra) && extra.Quests.Contains(source) &&
        (!extra.Any || !extra.Quests.Any(id => id != source && done.Contains(id)));

    // Unlock flags and quest completions are read from the same character
    // snapshot. A small unlock id must never become a quest navigation target.
    internal bool Ready(uint quest, HashSet<uint> done)
    {
        if (!conditions.TryGetValue(quest, out var group) || group.Quests.Length == 0) return true;
        return group.Any ? group.Quests.Any(done.Contains) : group.Quests.All(done.Contains);
    }

    internal (bool Pending, string Reason)? CheckLinks(uint quest, Dictionary<ushort, bool>? links)
    {
        if (!conditions.TryGetValue(quest, out var group)) return null;
        if (group.Unknown || group.Any && group.Links.Length != 0)
            return (true, "待确认额外解锁条件");
        string? unknown = null;
        foreach (var id in group.Links)
        {
            var name = id switch
            {
                17 => "骑乘功能", 226 => "天之御柱探索进度",
                509 => "新月岛记录「圆顶城塞」", 510 => "新月岛记录「幻境滩」",
                511 => "新月岛记录「岩窟后街」", 512 => "新月岛记录「禁忌废都」",
                513 => "新月岛记录「阶梯殿堂」", 566 => "朝圣交错路探索进度",
                639 => "新月岛探索进度", _ => $"解锁条件 #{id}",
            };
            if (links == null || !links.TryGetValue(id, out var unlocked))
                unknown ??= $"待确认{name}";
            else if (!unlocked) return (false, $"尚未解锁{name}");
        }
        return unknown == null ? null : (true, unknown);
    }

    internal string Name(uint quest) => chapters.GetValueOrDefault(quest).Name ?? "";
    internal int Order(uint prior, uint next)
    {
        if (adjacent.Contains((prior, next))) return 2;
        return chapters.TryGetValue(prior, out var a) && chapters.TryGetValue(next, out var b) &&
            a.Chapter == b.Chapter ? 1 : 0;
    }
}

// Only a new completion transition on this character can start an idle chain.
// Neither a login snapshot nor abandoning a quest is a hand-in.
internal sealed class HandInWatch
{
    private ulong owner;
    private readonly Dictionary<uint, long> tracked = [];
    private readonly HashSet<uint> ignored = [];
    private readonly HashSet<uint> current = [];
    private readonly List<uint> check = [];

    internal void Reset(ulong actor = 0)
    {
        owner = actor;
        tracked.Clear();
        ignored.Clear();
    }

    internal void Ignore(ulong actor, uint quest)
    {
        if (actor == 0 || quest == 0) return;
        if (owner != actor) Reset(actor);
        tracked.Remove(quest);
        ignored.Add(quest);
    }

    internal uint Observe(ulong actor, ReadOnlySpan<uint> journal, long now, Func<uint, bool> completed)
    {
        if (owner != actor) Reset(actor);
        if (actor == 0) return 0;
        current.Clear();
        foreach (var id in journal) current.Add(id);
        ignored.RemoveWhere(id => !current.Contains(id));
        check.Clear();
        check.AddRange(tracked.Keys);
        uint result = 0;
        foreach (var id in check)
        {
            if (current.Contains(id)) { tracked[id] = 0; continue; }
            var since = tracked[id];
            if (since == 0) tracked[id] = now;
            if (since != 0 && now - since > 15000) { tracked.Remove(id); continue; }
            if (!completed(id)) continue;
            tracked.Remove(id);
            result = id;
        }
        foreach (var id in current)
        {
            if (ignored.Contains(id) || tracked.ContainsKey(id)) continue;
            if (completed(id)) ignored.Add(id);
            else tracked.Add(id, 0);
        }
        return result;
    }
}

internal sealed unsafe partial class QuestReader
{
    internal uint ObserveHandIn(HandInWatch watch, ulong actor, long now)
    {
        var manager = FFXIVClientStructs.FFXIV.Client.Game.QuestManager.Instance();
        if (manager == null || manager->CompletedQuests.IsEmpty ||
            FFXIVClientStructs.FFXIV.Client.Game.QuestManager.MemberFunctionPointers.IsQuestComplete == null) return 0;
        Span<uint> ids = stackalloc uint[manager->NormalQuests.Length];
        int count = 0;
        foreach (ref readonly var work in manager->NormalQuests)
            if (work.QuestId != 0) ids[count++] = 0x10000u | work.QuestId;
        return watch.Observe(actor, ids[..count], now, Completed);
    }
}
