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

    // Only world-space labels may be covered by a bottom minimap. Do not
    // mistake the target HUD, player bars or other similarly named UI for one.
    private static string? FieldLabel(ReadOnlySpan<byte> name) =>
        name.StartsWith("NamePlate\0"u8) ? "NamePlate" : name.StartsWith("_NamePlate\0"u8) ? "_NamePlate" :
        name.StartsWith("_TargetCursor\0"u8) ? "_TargetCursor" : name.StartsWith("_PopUpText\0"u8) ? "_PopUpText" : null;

    // The first slot is in front. Start behind depth three and step forward
    // over consecutive field labels only. Stop at the first real HUD sibling.
    // Hidden labels keep their place so a disappearing name cannot move the map.
    private static bool BottomBoundary(Span<AtkUnitList> layers, Unit map, uint offset,
        out uint depth, out Unit after, out int slot)
    {
        depth = DepthThree;
        after = default;
        slot = 0;
        for (uint level = DepthThree; level <= QuickPanelOrder.Normal; ++level)
        {
            var index = (int)(level - offset);
            if ((uint)index >= layers.Length) return level != DepthThree;
            ref var list = ref layers[index];
            var entries = list.Entries;
            if (list.Count > entries.Length) return false;
            if (level == DepthThree) slot = list.Count;
            for (int i = list.Count - 1; i >= 0; --i)
            {
                var unit = entries[i].Value;
                if (unit == null || unit->Id == 0 || unit->DepthLayer != level || (nint)unit == map.Address) continue;
                if (FieldLabel(unit->Name) == null) return true;
                depth = level;
                after = new((nint)unit, unit->Id);
                slot = i;
            }
        }
        return true;
    }

    // Only addon keys and physical positions, never player or combat text.
    internal static string MinimapLayerSample(Span<AtkUnitList> layers)
    {
        var result = new System.Text.StringBuilder();
        for (var i = 0; i < layers.Length; i++)
        {
            ref var layer = ref layers[i];
            if (layer.Count > layer.Entries.Length) continue;
            for (var j = 0; j < layer.Count; j++)
            {
                var unit = layer.Entries[j].Value;
                if (unit == null || unit->Id == 0) continue;
                var name = unit->Name;
                var key = FieldLabel(name) ?? (name.StartsWith("_NaviMap\0"u8) ? "_NaviMap" :
                    name.StartsWith("_MainCommand\0"u8) ? "_MainCommand" :
                    name.StartsWith("_ActionBar\0"u8) ? "_ActionBar" :
                    name.StartsWith("_PartyList\0"u8) ? "_PartyList" : null);
                if (key == null) continue;
                if (result.Length != 0) result.Append(' ');
                result.Append(key).Append('=').Append(unit->DepthLayer).Append('/').Append(i).Append('/').Append(j);
            }
        }
        return result.ToString();
    }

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
        if (depth is not (DepthThree or QuickPanelOrder.Normal)) return false;
        for (uint offset = 0; offset <= 1; ++offset)
        {
            if (!BottomBoundary(layers, map, offset, out var level, out _, out var slot) ||
                level != depth || slot == 0) continue;
            var live = layers[(int)(level - offset)].Entries[slot - 1].Value;
            if ((nint)live == map.Address && live->Id == map.Id && live->DepthLayer == level) return true;
        }
        return false;
    }

    private static bool AtEdge(ref AtkUnitList layer, Unit map, uint depth, bool first)
    {
        if (layer.Count == 0 || layer.Count > layer.Entries.Length) return false;
        var unit = layer.Entries[first ? 0 : layer.Count - 1].Value;
        return (nint)unit == map.Address && unit->Id == map.Id && unit->DepthLayer == depth;
    }

    // On CN a successful insertion after the last sibling can land at slot 1.
    // Repeating it cannot improve the position until this exact list changes.
    // Keep this separate from placement: slot 1 is not the requested endpoint.
    internal sealed class MinimapTail
    {
        private readonly int index;
        private readonly Unit[] order;

        private MinimapTail(int index, Unit[] order) => (this.index, this.order) = (index, order);

        internal static MinimapTail? AfterSubmission(Span<AtkUnitList> layers, Unit map, Place requested)
        {
            if (requested.Layer != DepthThree || requested.After != default || requested.Before == default ||
                !LocateMinimap(layers, map, DepthThree, out var index, out var slot) || slot != 1 ||
                !TryBackLayer(index, DepthThree, out _)) return null;
            ref var layer = ref layers[index];
            Span<Unit> entries = stackalloc Unit[256];
            if (layer.Count < 3 || !MapList(ref layer, DepthThree, map, entries, out var count, out _) ||
                count != layer.Count || entries[count - 1] != requested.Before) return null;
            for (var i = 0; i < count; i++)
                if (FieldLabel(layer.Entries[i].Value->Name) != null) return null;
            return new(index, entries[..count].ToArray());
        }

        internal bool Matches(Span<AtkUnitList> layers, Unit map, uint depth)
        {
            if (depth != DepthThree || map != order[1] || (uint)index >= layers.Length) return false;
            ref var layer = ref layers[index];
            if (layer.Count != order.Length) return false;
            for (var i = 0; i < order.Length; ++i)
            {
                var live = layer.Entries[i].Value;
                if ((nint)live != order[i].Address || live->Id != order[i].Id ||
                    live->DepthLayer != DepthThree || FieldLabel(live->Name) != null) return false;
            }
            return true;
        }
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
        var nextDepth = (uint)(layers.Length - 1) + offset;
        Unit after = default;
        if (!top && !BottomBoundary(layers, map, offset, out nextDepth, out after, out _)) return false;
        var target = (int)(nextDepth - offset);
        if ((uint)target >= layers.Length ||
            !MapList(ref layers[target], nextDepth, map, items, out count, out var current) ||
            source != target && (layers[target].Count >= items.Length || current >= 0)) return false;
        var list = items[..count];
        var boundary = after == default ? count : list.IndexOf(after);
        if (boundary < 0) return false;
        if (source == target && current == (top ? 0 : boundary - 1))
        {
            placed = true;
            destination = new(nextDepth, default, after);
            return true;
        }
        destination = top
            ? new(nextDepth, default, list.IsEmpty ? default : list[0])
            : new(nextDepth, boundary == 0 ? default : list[boundary - 1], after);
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

    internal static bool MinimapRestore(Span<AtkUnitList> layers, Move move, out Place place) =>
        MinimapRestore(layers, move, out place, out _);

    internal static bool MinimapRestore(Span<AtkUnitList> layers, Move move, out Place place, out bool aligned)
    {
        place = default;
        aligned = false;
        var index = move.OriginalLayerIndex;
        var prior = move.OriginalPlace;
        Span<Unit> items = stackalloc Unit[256];
        if ((uint)index >= layers.Length || !TryBackLayer(index, prior.Layer, out var back) ||
            !LocateMinimap(layers, move.Target, move.DestinationDepth, out var source, out _) ||
            !TryBackLayer(source, move.DestinationDepth, out var actual) || actual != back ||
            !MapList(ref layers[index], prior.Layer, move.Target, items, out var count, out var current) ||
            (source != index && layers[index].Count >= items.Length)) return false;
        var list = items[..count];
        place = new(prior.Layer, list.Contains(prior.Before) ? prior.Before : default,
            list.Contains(prior.After) ? prior.After : default);
        // The client prefers the next surviving sibling when both are given.
        aligned = current >= 0 && (place.After != default
            ? current + 1 < count && list[current + 1] == place.After
            : place.Before == default || current > 0 && list[current - 1] == place.Before);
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
