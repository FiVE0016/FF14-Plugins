using System.Numerics;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using static LocalToolkit.PvpClientCompatibility;

namespace LocalToolkit;

// Framework-thread reads only. Diagnostics retain counts. The separate drawing path
// copies current map symbols, never objects, targets, or pointers into the game.
internal static unsafe class PvpFrontlineProbe
{
    internal const int Capacity = 48;
    private static readonly Version? StructsVersion = typeof(ContentDirector).Assembly.GetName().Version;

    // CN 2026.11.25. The FrontlineDirector marker writer and PopulateMapMarkers
    // both use the same block of 48 entries. It ends immediately before the
    // three base records. The API exposes only their common ContentDirector header.
    internal const int SlotStart = 0x2048, SlotEnd = 0x24C8;
    [StructLayout(LayoutKind.Sequential)]
    internal struct Slot
    {
        public ulong Key;
        public uint Icon;
        public float X, Y, Z;
    }

    internal readonly record struct Known(ulong ObjectKey, ulong CharacterKey, bool Enemy);

    // A key is only used for exact joins during construction of the displayed frame.
    // Never publish it as an entity ID: a map-only symbol is not a combat contact.
    internal readonly struct Marker(Vector2 world, uint iconId, ulong key = 0)
    {
        private readonly ulong matchKey = ValidKey(key) ? key : 0;
        internal Vector2 World { get; } = world;
        internal uint IconId { get; } = iconId;
        internal bool Matches(ulong objectKey, ulong characterKey = 0) =>
            matchKey != 0 && (matchKey == objectKey || matchKey == characterKey);
    }

    internal readonly record struct Counts(int Occupied, int Valid, int Enemy, int PublishedMatches,
        int Backing, int Published, int Current, int Points, int ByTerritory)
    {
        internal int Unconfirmed => Valid - Enemy;
    }

    // Shared by the director reader, published markers and map badge replacement.
    // Check the typed fields adjacent to the private slot and node data once per load.
    private static readonly bool MapLayout =
        sizeof(Slot) == 24 && SlotStart + Capacity * sizeof(Slot) == SlotEnd &&
        Matches<ContentDirector>(3376, (nameof(ContentDirector.ContentId), 736)) &&
        Matches<AgentMap>(83176, (nameof(AgentMap.EventMarkersPtrs), 208), (nameof(AgentMap.EventMarkers), 232),
            (nameof(AgentMap.CurrentTerritoryId), 23072), (nameof(AgentMap.CurrentMapId), 23076)) &&
        Matches<MapMarkerData>(80, (nameof(MapMarkerData.IconId), 16), (nameof(MapMarkerData.Position), 28),
            (nameof(MapMarkerData.MapId), 48), (nameof(MapMarkerData.TerritoryTypeId), 66)) &&
        Matches<AddonAreaMap>(2016, (nameof(AddonAreaMap.ComponentMap), 576), (nameof(AddonAreaMap.AreaMap), 936)) &&
        Matches<Atk2DAreaMap>(168, (nameof(Atk2DAreaMap.MarkerMemory), 144), (nameof(Atk2DAreaMap.MarkerMemorySize), 152)) &&
        Matches<Atk2DAreaMap.AreaMapMarker>(56, (nameof(Atk2DAreaMap.AreaMapMarker.NodeContainer), 0),
            (nameof(Atk2DAreaMap.AreaMapMarker.X), 20), (nameof(Atk2DAreaMap.AreaMapMarker.Y), 22)) &&
        Matches<AtkComponentMap>(1056, (nameof(AtkComponentMap.NumMarkersType0), 940),
            (nameof(AtkComponentMap.NumMarkersType4), 956), (nameof(AtkComponentMap.MarkerNodeContainerMemoryType0), 960),
            (nameof(AtkComponentMap.MarkerNodeContainerMemoryType4), 992)) &&
        Matches<MapMarkerNodeContainer>(136, ("Unk80", 128)) &&
        Matches<AddonNaviMap>(14992, (nameof(AddonNaviMap.NaviMap), 568)) &&
        Matches<Atk2DNaviMap>(4944, ("_naviMapMarkers", 80)) &&
        Matches<NaviMapMarker>(48, (nameof(NaviMapMarker.ComponentNode), 16),
            (nameof(NaviMapMarker.X), 36), (nameof(NaviMapMarker.Y), 38));

    internal static bool Supported(string? version) => SupportsLayout(version, StructsVersion) && MapLayout;

    // TerritoryType -> (Map, ContentFinderCondition.Content). Rival Wings,
    // Crystalline Conflict and arbitrary ContentDirectors must never reach the block.
    internal static (uint Map, uint Content) Expected(uint zone) => zone switch
    {
        376 or 1273 => (167, 0xA029),
        431 => (242, 0xA02C),
        554 => (296, 0xA02D),
        888 => (568, 0xA02E),
        1313 => (1119, 0xA02F),
        _ => default
    };

