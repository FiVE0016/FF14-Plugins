using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

internal readonly record struct PvpFieldMarker(Vector2 World, uint IconId, uint SecondaryIconId, float Radius,
    PvpRadarTeam Team, uint EntityId, bool Dead)
{
    internal bool Person { get; init; }
    internal bool Published { get; init; }
    // One slot can coincide with another slot, an objective or a nearby player.
    internal bool FromSlot { get; init; }
    internal uint Tint { get; init; }
}

// Supplemental map information only. The framework thread copies coordinates and icons on
// the slower map tick. None of these entries can become a combat target or a radar contact.
internal static unsafe class PvpFieldReader
{
    internal static PvpFieldMarker[] Read(uint zone, uint selfId, PvpRadarTeam ownTeam,
        ReadOnlySpan<PvpAwareness.Contact> loaded, bool areaLive, bool miniLive, PvpMapDots? dots = null)
    {
        if (!Large(zone) || !ValidId(selfId)) return [];
        var seen = new HashSet<uint>(loaded.Length + 24) { selfId };
        foreach (ref readonly var player in loaded) seen.Add(player.Id);
        var ui = UIModule.Instance();
        return Collect(zone, selfId, ownTeam, seen, GroupManager.StaticAddressPointers.pInstance,
            AgentMap.Instance(), ui == null ? null : ui->GetUI3DModule(), areaLive, miniLive, dots);
    }

    private static bool Large(uint zone) => PvpMapSheet.Find(zone) is { IsLargeBattle: true };
    private static bool ValidId(uint id) => id is not (0 or 0xE0000000 or uint.MaxValue);
    private static bool ValidPosition(Vector2 p) => Math.Abs(p.X) <= 1024 && Math.Abs(p.Y) <= 1024;
    private static bool ValidIcon(uint id) => id is > 0 and < 1_000_000 and not 60442; // place name anchor

    private static PvpFieldMarker[] Snapshot(uint zone, uint selfId, PvpRadarTeam ownTeam,
        HashSet<uint> seen, GroupManager* group, AgentMap* agent, UI3DModule* scene) =>
        Collect(zone, selfId, ownTeam, seen, group, agent, scene, true, true);

    // AgentMap keeps its last event rows when the world map closes. A current
    // territory alone is insufficient evidence that a cached point is still live.
    internal static PvpFieldMarker[] Collect(uint zone, uint selfId, PvpRadarTeam ownTeam,
        HashSet<uint> seen, GroupManager* group, AgentMap* agent, UI3DModule* scene, bool areaLive, bool miniLive,
        PvpMapDots? dots = null)
    {
        if (!Large(zone) || !ValidId(selfId)) return [];
        var field = new List<PvpFieldMarker>(48);
        if (group != null) AddAllies(field, zone, selfId, ownTeam, seen, ref group->MainGroup, dots);
        if (agent == null || agent->CurrentMapId == 0 ||
            !PvpNativeMaps.MatchesTerritory(zone, agent->CurrentTerritoryId, agent->CurrentMapId))
            return field.ToArray();

        // The selected map can be another territory, even while the minimap still tracks us.
        // Invert API 15's AddMapMarker/AddMiniMapMarker before projecting north-up X/Z.
        var icons = new List<PvpFieldMarker>();
        if (areaLive && agent->SelectedMapId == agent->CurrentMapId &&
            PvpNativeMaps.MatchesTerritory(zone, agent->SelectedTerritoryId, agent->SelectedMapId) &&
            agent->SelectedOffsetX == agent->CurrentOffsetX && agent->SelectedOffsetY == agent->CurrentOffsetY &&
            agent->SelectedMapSizeFactor == agent->CurrentMapSizeFactor)
        {
            var area = agent->MapMarkers;
            foreach (ref readonly var entry in area[..Math.Min(area.Length, agent->MapMarkerCount)])
                AddIcon(icons, entry.MapMarker, agent->SelectedMapSizeFactorFloat);
            PvpBattlefield.AddLayer(field, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(icons));
            icons.Clear();
            var temporary = agent->TempMapMarkers;
            foreach (ref readonly var entry in temporary[..Math.Min(temporary.Length, agent->TempMapMarkerCount)])
                AddIcon(icons, entry.MapMarker, agent->SelectedMapSizeFactorFloat);
            PvpBattlefield.AddLayer(field, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(icons));
            icons.Clear();
        }
        if (miniLive)
        {
            var mini = agent->MiniMapMarkers;
            foreach (ref readonly var entry in mini[..Math.Min(mini.Length, agent->MiniMapMarkerCount)])
                AddIcon(icons, entry.MapMarker, 1);
            PvpBattlefield.AddLayer(field, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(icons));
            icons.Clear();
        }
        if (scene != null)
        {
            AddMapObjects(field, agent->CurrentMapId, scene, seen);
            AddMapMembers(field, agent->CurrentMapId, scene, seen, ownTeam);
        }
        if (areaLive) AddAreas(field, zone, agent);
        return field.ToArray();
    }

