using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using static LocalToolkit.JobGaugeOrder;

namespace LocalToolkit;

/// <summary>Snapshots contain identities only. Resolve a live addon again before every restore.</summary>
internal static unsafe class NativeUiLayers
{
    internal sealed record Move(string Name, Unit Target, Place OriginalPlace, int OriginalLayerIndex, uint DestinationDepth);

    // The two physical endpoints are independent of the preference protocol.
    // DrawOrderIndex and lifecycle callback order do not establish visual stacking.
    internal const uint DepthThree = 3;

    internal static bool MinimapShown(AtkUnitBase* map) =>
        map != null && map->IsVisible && map->Alpha != 0 && map->UiFlagsHideCount == 0 && map->NumBlockingAddons == 0 &&
        (map->VisibilityState & AtkUnitBaseVisibilityState.TransitionComplete) != 0 &&
        (map->AppliedVisibilityState & AtkUnitBaseVisibilityState.Hide) == 0;

    internal struct MinimapFrame
    {
        private Unit target;
        private uint depth;
        private int sequence, map, first, last;
        internal ushort ReferenceDraw { get; private set; }
        internal uint ReferenceDepth { get; private set; }
        internal bool HasMap(Unit unit, uint layer) => map != 0 && target == unit && depth == layer;
        internal bool HasReference => first != 0;
        internal bool EarlierHud(Unit unit, uint layer) => HasMap(unit, layer) && first != 0 && first < map;
        internal void Consider(in MinimapFrame frame)
        {
            if (frame.HasReference && (frame.map != 0 || map == 0) || !HasReference) this = frame;
        }

        internal void Record(Unit unit, uint layer, ushort draw, bool minimap)
        {
            if (unit.Address == 0 || unit.Id == 0 || draw == ushort.MaxValue) return;
            if (minimap)
            {
                target = unit;
                depth = layer;
                map = ++sequence;
            }
            else if (layer is QuickPanelOrder.Normal or 5)
            {
                // Only ordinary HUD names have a listener. A hotbar may
                // move to layer 5 without changing its identity.
                last = ++sequence;
                if (first != 0) return;
                first = last;
                ReferenceDepth = layer;
                ReferenceDraw = draw;
            }
        }

        internal bool? AfterHud(Unit unit, uint layer) =>
            !HasMap(unit, layer) || !HasReference ? null :
            map > last ? true : map < first ? false : null;
    }

    // Diagnostics only. No observed window or drawing index can veto placement.
    internal readonly record struct IndexAudit(int Later, int Earlier, int Unknown);
    internal static IndexAudit InspectIndices(Span<AtkUnitList> layers, AtkUnitBase* map)
    {
        int later = 0, earlier = 0, unknown = 0;
        var index = map->DrawOrderIndex;
        foreach (ref var layer in layers)
        {
            if (layer.Count > layer.Entries.Length) { unknown++; continue; }
            for (var i = 0; i < layer.Count; i++)
            {
                var peer = layer.Entries[i].Value;
                if (peer == null || peer == map || !peer->IsReady || !peer->IsVisible ||
                    peer->Alpha == 0 || peer->UiFlagsHideCount != 0) continue;
                var draw = peer->DrawOrderIndex;
                if (index == ushort.MaxValue || draw == ushort.MaxValue || draw == index) unknown++;
                else if (draw < index) earlier++;
                else later++;
            }
        }
        return new(later, earlier, unknown);
    }

    // Some HUD lists contain placeholders and siblings in transition. Only
    // resolve live neighbours on the requested layer. Never use a cached pointer.
    private static bool MapList(ref AtkUnitList layer, uint depth, Unit map, Span<Unit> items,
        out int count, out int position)
    {
        count = 0;
        position = -1;
        if (layer.Count > layer.Entries.Length || layer.Count > items.Length) return false;
        var entries = layer.Entries;
        for (var i = 0; i < layer.Count; i++)
        {
            var unit = entries[i].Value;
            if (unit == null) continue;
            if ((nint)unit == map.Address || unit->Id == map.Id)
            {
                if (position != -1 || (nint)unit != map.Address || unit->Id != map.Id ||
                    unit->DepthLayer != depth) return false;
                position = count;
            }
            if (unit->Id == 0 || unit->DepthLayer != depth) continue;
            items[count++] = new((nint)unit, unit->Id);
        }
        return true;
    }

