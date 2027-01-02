using Lumina.Excel;
using Lumina.Excel.Sheets;
using NativeMap = FFXIVClientStructs.FFXIV.Client.Game.UI.Map;
using MapMarkerData = FFXIVClientStructs.FFXIV.Client.Game.UI.MapMarkerData;

namespace Wayfinder;

internal sealed unsafe partial class QuestCatalog
{
    // In CN EventIconType the six-image sets start with a label, followed
    // by !, repeat, progress, point, turn-in. Only the two offer variants
    // can start an interaction. Single-image entries use the row as-is.
    internal static (uint Available, uint Repeat, uint Locked) OfferIcons(Quest quest)
    {
        if (quest.EventIconType.ValueNullable is not { MapIconAvailable: > 0 } group) return default;
        uint start = group.MapIconAvailable, locked = group.MapIconInvalid;
        return group.IconRange switch
        {
            1 => (start, 0u, locked),
            6 => (start + 1, quest.IsRepeatable ? start + 2 : 0u, locked == 0 ? 0u : locked + 1),
            _ => default
        };
    }

    internal static uint MarkerId(uint group, uint item)
    {
        static uint Full(uint id) => id switch
        {
            > 0 and <= 0xFFFF => 0x10000u | id,
            > 0x10000 and <= 0x1FFFF => id,
            _ => 0,
        };
        var id = Full(group == 0 ? item : group);
        return item == 0 || id == Full(item) ? id : 0;
    }

    internal static bool AvailableHere(CatalogQuest quest, ushort area) =>
        HasOfferMarker(quest, area, NativeMap.Instance());

    internal static bool HasOfferMarker(CatalogQuest quest, ushort area, NativeMap* map) =>
        area != 0 && quest.Territory == area && quest.IssuerLevel != 0 && quest.AvailableIcon != 0 &&
        quest.MatchesOfferIcon(ReadOfferMarkers(map, area, out _).GetValueOrDefault((quest.Id, quest.IssuerLevel)));

    private struct MarkerCounts
    {
        public int Unflagged, InvalidGroups, InvalidIds, InvalidMarkers, OtherAreas, Conflicts;
    }

    internal static string MarkerReport(ushort area, ExcelSheet<Quest> quests)
    {
        var map = NativeMap.Instance();
        if (map == null || area == 0) return "地图尚未就绪";
        var active = ReadOfferMarkers(map, area, out var counts);
        string DescribeIcon(uint id, uint level, uint icon)
        {
            if (quests.GetRowOrDefault(id) is not { } quest || quest.IssuerLocation.RowId != level)
                return "地点待核实";
            var icons = OfferIcons(quest);
            return icon == icons.Available || icon == icons.Repeat ? "可接图标" :
                icon == icons.Locked || icons.Locked != 0 && icons.Repeat != 0 && icon == icons.Locked + 1
                    ? "锁定图标" : "其他图标";
        }
        var examples = string.Join("、", active.Take(4).Select(x =>
            $"{x.Key.Id}/{x.Key.Level}/{x.Value}({DescribeIcon(x.Key.Id, x.Key.Level, x.Value)})"));
        return $"区域 {area} 原生未接标记组 {map->UnacceptedQuestMarkers.LongCount} 可核对 {active.Count} " +
            $"未置显示位 {counts.Unflagged} 结构异常 {counts.InvalidGroups} 编号异常 {counts.InvalidIds} " +
            $"缺地点或图标 {counts.InvalidMarkers} 异区 {counts.OtherAreas} 图标冲突 {counts.Conflicts}" +
            (active.Count == 0 ? "" : $" 任务/地点/图标 {examples}");
    }

    private static Dictionary<(uint Id, uint Level), uint> ReadMarkers(ushort area) =>
        ReadOfferMarkers(NativeMap.Instance(), area, out _);

    private static Dictionary<(uint Id, uint Level), uint> ReadOfferMarkers(
        NativeMap* map, ushort area, out MarkerCounts counts)
    {
        counts = default;
        Dictionary<(uint Id, uint Level), uint> result = [];
        if (map == null || area == 0) return result;
        // Read the native sentinel directly. StdList.First can create a missing head.
        ref var groups = ref map->UnacceptedQuestMarkers.WithOps;
        if (groups.Size == 0) return result;
        var head = groups.Head;
        if (groups.Size > 512 || head == null)
        {
            counts.InvalidGroups++;
            return result;
        }

        HashSet<(uint Id, uint Level)>? conflicts = null;
        var node = head;
        ulong seen = 0;
        while (seen < groups.Size)
        {
            var next = node->Next;
            if (next == null || next == head || next->Previous != node) break;
            node = next;
            seen++;
            ref var group = ref node->Value;
            // The CN client initializes unaccepted groups with this flag clear.
            // The tracked-quest display flag cannot determine offer eligibility.
            if (!group.ShouldRender) counts.Unflagged++;
            ref var list = ref group.MarkerData;
            var bytes = (byte*)list.Last - (byte*)list.First;
            if (list.First == null || list.Last > list.End || bytes <= 0 ||
                bytes > 8 * sizeof(MapMarkerData) || bytes % sizeof(MapMarkerData) != 0)
            {
                counts.InvalidGroups++;
                continue;
            }
            for (var m = list.First; m < list.Last; m++)
            {
                var id = MarkerId(group.ObjectiveId, m->ObjectiveId);
                if (id == 0) { counts.InvalidIds++; continue; }
                if (m->LevelId == 0 || m->IconId == 0) { counts.InvalidMarkers++; continue; }
                if (m->TerritoryTypeId != 0 && m->TerritoryTypeId != area) { counts.OtherAreas++; continue; }
                var key = (id, m->LevelId);
                if (!result.TryAdd(key, m->IconId) && result[key] != m->IconId)
                    (conflicts ??= []).Add(key);
            }
        }
        // An incomplete list could be missing a conflicting icon. Discard the snapshot.
        if (seen != groups.Size || node->Next != head || head->Previous != node)
        {
            counts.InvalidGroups++;
            result.Clear();
        }
        if (conflicts != null)
        {
            counts.Conflicts = conflicts.Count;
            foreach (var key in conflicts) result.Remove(key);
        }
        return result;
    }
}
