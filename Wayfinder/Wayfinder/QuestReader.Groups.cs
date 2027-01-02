using Lumina.Excel.Sheets;

namespace Wayfinder;

internal sealed record QuestGroup(CatalogQuest Root, CatalogQuest[] Children);

internal sealed unsafe partial class QuestCatalog
{
    // A presentation-only view of the published snapshot. No new rows are
    // introduced, even when the first prerequisite is in another territory.
    internal QuestGroup[] Groups(CatalogQuest[] filtered)
    {
        if (!Ready || entries.Count == 0 || filtered.Length < 2) return [];
        IndexSnapshot();
        return GroupRows(filtered, planIndex, publishedDone, publishedActive, id =>
            entries.TryGetValue(id, out var entry)
                ? GroupLinks.From(entry.Row, ExtraPrerequisites(id), ExtraAlternatives(id))
                : null);
    }

    internal readonly record struct GroupLinks(uint[] Main, bool Any = false, byte Stage = 0,
        uint[]? Extra = null, bool ExtraAny = false, bool Exclusive = false)
    {
        internal static GroupLinks From(Quest row, ReadOnlySpan<uint> extra, bool extraAny) =>
            new(row.PreviousQuest.Select(q => q.RowId).ToArray(), row.PreviousQuestJoin == 2,
                row.Unknown7, extra.ToArray(), extraAny, row.QuestLock.Any(q => q.RowId != 0));
    }

    private sealed class GroupNode(CatalogQuest item, GroupLinks links)
    {
        internal readonly CatalogQuest Item = item;
        internal readonly GroupLinks Links = links;
        internal readonly List<GroupNode> Parents = [];
        internal readonly List<GroupNode> Next = [];
        internal bool Boundary;
        internal int Remaining, Branches;
        internal uint Root;
    }

    internal static QuestGroup[] GroupRows(CatalogQuest[] filtered, Dictionary<uint, CatalogQuest> all,
        HashSet<uint> done, Dictionary<uint, byte> journal, Func<uint, GroupLinks?> read)
    {
        var nodes = new Dictionary<uint, GroupNode>();
        foreach (var row in filtered)
        {
            if (row.Completed || row.Status is QuestStatus.Unobtainable or QuestStatus.Pending ||
                read(row.Id) is not { Exclusive: false } links) continue;
            if (!nodes.TryAdd(row.Id, new(row, links))) return [];
        }

        bool Satisfied(uint id, byte stage) => done.Contains(id) || all.GetValueOrDefault(id)?.Completed == true ||
            stage != 0 && journal.GetValueOrDefault(id) >= stage;

        bool Connect(GroupNode node, ReadOnlySpan<uint> ids, bool any, byte firstStage = 0)
        {
            // A satisfied alternative removes its entire clause. Otherwise
            // every possible branch must lead to the same known entry.
            if (any)
                for (int i = 0; i < ids.Length; i++)
                    if (ids[i] != 0 && Satisfied(ids[i], i == 0 ? firstStage : (byte)0)) return true;
            for (int i = 0; i < ids.Length; i++)
            {
                var id = ids[i];
                var stage = i == 0 ? firstStage : (byte)0;
                if (id == 0 || Satisfied(id, stage)) continue;
                if (!all.TryGetValue(id, out var parent) ||
                    parent.Status is QuestStatus.Unobtainable or QuestStatus.Pending ||
                    stage != 0 && parent.Accepted && !journal.ContainsKey(id)) return false;
                if (parent.Territory != node.Item.Territory || parent.Expansion != node.Item.Expansion ||
                    parent.Category != node.Item.Category)
                {
                    // A local entry can depend on the main scenario elsewhere.
                    // Its own descendants still form a separate visible group.
                    node.Boundary = true;
                    continue;
                }
                if (!nodes.TryGetValue(id, out var prior)) return false;
                if (!node.Parents.Contains(prior)) node.Parents.Add(prior);
            }
            return true;
        }

        var ready = new Queue<GroupNode>();
        foreach (var node in nodes.Values)
        {
            // Never fold a playable entry or a task with its own non-chain gate.
            if (node.Item.Status != QuestStatus.Prerequisite) { ready.Enqueue(node); continue; }
            var links = node.Links;
            if (!Connect(node, links.Main, links.Any, links.Stage) ||
                !Connect(node, links.Extra, links.ExtraAny)) continue;
            node.Remaining = node.Parents.Count;
            if (node.Remaining == 0)
            {
                if (node.Boundary) ready.Enqueue(node);
                continue;
            }
            foreach (var parent in node.Parents) parent.Next.Add(node);
            if (node.Remaining == 1 && !node.Boundary) node.Parents[0].Branches++;
        }

        // Topological processing leaves cycles, unknowns and their dependants
        // visible. A local fork starts its own group instead of disappearing
        // into a much earlier chain. Independent roots never absorb a junction.
        while (ready.TryDequeue(out var node))
        {
            node.Root = node.Item.Id;
            if (!node.Boundary && node.Branches <= 1 && node.Parents.Count > 0)
            {
                var first = node.Parents[0].Root;
                if (node.Parents.TrueForAll(p => p.Root == first)) node.Root = first;
            }
            foreach (var next in node.Next)
                if (--next.Remaining == 0) ready.Enqueue(next);
        }

        var children = new Dictionary<uint, List<CatalogQuest>>();
        foreach (var item in filtered)
        {
            if (!nodes.TryGetValue(item.Id, out var node) || node.Root == 0 || node.Root == item.Id) continue;
            if (!children.TryGetValue(node.Root, out var list)) children.Add(node.Root, list = []);
            list.Add(item);
        }
        return filtered.Where(q => children.ContainsKey(q.Id))
            .Select(q => new QuestGroup(q, children[q.Id].ToArray())).ToArray();
    }
}