    internal static bool LocateMinimap(Span<AtkUnitList> layers, Unit map, uint depth,
        out int source, out int position)
    {
        source = position = -1;
        if (map.Id == 0 || map.Address == 0) return false;
        for (var i = 0; i < layers.Length; ++i)
        {
            ref var layer = ref layers[i];
            if (layer.Count > layer.Entries.Length) return false;
            for (var j = 0; j < layer.Count; ++j)
            {
                var live = layer.Entries[j].Value;
                if ((nint)live != map.Address) continue;
                if (source >= 0 || live->Id != map.Id || live->DepthLayer != depth) return false;
                source = i;
                position = j;
            }
        }
        return source >= 0;
    }

    // A miss only requests full validation. A hidden or sparse slot cannot
    // cause a native write without MinimapPlacement checking both live lists.
    internal static bool AtMinimapEndpoint(Span<AtkUnitList> layers, Unit map, uint depth, bool top)
    {
        if (layers.IsEmpty || map.Id == 0 || map.Address == 0) return false;
        if (top)
            return TryBackLayer(layers.Length - 1, depth, out _) && AtEdge(ref layers[^1], map, depth, true);
        return depth == DepthThree &&
            (layers.Length > 3 && AtEdge(ref layers[3], map, depth, false) ||
             layers.Length > 2 && AtEdge(ref layers[2], map, depth, false));
    }

    private static bool AtEdge(ref AtkUnitList layer, Unit map, uint depth, bool first)
    {
        if (layer.Count == 0 || layer.Count > layer.Entries.Length) return false;
        var unit = layer.Entries[first ? 0 : layer.Count - 1].Value;
        return (nint)unit == map.Address && unit->Id == map.Id && unit->DepthLayer == depth;
    }

    internal static bool MinimapPlacement(Span<AtkUnitList> layers, Unit map, uint depth,
        bool top, out Move move, out Place destination, out bool placed)
    {
        move = null!;
        destination = default;
        placed = false;
        Span<Unit> items = stackalloc Unit[256];
        if (!LocateMinimap(layers, map, depth, out var source, out _) ||
            !TryBackLayer(source, depth, out var offset) ||
            !MapList(ref layers[source], depth, map, items, out var count, out var position) ||
            position < 0) return false;
        var original = Original(depth, items[..count], position);
        var target = top ? layers.Length - 1 : (int)(DepthThree - offset);
        var nextDepth = (uint)target + offset;
        if ((uint)target >= layers.Length ||
            !MapList(ref layers[target], nextDepth, map, items, out count, out var current) ||
            source != target && (layers[target].Count >= items.Length || current >= 0)) return false;
        var list = items[..count];
        // CN visual check: top is the first slot in the final list.
        // Bottom is the last slot at depth three, even without a visible peer.
        if (source == target && current == (top ? 0 : count - 1)) { placed = true; return true; }
        destination = top
            ? new(nextDepth, default, list.IsEmpty ? default : list[0])
            : new(nextDepth, list.IsEmpty ? default : list[^1], default);
        move = new("_NaviMap", map, original, source, nextDepth);
        return true;
    }

    // Hand off only primitive identity values across hot reloads, never references
    // to the old assembly. These numbers are compared, never dereferenced.
    internal static long[] PackMinimap(Move move, ushort parent) =>
        [(long)move.Target.Address, move.Target.Id, parent, move.OriginalLayerIndex, move.OriginalPlace.Layer,
         (long)move.OriginalPlace.Before.Address, move.OriginalPlace.Before.Id,
         (long)move.OriginalPlace.After.Address, move.OriginalPlace.After.Id, move.DestinationDepth];

    internal static Move? ResumeMinimap(Span<AtkUnitList> layers, Unit target, uint depth, ushort parent,
        long[]? data, bool adoptLegacy)
    {
        if (!LocateMinimap(layers, target, depth, out var source, out _) ||
            !TryBackLayer(source, depth, out var offset)) return null;
        var regular = (int)(QuickPanelOrder.Normal - offset);
        if ((uint)regular >= layers.Length) return null;
        if (data is { Length: 10 } && data[0] == (long)target.Address && data[1] == target.Id &&
            data[2] == parent && data[3] == regular && data[4] == QuickPanelOrder.Normal && data[9] == depth)
        {
            var place = new Place(QuickPanelOrder.Normal, new((nint)data[5], (ushort)data[6]),
                new((nint)data[7], (ushort)data[8]));
            return new("_NaviMap", target, place, regular, depth);
        }
        // Upgrade from builds without a reload hand-off: this CN addon's native
        // layer is 4. Never invent original neighbour IDs, or adopt on Original.
        if (!adoptLegacy || data != null || depth is not (DepthThree or 5 or 6) && source != layers.Length - 1) return null;
        return new("_NaviMap", target, new(QuickPanelOrder.Normal, default, default), regular, depth);
    }