    private static void AddAllies(List<PvpFieldMarker> field, uint zone, uint selfId, PvpRadarTeam team,
        HashSet<uint> seen, ref GroupManager.Group group, PvpMapDots? dots)
    {
        // Require a current local member before trusting remote slots, especially on duty exit.
        var party = group.PartyMembers;
        if (group.MemberCount == 0 || group.MemberCount > party.Length) return;
        party = party[..group.MemberCount];
        var joined = false;
        foreach (ref readonly var slot in party)
            if (slot.EntityId == selfId && (slot.TerritoryType == zone || slot.TerritoryType == 0)) joined = true;
        if (!joined) return;
        AddMembers(party);
        // 3 groups of 8 in Frontline, 6 groups of 4 in Rival Wings. Exclude unused trailing slots.
        if (group.IsAlliance) AddMembers(group.AllianceMembers[..(group.IsSmallGroupAlliance ? 20 : 16)]);

        void AddMembers(ReadOnlySpan<PartyMember> members)
        {
            foreach (ref readonly var member in members)
            {
                if (!ValidId(member.EntityId) || member.EntityId == selfId ||
                    member.TerritoryType != 0 && member.TerritoryType != zone) continue;
                var world = new Vector2(member.Position.X, member.Position.Z);
                if (!ValidPosition(world) || world == Vector2.Zero && member.MaxHP == 0) continue;
                if (!seen.Add(member.EntityId))
                {
                    dots?.SourcePosition(member.EntityId, world);
                    continue;
                }
                field.Add(new(world, 0, 0, 0, team, member.EntityId, member.MaxHP > 0 && member.CurrentHP == 0)
                    { Person = true });
            }
        }
    }

    private static void AddIcon(List<PvpFieldMarker> field, in MapMarkerBase marker, float factor)
    {
        if (marker.SubtextOrientation is 0 or >= 12) factor = 1;
        if (!float.IsFinite(factor) || factor <= 0) return;
        var world = new Vector2(marker.X, marker.Y) / (16 * factor);
        var primary = ValidIcon(marker.IconId) ? marker.IconId : 0;
        var secondary = ValidIcon(marker.SecondaryIconId) ? marker.SecondaryIconId : 0;
        if (primary == 0) (primary, secondary) = (secondary, 0);
        if (primary == 0 || !ValidPosition(world)) return;
        field.Add(new(world, primary, secondary, 0, PvpRadarTeam.Unknown, 0, false));
    }