    private static bool ValidKey(ulong key) => key is not (0 or 0xE0000000 or uint.MaxValue or ulong.MaxValue);

    private static bool ValidPosition(in Slot slot) =>
        slot.Icon is > 0 and < 1_000_000 and not 60442 && float.IsFinite(slot.Y) &&
        Math.Abs(slot.X) <= 1024 && Math.Abs(slot.Z) <= 1024;

    private static bool Current(string? version, uint zone, ContentDirector* director, AgentMap* agent, out uint map)
    {
        var expected = Expected(zone);
        map = expected.Map;
        return map != 0 && Supported(version) && director != null && agent != null &&
            director->ContentId == expected.Content && agent->CurrentMapId == map &&
            PvpNativeMaps.MatchesTerritory(zone, agent->CurrentTerritoryId, map);
    }

    // Call only during the active duty, outside transfers. Read the source of the
    // native markers even when the big map's event list has stopped refreshing.
    // Never carry a slot across frames: the writer withdraws a symbol by clearing
    // its icon, and may leave its old key and coordinates in place.
    internal static bool TrySnapshot(string? version, uint zone, ContentDirector* director, AgentMap* agent,
        Span<Marker> destination, out int count)
    {
        count = 0;
        destination.Clear();
        if (destination.Length < Capacity || !Current(version, zone, director, agent, out _)) return false;
        var rows = new ReadOnlySpan<Slot>((byte*)director + SlotStart, Capacity);
        foreach (ref readonly var row in rows)
        {
            var slot = row;
            if (!ValidPosition(slot)) continue;
            var i = 0;
            // During a key move the same player can appear twice. Unknown keys
            // and distinct players on exactly the same point must remain separate.
            while (i < count && !destination[i].Matches(slot.Key)) i++;
            destination[i] = new(new(slot.X, slot.Z), slot.Icon, slot.Key);
            if (i == count) count++;
        }
        return true;
    }

    internal static bool TryMeasure(string? version, uint zone, ContentDirector* director, AgentMap* agent,
        ReadOnlySpan<Known> players, out Counts result)
    {
        result = default;
        if (!Current(version, zone, director, agent, out var map)) return false;

        Span<bool> listed = stackalloc bool[PvpFieldReader.MaxEvents];
        if (!PvpFieldReader.IndexPublished(agent, listed, out var count, out var published)) return false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int current = 0, points = 0, byTerritory = 0;
        for (var i = 0; i < count; i++)
        {
            if (!listed[i]) continue;
            ref readonly var row = ref agent->EventMarkers[i];
            var valid = PvpFieldReader.CurrentEvent(zone, map, row, now);
            if (valid) current++;
            listed[i] = valid && row.Radius == 0;
            if (listed[i])
            {
                points++;
                if (row.MapId == 0) byTerritory++;
            }
        }

        if (players.Length > 72) return false;
        Span<bool> accounted = stackalloc bool[players.Length];
        accounted.Clear();
        var rows = new ReadOnlySpan<Slot>((byte*)director + SlotStart, Capacity);
        int occupied = 0, validSlots = 0, enemies = 0, matches = 0;
        for (var n = 0; n < rows.Length; n++)
        {
            ref readonly var slot = ref rows[n];
            if (slot.Icon == 0) continue;
            occupied++;
            if (!ValidPosition(slot)) continue;
            validSlots++;

            // The game can show positions without any corresponding loaded character.
            // Never guess allegiance from marker colour, icon number or proximity.
            if (ValidKey(slot.Key))
            {
                for (var i = 0; i < players.Length; i++)
                {
                    ref readonly var actor = ref players[i];
                    if (accounted[i] || !actor.Enemy || actor.ObjectKey != slot.Key && actor.CharacterKey != slot.Key)
                        continue;
                    // An update across two slots cannot confirm the same character twice.
                    accounted[i] = true;
                    enemies++;
                    break;
                }
            }

            // Cross-check before marker de-duplication. One published event may
            // satisfy at most one slot, even if many players share a location.
            for (var i = 0; i < count; i++)
            {
                if (!listed[i]) continue;
                ref readonly var row = ref agent->EventMarkers[i];
                if (row.IconId != slot.Icon || row.MapId != 0 || row.LevelId != 0 ||
                    Vector2.DistanceSquared(new(slot.X, slot.Z), new(row.Position.X, row.Position.Z)) > .01f)
                    continue;
                listed[i] = false;
                matches++;
                break;
            }
        }
        result = new(occupied, validSlots, enemies, matches, count, published, current, points, byTerritory);
        return true;
    }
}
