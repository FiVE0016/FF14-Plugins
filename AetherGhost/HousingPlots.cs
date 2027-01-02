using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Plugin.Services;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;

namespace LocalToolkit;

// The two halves of each ward have separate layout objects. Read the real
// exit spawn for every house, including 31–60, rather than rotating a marker.
internal static class HousingPlots
{
    private readonly record struct Plot(Vector3 Door, Vector3 Sign, uint Placard, Vector3? Street = null);
    private sealed record Stop(Vector3 Arrival, uint BaseId, Vector3 Position);
    private sealed record District(Plot[] Plots, Dictionary<uint, Stop> Shards);
    private static readonly ConditionalWeakTable<IDataManager, Dictionary<uint, District>> Cache = new();

    internal static Vector3? Entrance(IDataManager data, uint territory, int plot) =>
        Find(data, territory, plot)?.Door;

    // A housing entrance is spawned with the house. RoomExit is an outdoor
    // spawn, not a clickable object, so bind the live door only to an unambiguous
    // nearby parcel of this division. Never infer it from a placard.
    internal static bool MatchesDoor(IDataManager data, HousingAddress address, Vector3 position)
    {
        if (!address.Valid || Get(data, address.District.Zone) is not { } city ||
            !float.IsFinite(position.LengthSquared())) return false;
        var index = address.Plot - 1;
        var anchor = city.Plots[index].Door;
        var distance = Vector3.Distance(anchor, position);
        if (distance > 5 || MathF.Abs(position.Y - anchor.Y) > 1.6f) return false;
        int start = address.Division == 1 ? 0 : 30;
        for (int i = start; i < start + 30; ++i)
            if (i != index && Vector3.Distance(city.Plots[i].Door, position) < distance + 1) return false;
        return true;
    }

    // Optional street-side spawn by the placard. It does not signify arrival at the house.
    internal static Vector3? Street(IDataManager data, uint territory, int plot) =>
        Find(data, territory, plot)?.Street;

    internal static Vector3? Sign(IDataManager data, uint territory, int plot) =>
        Find(data, territory, plot)?.Sign;

    // A layout instance ID, not the shared EventObject base or a live object ID.
    internal static uint Placard(IDataManager data, uint territory, int plot) =>
        Find(data, territory, plot)?.Placard ?? 0;

    // HousingAethernet.Level points at a PopRange. The interactive shard is
    // an EventObject linked to the same HousingAethernet row through EObj.
    internal static Vector3? Shard(IDataManager data, uint territory, uint level) =>
        Get(data, territory)?.Shards.GetValueOrDefault(level)?.Arrival;

    internal static Vector3? ShardObject(IDataManager data, uint territory, uint level) =>
        Get(data, territory)?.Shards.GetValueOrDefault(level)?.Position;

    internal static uint ShardBase(IDataManager data, uint territory, uint level) =>
        Get(data, territory)?.Shards.GetValueOrDefault(level)?.BaseId ?? 0;

    private static Plot? Find(IDataManager data, uint territory, int plot) =>
        plot is >= 1 and <= 60 ? Get(data, territory)?.Plots[plot - 1] : null;

    private static District? Get(IDataManager data, uint territory)
    {
        if (territory is not (339 or 340 or 341 or 641 or 979)) return null;
        try
        {
            var districts = Cache.GetOrCreateValue(data);
            lock (districts)
            {
                if (!districts.TryGetValue(territory, out var district))
                {
                    if (Read(data, territory) is not { } loaded) return null;
                    districts[territory] = district = loaded;
                }
                return district;
            }
        }
        catch (Exception) { return null; } // Missing/incompatible layout: do not guess a destination.
    }

    private static District? Read(IDataManager data, uint territory)
    {
        if (data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory) is not
            { TerritoryIntendedUse.RowId: 13, IsPvpZone: false } area ||
            data.GetSubrowExcelSheet<HousingMapMarkerInfo>().GetRowOrDefault(territory) is not { Count: >= 60 } markers)
            return null;
        var bg = area.Bg.ToString();
        var split = bg.LastIndexOf('/');
        if (split <= 0 || data.GetFile<LgbFile>("bg/" + bg[..(split + 1)] + "planmap.lgb") is not { } layout)
            return null;

        // No foreign key points to the street layer. Keep it independent so that
        // missing, duplicate or malformed street records cannot invalidate RoomExit or shards.
        var prefix = territory == 341 ? "LVD_escape_" : "LVD_stackpop_";
        var first = prefix + "01";
        var second = prefix + "02";
        Dictionary<uint, LayerCommon.InstanceObject> objects = [];
        foreach (var layer in layout.Layers)
        {
            if (layer.Name == first || layer.Name == second) continue;
            foreach (var item in layer.InstanceObjects)
                if (item.AssetType is LayerEntryType.MapRange or LayerEntryType.PopRange or LayerEntryType.EventObject &&
                    !objects.TryAdd(item.InstanceId, item)) return null;
        }