    // Only the UI's map list, never the complete object table or nameplate list.
    private static void AddMapObjects(List<PvpFieldMarker> field, uint mapId, UI3DModule* scene, HashSet<uint> seen)
    {
        var entries = scene->MapObjectInfoPointers;
        if ((uint)scene->MapObjectInfoCount > entries.Length) return;
        var objects = scene->ObjectInfos;
        fixed (UI3DModule.ObjectInfo* first = objects)
        foreach (var entry in entries[..scene->MapObjectInfoCount])
        {
            var info = entry.Value;
            if (info < first || info >= first + objects.Length || info->MapId != mapId ||
                !ValidIcon(info->IconId) || info->GameObject == null) continue;
            var obj = info->GameObject;
            var world = new Vector2(obj->Position.X, obj->Position.Z);
            if (!ValidPosition(world)) continue;
            var person = obj->ObjectKind == ObjectKind.Pc;
            if (person && (!ValidId(obj->EntityId) || !seen.Add(obj->EntityId)))
            {
                var duplicate = Matching(field, world, info->IconId);
                if (duplicate >= 0 && !field[duplicate].Person) field.RemoveAt(duplicate);
                continue;
            }
            AddNative(field, new(world, info->IconId, 0, 0, PvpRadarTeam.Unknown, person ? obj->EntityId : 0, false)
                { Person = person });
        }
    }

    private static void AddMapMembers(List<PvpFieldMarker> field, uint mapId, UI3DModule* scene,
        HashSet<uint> seen, PvpRadarTeam team)
    {
        var entries = scene->MemberInfoPointers;
        var members = scene->MemberInfos;
        if ((uint)scene->MemberInfoCount > entries.Length) return;
        fixed (UI3DModule.MemberInfo* first = members)
        foreach (var entry in entries[..scene->MemberInfoCount])
        {
            var info = entry.Value;
            if (info < first || info >= first + members.Length ||
                ((byte*)info - (byte*)first) % sizeof(UI3DModule.MemberInfo) != 0 ||
                info->MapId != mapId || !ValidIcon(info->IconId) || info->BattleChara == null) continue;
            var member = info->BattleChara;
            if (member->ObjectKind != ObjectKind.Pc || !ValidId(member->EntityId)) continue;
            var at = new Vector2(member->Position.X, member->Position.Z);
            if (!ValidPosition(at) || !seen.Add(member->EntityId)) continue;
            AddNative(field, new(at, info->IconId, 0, 0, team, member->EntityId, false) { Person = true });
        }
    }

    // Both native lists quantize positions in sixteenths of a metre. Do not merge
    // different icons at the same location or two distinct players standing together.
    private static int Matching(List<PvpFieldMarker> field, Vector2 world, uint icon)
    {
        for (var i = 0; i < field.Count; i++)
            if (field[i].IconId == icon && Vector2.DistanceSquared(field[i].World, world) <= .01f) return i;
        return -1;
    }

    private static void AddNative(List<PvpFieldMarker> field, PvpFieldMarker item)
    {
        var i = Matching(field, item.World, item.IconId);
        if (i < 0 || field[i].Person && item.Person && field[i].EntityId != item.EntityId)
            field.Add(item);
        else if (item.Person) field[i] = item with { SecondaryIconId = field[i].SecondaryIconId };
        else if (field[i].SecondaryIconId == 0 && item.SecondaryIconId != 0)
            field[i] = field[i] with { SecondaryIconId = item.SecondaryIconId };
    }

    // Index the actual display list, not every row still in the backing store. Compare
    // addresses only. Never dereference a nested event pointer, even for diagnostics.
    internal const int MaxEvents = 512;
    internal static bool IndexPublished(AgentMap* agent, Span<bool> listed, out int count, out int publications)
    {
        count = publications = 0;
        if (agent == null) return false;
        ref var events = ref agent->EventMarkers;
        ref var published = ref agent->EventMarkersPtrs;
        if (events.First > events.Last || events.Last > events.End ||
            events.First == null && events.Last != null || events.LongCount is < 0 or > MaxEvents ||
            published.First > published.Last || published.Last > published.End ||
            published.First == null && published.Last != null || published.LongCount is < 0 or > MaxEvents) return false;
        count = events.Count;
        if (listed.Length < count || events.First + count != events.Last ||
            published.First + published.Count != published.Last) return false;
        listed[..count].Clear();
        for (var j = 0; j < published.Count; j++)
        {
            var ptr = published[j].Value;
            if (ptr < events.First || ptr >= events.Last) continue;
            var index = (int)(ptr - events.First);
            if (events.First + index != ptr || listed[index]) continue;
            listed[index] = true;
            publications++;
        }
        return true;
    }