    internal static bool MinimapRestore(Span<AtkUnitList> layers, Move move, out Place place)
    {
        place = default;
        var index = move.OriginalLayerIndex;
        var prior = move.OriginalPlace;
        Span<Unit> items = stackalloc Unit[256];
        if ((uint)index >= layers.Length || !TryBackLayer(index, prior.Layer, out var back) ||
            !LocateMinimap(layers, move.Target, move.DestinationDepth, out var source, out _) ||
            !TryBackLayer(source, move.DestinationDepth, out var actual) || actual != back ||
            !MapList(ref layers[index], prior.Layer, move.Target, items, out var count, out _) ||
            (source != index && layers[index].Count >= items.Length)) return false;
        var list = items[..count];
        place = new(prior.Layer, list.Contains(prior.Before) ? prior.Before : default,
            list.Contains(prior.After) ? prior.After : default);
        return true;
    }

    // Check only the two ordinary layers involved. Never follow a cached pointer or
    // use an unrelated unit as a reference for raising or restoring the panel.
    internal static bool CanChangeLayer(Span<AtkUnitList> layers, Unit panel, uint depth, uint target)
    {
        if (panel.Id == 0 || panel.Address == 0 ||
            (depth, target) is not ((QuickPanelOrder.Normal, QuickPanelOrder.Raised) or
                (QuickPanelOrder.Raised, QuickPanelOrder.Normal))) return false;
        var found = false;
        for (var offset = 0; offset <= 1; ++offset)
        {
            var src = (int)depth - offset;
            var dst = (int)target - offset;
            if (src >= layers.Length || dst >= layers.Length) continue;
            ref var source = ref layers[src];
            ref var destination = ref layers[dst];
            if (source.Count > source.Entries.Length || destination.Count > destination.Entries.Length) return false;
            for (var i = 0; i < source.Count; ++i)
            {
                var live = source.Entries[i].Value;
                if ((nint)live != panel.Address) continue;
                if (found || live->Id != panel.Id || live->DepthLayer != depth ||
                    destination.Count == destination.Entries.Length) return false;
                for (var j = 0; j < destination.Count; ++j)
                    if (destination.Entries[j].Value == null || destination.Entries[j].Value == live) return false;
                found = true;
            }
        }
        return found;
    }

    internal static bool FindLayer(Span<AtkUnitList> layers, uint depth, Unit target, Span<Unit> buffer,
        out int layerIndex, out int index)
    {
        index = -1;
        for (layerIndex = 0; layerIndex < layers.Length; layerIndex++)
        {
            if (!TryBackLayer(layerIndex, depth, out _) ||
                !ReadLayer(ref layers[layerIndex], depth, buffer, out _)) continue;
            index = buffer[..layers[layerIndex].Count].IndexOf(target);
            if (index >= 0) return true;
        }
        return false;
    }

    internal static bool ReadLayer(ref AtkUnitList layer, uint depth, Span<Unit> buffer, out int leadingGauges)
    {
        leadingGauges = 0;
        if (layer.Count > layer.Entries.Length || layer.Count > buffer.Length) return false;
        var entries = layer.Entries;
        for (var i = 0; i < layer.Count; i++)
        {
            var unit = entries[i].Value;
            if (unit == null || unit->Id == 0 || unit->DepthLayer != depth) return false;
            buffer[i] = new((nint)unit, unit->Id);
            if (i == leadingGauges && unit->Name.StartsWith("JobHud"u8)) leadingGauges++;
        }
        return true;
    }

    internal static bool RestoreOne(IGameGui gameGui, RaptureAtkUnitManager* manager, Move move)
    {
        var current = gameGui.GetAddonByName(move.Name);
        if (current.IsNull || !current.IsReady || current.Name != move.Name ||
            new Unit(current.Address, current.Id) != move.Target) return true;
        var addon = (AtkUnitBase*)current.Address;
        if (addon->DepthLayer != move.DestinationDepth) return true;

        var layers = manager->DepthLayers;
        var index = move.OriginalLayerIndex;
        var prior = move.OriginalPlace;
        Span<Unit> buffer = stackalloc Unit[256];
        if ((uint)index >= layers.Length ||
            !FindLayer(layers, move.DestinationDepth, move.Target, buffer, out var from, out _) ||
            !ReadLayer(ref layers[index], prior.Layer, buffer, out _) ||
            (from != index && layers[index].Count == buffer.Length)) return false;

        var layer = buffer[..layers[index].Count];
        return manager->SetAddonDepthLayerAndOrder(addon, prior.Layer, prior.PreviousId(layer), prior.NextId(layer));
    }
}
