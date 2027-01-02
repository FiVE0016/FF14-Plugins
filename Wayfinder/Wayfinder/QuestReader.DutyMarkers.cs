using System.Numerics;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using NativeMap = FFXIVClientStructs.FFXIV.Client.Game.UI.Map;
using MapMarkerData = FFXIVClientStructs.FFXIV.Client.Game.UI.MapMarkerData;

namespace Wayfinder;

// The service marker confirms an entrance. Only the live menu can tell us
// which of its still-locked instances the game currently offers.
internal sealed record DutyOffer(CatalogQuest Item, uint EventId, DutyOption[] Choices);

internal sealed unsafe partial class QuestCatalog
{
    private const uint DutyKey = 0x80000000;
    private const uint DutyIcon = 71141; // CN unlock ! (not 71140, its heading, or 71151, its lock)
    private readonly record struct DutyMarker(uint Event, uint Icon, uint Map);
    private DutySources? dutySources;
    private readonly Dictionary<uint, DutyOffer> dutyById = [];
    private CatalogQuest[] dutyRows = [];
    private ulong dutyOwner;
    private ushort dutyArea;
    private long dutyPollAt;

    // These are not Quest rows. They must never enter the completion set,
    // prerequisite graph or regular quest marker index.
    internal CatalogQuest[] DutyOffers => dutyOwner == owner ? dutyRows : [];
    internal int DutyVersion { get; private set; }

    internal bool TryDutyOffer(CatalogQuest item, out DutyOffer offer)
    {
        if (owner != 0 && dutyOwner == owner && dutyById.TryGetValue(item.Id, out var found) &&
            ReferenceEquals(found.Item, item))
        {
            offer = found;
            return true;
        }
        offer = null!;
        return false;
    }

    internal void UpdateDutyOffers(IDataManager data, IUnlockState? unlocks, ushort area,
        long now, bool visible, bool field)
    {
        if (!PollDutyOffers(area, now, visible && field && unlocks != null)) return;
        var map = NativeMap.Instance();
        if (map == null || map->CustomTalkMarkers.WithOps.Size == 0) { ClearDutyRows(); return; }
        dutySources ??= new(data.GetExcelSheet<Level>(), data.GetExcelSheet<ENpcBase>(),
            data.GetExcelSheet<ENpcResident>(), data.GetExcelSheet<EObj>(), data.GetExcelSheet<EObjName>(),
            data.GetExcelSheet<ArrayEventHandler>(), data.GetExcelSheet<CustomTalk>(),
            data.GetExcelSheet<OpenContent>(), data.GetExcelSheet<InstanceContent>());
        PublishDuties(map, dutySources, unlocks!.IsInstanceContentUnlocked);
    }

    internal bool PollDutyOffers(ushort area, long now, bool visible)
    {
        if (dutyOwner != owner || dutyArea != area || !visible || owner == 0 || area == 0)
        {
            ClearDutyRows();
            dutyOwner = owner;
            dutyArea = area;
            dutyPollAt = 0;
        }
        if (!visible || owner == 0 || area == 0 || now < dutyPollAt) return false;
        dutyPollAt = now + 750;
        return true;
    }

    private void ClearDutyRows()
    {
        if (dutyRows.Length == 0) return;
        dutyById.Clear();
        dutyRows = [];
        DutyVersion++;
    }

    internal void PublishDuties(NativeMap* map, DutySources sheets, Func<InstanceContent, bool> unlocked)
    {
        if (dutyOwner != owner || owner == 0 || dutyArea == 0) { ClearDutyRows(); return; }
        List<DutyOffer> activeOffers = [];
        foreach (var (level, mark) in ReadDutyMarkers(map, dutyArea))
        {
            if (sheets.Resolve(dutyArea, level, mark.Event, mark.Map, unlocked) is not { } offer) continue;
            if (dutyById.TryGetValue(offer.Item.Id, out var old) && old.Item == offer.Item &&
                old.Choices.AsSpan().SequenceEqual(offer.Choices)) offer = old;
            activeOffers.Add(offer);
        }
        activeOffers.Sort((a, b) => a.Item.Id.CompareTo(b.Item.Id));
        if (activeOffers.Count == dutyRows.Length &&
            activeOffers.All(x => dutyById.TryGetValue(x.Item.Id, out var old) && ReferenceEquals(old, x))) return;
        dutyById.Clear();
        foreach (var offer in activeOffers) dutyById.Add(offer.Item.Id, offer);
        dutyRows = activeOffers.Select(d => d.Item).ToArray();
        DutyVersion++;
    }

    internal static bool DutyAvailableHere(CatalogQuest item, ushort area) =>
        DutyAvailableHere(item, area, NativeMap.Instance());