    internal static bool CurrentEvent(uint zone, uint map, in MapMarkerData entry, long now)
    {
        // FrontlineDirector emits a point with MapId=0, TerritoryTypeId=current and
        // Radius=0. These identify a location without claiming any capture area.
        return ValidIcon(entry.IconId) && (entry.MapId != 0 || entry.TerritoryTypeId != 0) &&
            (entry.MapId == 0 || entry.MapId == map) &&
            (entry.TerritoryTypeId == 0 || PvpNativeMaps.MatchesTerritory(zone, entry.TerritoryTypeId, map)) &&
            (entry.EndTimestamp <= 0 || entry.EndTimestamp > now) && entry.Radius is >= 0 and <= 1024 &&
            ValidPosition(new(entry.Position.X, entry.Position.Z)) && float.IsFinite(entry.Position.Y);
    }

    internal static bool BaseIcon(uint icon) => icon is >= 60572 and <= 60574 or >= 60597 and <= 60599;

    private static void AddAreas(List<PvpFieldMarker> field, uint zone, AgentMap* agent)
    {
        Span<bool> listed = stackalloc bool[MaxEvents];
        if (!IndexPublished(agent, listed, out var count, out _) || count == 0) return;
        ref var events = ref agent->EventMarkers;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var publishedPoints = new List<PvpFieldMarker>();
        for (var n = 0; n < count; n++)
        {
            ref readonly var entry = ref events[n];
            if (!CurrentEvent(zone, agent->CurrentMapId, entry, now)) continue;
            var world = new Vector2(entry.Position.X, entry.Position.Z);
            var radius = entry.Radius;
            // A published crest inside its surveyed spawn can supply a team,
            // even if the UI did not allocate a visible marker component.
            if (listed[n] && PvpBaseZones.IsBaseIcon(zone, entry.IconId, world))
            {
                publishedPoints.Add(new(world, entry.IconId, 0, 0, PvpRadarTeam.Unknown, 0, false));
                continue;
            }
            if (listed[n] && radius == 0 && !BaseIcon(entry.IconId) &&
                !(zone == 888 && entry.IconId is >= 60585 and <= 60596))
            {
                publishedPoints.Add(new(world, entry.IconId, 0, 0, PvpRadarTeam.Unknown, 0, false));
                continue;
            }
            var i = Matching(field, world, entry.IconId);
            if (i >= 0)
            {
                if (!field[i].Person && radius > 0) field[i] = field[i] with { Radius = radius };
                continue;
            }

            // CN Frontline03.OvooData explicitly identifies three sets of four
            // public Ovoo icons. No inference from colour, event state or terrain.
            var ovoo = zone == 888 && agent->CurrentMapId == 568 && entry.IconId is >= 60585 and <= 60596;
            if (BaseIcon(entry.IconId) || !listed[n] && (!ovoo || agent->EventMarkersPtrs.Count != 0)) continue;
            // A location alone never implies a player, side, capture area or combat target.
            // Co-located points with different icons remain independent of the site.
            // A directly rendered owner icon takes precedence on an update boundary.
            var occupied = false;
            foreach (var site in field)
                if (!site.Person && (!ovoo || site.IconId is >= 60585 and <= 60596) &&
                    Vector2.DistanceSquared(site.World, world) <= .01f)
                { occupied = true; break; }
            if (!occupied) field.Add(new(world, entry.IconId, 0, radius, PvpRadarTeam.Unknown, 0, false));
        }
        PvpBattlefield.AddLayer(field, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(publishedPoints));
    }
}