        // LandSet row IDs are not territory IDs. Match the actual layout
        // references and verify the map and subdivision independently.
        var sets = data.GetExcelSheet<HousingLandSet>().Where(s => s.LandSet.Count == 60 &&
            objects.ContainsKey(s.LandSet[0].MapRange)).Take(2).ToArray();
        if (sets.Length != 1) return null;
        HashSet<uint> used = [];
        var plots = new Plot[60];
        for (var i = 0; i < plots.Length; ++i)
        {
            var parcel = sets[0].LandSet[i];
            var marker = markers[(ushort)i];
            if (marker.SubrowId != i || marker.Map.ValueNullable?.TerritoryType.RowId != territory ||
                (i < 30) != (marker.Map.RowId == area.Map.RowId) ||
                Point(parcel.MapRange, LayerEntryType.MapRange) is not { } center ||
                Point(parcel.RoomExit, LayerEntryType.PopRange) is not { } door ||
                Point(parcel.PlacardId, LayerEntryType.EventObject) is not { } sign ||
                objects[parcel.PlacardId].Object is not LayerCommon.EventInstanceObject { ParentData.BaseId: 2002736 })
                return null;
            // Marker elevation can describe a map layer many metres above the
            // street. Compare X/Z only. Arrival retains the spawn's exact Y.
            if (!(Vector2.DistanceSquared(new(center.X, center.Z), new(marker.X, marker.Z)) <= .01f) ||
                Vector2.DistanceSquared(new(center.X, center.Z), new(door.X, door.Z)) > 32 * 32 ||
                Vector2.DistanceSquared(new(center.X, center.Z), new(sign.X, sign.Z)) > 48 * 48 ||
                MathF.Abs(door.Y - sign.Y) > 4) return null;
            plots[i] = new(door, sign, parcel.PlacardId);
        }
        var stops = new Dictionary<uint, Stop>();
        var events = data.GetExcelSheet<EObj>();
        var crystals = objects.Values.Where(o => o.AssetType == LayerEntryType.EventObject &&
                o.Object is LayerCommon.EventInstanceObject)
            .Select(o => (o.InstanceId, ((LayerCommon.EventInstanceObject)o.Object).ParentData.BaseId))
            .ToLookup(o => events.GetRowOrDefault(o.BaseId)?.Data.RowId ?? 0);
        foreach (var node in data.GetExcelSheet<HousingAethernet>())
        {
            if (node.TerritoryType.RowId != territory || node.Level.RowId == 0) continue;
            var linked = crystals[node.RowId];
            if (linked.Count() != 1) continue;
            var crystal = linked.Single();
            if (Point(node.Level.RowId, LayerEntryType.PopRange) is { } arrival &&
                Point(crystal.InstanceId, LayerEntryType.EventObject) is { } position &&
                Vector3.DistanceSquared(arrival, position) <= 6 * 6)
                stops.Add(node.Level.RowId, new(arrival, crystal.BaseId, position));
        }
        var streetLayers = layout.Layers.Where(l => l.Name == first || l.Name == second).ToArray();
        var streetIds = streetLayers.SelectMany(l => l.InstanceObjects ?? []).ToLookup(o => o.InstanceId);
        BindStreet(first, 0);
        BindStreet(second, 30);
        return new(plots, stops);

        void BindStreet(string name, int offset)
        {
            var layers = streetLayers.Where(l => l.Name == name).ToArray();
            if (layers.Length != 1 || layers[0].InstanceObjects is not { Length: 30 } entries) return;
            Span<Vector3> points = stackalloc Vector3[30];
            for (var i = 0; i < points.Length; ++i)
            {
                var entry = entries[i];
                var id = entry.InstanceId;
                if (entry.AssetType != LayerEntryType.PopRange || id == 0 || objects.ContainsKey(id) ||
                    streetIds[id].Count() != 1) return;
                var p = entry.Transform.Translation;
                points[i] = new(p.X, p.Y, p.Z);
                if (!(points[i].LengthSquared() is > 0 and < 4096 * 4096)) return;
            }
            // Require agreement between the original order and an unambiguous
            // mutual nearest match. Publish a division only after checking every pair.
            for (var i = 0; i < points.Length; ++i)
            {
                var plot = plots[offset + i];
                var distance = Vector3.Distance(points[i], plot.Sign);
                if (distance is < 2 or > 8 || Vector3.Distance(points[i], plot.Door) is < 6 or > 25 ||
                    MathF.Abs(points[i].Y - plot.Door.Y) > 3) return;
                for (var j = 0; j < points.Length; ++j)
                    if (j != i && (Vector3.Distance(points[j], plot.Sign) < distance + 1 ||
                        Vector3.Distance(points[i], plots[offset + j].Sign) < distance + 1)) return;
            }
            for (var i = 0; i < points.Length; ++i)
                plots[offset + i] = plots[offset + i] with { Street = points[i] };
        }

        Vector3? Point(uint id, LayerEntryType kind)
        {
            if (id == 0 || !used.Add(id) || !objects.TryGetValue(id, out var item) || item.AssetType != kind)
                return null;
            var p = item.Transform.Translation;
            var value = new Vector3(p.X, p.Y, p.Z);
            return value.LengthSquared() is > 0 and < 4096 * 4096 ? value : null;
        }
    }
}