    internal static bool DutyAvailableHere(CatalogQuest item, ushort area, NativeMap* map) =>
        area != 0 && area == item.Territory && item.CanOffer && item.MarkerConfirmed &&
        item.Id == (DutyKey | item.IssuerLevel) && item.DutyEventId >> 16 == 11 &&
        item.AvailableIcon == DutyIcon && ReadDutyMarkers(map, area).TryGetValue(item.IssuerLevel, out var mark) &&
        mark.Event == item.DutyEventId && mark.Icon == item.AvailableIcon;

    private static Dictionary<uint, DutyMarker> ReadDutyMarkers(NativeMap* map, ushort area)
    {
        Dictionary<uint, DutyMarker> result = [];
        if (map == null || area == 0) return result;
        // Like UnacceptedQuestMarkers, this uses a sentinel and a per-group
        // vector. Read the CN list without allocating a missing sentinel.
        ref var groups = ref map->CustomTalkMarkers.WithOps;
        var head = groups.Head;
        if (head == null || groups.Size is 0 or > 512) return result;
        var node = head;
        for (ulong i = 0; i < groups.Size; i++)
        {
            var next = node->Next;
            if (next == null || next == head || next->Previous != node) return [];
            node = next;
            ref var group = ref node->Value;
            ref var list = ref group.MarkerData;
            if (list.First == list.Last) continue;
            var bytes = (byte*)list.Last - (byte*)list.First;
            if (list.First == null || list.Last > list.End || bytes <= 0 ||
                bytes > 64 * sizeof(MapMarkerData) || bytes % sizeof(MapMarkerData) != 0) return [];
            for (var m = list.First; m < list.Last; m++)
            {
                if (m->LevelId is 0 or >= DutyKey || m->TerritoryTypeId != 0 && m->TerritoryTypeId != area) continue;
                var id = group.ObjectiveId == 0 ? m->ObjectiveId : group.ObjectiveId;
                var mark = id >> 16 == 11 && (m->ObjectiveId == 0 || m->ObjectiveId == id)
                    ? new DutyMarker(id, m->IconId, m->MapId) : default;
                // A second, conflicting event or icon cannot authorize a click.
                if (!result.TryAdd(m->LevelId, mark) && result[m->LevelId] != mark) result[m->LevelId] = default;
            }
        }
        if (node->Next != head || head->Previous != node) return [];
        foreach (var key in result.Where(p => p.Value.Icon != DutyIcon).Select(p => p.Key).ToArray())
            result.Remove(key);
        return result;
    }

    internal sealed class DutySources(ExcelSheet<Level> locations, ExcelSheet<ENpcBase> actors,
        ExcelSheet<ENpcResident> names, ExcelSheet<EObj> objects, ExcelSheet<EObjName> objectNames,
        ExcelSheet<ArrayEventHandler> arrays, ExcelSheet<CustomTalk> scripts, ExcelSheet<OpenContent> menus,
        ExcelSheet<InstanceContent> instances)
    {
        private readonly DutyUnlockCatalog services = new(menus, id => instances.GetRowOrDefault(id));

        private bool Links(uint link, uint evt) => link == evt || link >> 16 == 13 &&
            arrays.GetRowOrDefault(link) is { } array && array.Data.Any(child => child.RowId == evt);

        internal DutyOffer? Resolve(ushort area, uint level, uint evt, uint map, Func<InstanceContent, bool> unlocked)
        {
            if (evt >> 16 != 11 || locations.GetRowOrDefault(level) is not { } place ||
                place.Territory.RowId != area || map != 0 && place.Map.RowId != map ||
                place.Object.RowId == 0 || scripts.GetRowOrDefault(evt) is not { } script) return null;
            uint actor = place.Object.RowId;
            string? name = place.Type switch
            {
                8 when actors.GetRowOrDefault(actor) is { } npc && npc.ENpcData.Any(e => Links(e.RowId, evt))
                    => names.GetRowOrDefault(actor)?.Singular.ToString(),
                45 when objects.GetRowOrDefault(actor) is { } obj && Links(obj.Data.RowId, evt)
                    => objectNames.GetRowOrDefault(actor)?.Singular.ToString(),
                _ => null
            };
            var position = new Vector3(place.X, place.Y, place.Z);
            if (string.IsNullOrWhiteSpace(name) || position == default || !float.IsFinite(position.LengthSquared()))
                return null;
            // Match only the same typed OpenContent instructions as the live
            // menu handler. Ordinary shops and travel services never qualify.
            var choices = services.For(script).Where(c => instances.GetRowOrDefault(c.Instance) is { } instance &&
                !unlocked(instance)).DistinctBy(c => c.Instance).ToArray();
            if (choices.Length == 0) return null;
            var item = new CatalogQuest(DutyKey | level, $"副本解锁 · {name}", area, 0, actor, name, position,
                false, false, false, true, $"尚未解锁 {choices.Length} 项，当前可选项以现场菜单为准", "副本解锁")
            {
                DutyEventId = evt, IssuerLevel = level, AvailableIcon = DutyIcon, MarkerConfirmed = true,
                Expansion = place.Territory.ValueNullable?.ExVersion.RowId ?? 0
            };
            return new(item, evt, choices);
        }
    }
}
