using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace LocalToolkit;

// Called on the UI thread after PvpNativeMaps.Area accepted the active map. No
// game pointer, tooltip, name or actor identity is retained in the result.
internal static unsafe class PvpPublishedMap
{
    // The caller checks the live territory, selected map and projection. All eight
    // large battlefields in this build have factor 100 and X/Y offsets of zero.
    // Both map widgets store positions in sixteenths of a metre, before clipping,
    // rotation and zoom. Never invert an icon's screen rectangle to locate a player.
    private static bool World(short x, short y, out Vector2 world)
    {
        world = new Vector2(x, y) / 16;
        return MathF.Abs(world.X) <= 1024 && MathF.Abs(world.Y) <= 1024;
    }

    // Skip location labels, the separately projected player flag and the native
    // ownership halos. A map illustration is not a field a player can capture.
    private static bool Symbol(uint id) =>
        id is > 0 and < 1_000_000 and not (60442 or 60561 or 60409 or 60410 or 60411 or 60495 or 60496 or 60497);

    private static bool Live(AtkUnitBase* unit) =>
        unit != null && unit->IsReady && unit->IsVisible && unit->Alpha != 0 && unit->UiFlagsHideCount == 0 &&
        unit->NumBlockingAddons == 0 && (unit->VisibilityState & AtkUnitBaseVisibilityState.TransitionComplete) != 0 &&
        (unit->AppliedVisibilityState & AtkUnitBaseVisibilityState.Hide) == 0 &&
        unit->RootNode != null && PvpNativeMaps.Visible(unit->RootNode);

    private static bool Active(AtkComponentNode* marker, AtkComponentNode* pin) =>
        marker != null && marker != pin && (ushort)marker->Type >= 1000 &&
        PvpNativeMaps.Visible(&marker->AtkResNode) && marker->Component != null && marker->Component->OwnerNode == marker;

    internal static PvpFieldMarker[] ReadMini(AddonNaviMap* window, string? version)
    {
        if (!PvpFrontlineProbe.Supported(version) || sizeof(NaviMapMarker) != 48 ||
            window == null || !Live(&window->AtkUnitBase)) return [];
        var result = new List<PvpFieldMarker>(32);
        foreach (ref readonly var item in window->NaviMap.NaviMapMarkers)
        {
            var main = Symbol(item.IconId) ? item.IconId : 0;
            var second = Symbol(item.SecondaryIconId) ? item.SecondaryIconId : 0;
            if (main == 0) (main, second) = (second, 0);
            if (main == 0 || !World(item.X, item.Y, out var world) ||
                !Active(item.ComponentNode, window->NaviMap.PlayerPin)) continue;
            result.Add(new(world, main, second == main ? 0 : second, 0, PvpRadarTeam.Unknown, 0, false)
                { Published = true, Tint = uint.MaxValue });
        }
        return result.ToArray();
    }

    private static bool InPool(MapMarkerNodeContainer* item, MapMarkerNodeContainer* pool, uint length, byte type) =>
        pool != null && length is > 0 and <= 301 && item >= pool && item - pool < length &&
        ((byte*)item - (byte*)pool) % sizeof(MapMarkerNodeContainer) == 0 && ((byte*)item)[128] == type;

    // The API 15 container exposes its pool tag but not its owning component.
    // CN 2026.11.25 uses the same component field as PvpMapImageLease.AreaBadges.
    // Check pool ownership, alignment and type before inspecting the container.
    private static AtkComponentNode* Component(AtkComponentMap* map, MapMarkerNodeContainer* entry)
    {
        if (entry == null ||
            !InPool(entry, map->MarkerNodeContainerMemoryType0, map->NumMarkersType0, 0) &&
            !InPool(entry, map->MarkerNodeContainerMemoryType1, map->NumMarkersType1, 1) &&
            !InPool(entry, map->MarkerNodeContainerMemoryType2, map->NumMarkersType2, 2) &&
            !InPool(entry, map->MarkerNodeContainerMemoryType3, map->NumMarkersType3, 3) &&
            !InPool(entry, map->MarkerNodeContainerMemoryType4, map->NumMarkersType4, 4)) return null;
        return *(AtkComponentNode**)((byte*)entry + 112);
    }

    internal static PvpFieldMarker[] ReadArea(AddonAreaMap* window, PvpNativeArea area, Vector2 origin, string? version)
    {
        if (!PvpFrontlineProbe.Supported(version) || sizeof(MapMarkerNodeContainer) != 136 ||
            sizeof(Atk2DAreaMap.AreaMapMarker) != 56 || window == null || !Live(&window->AtkUnitBase) ||
            !float.IsFinite(origin.LengthSquared()) || !float.IsFinite(area.Projection.PixelsPerMeter) ||
            !(area.Projection.PixelsPerMeter > 0 && area.Min.X < area.Max.X && area.Min.Y < area.Max.Y)) return [];
        var map = window->ComponentMap;
        if (map == null || map->OwnerNode == null || !PvpNativeMaps.Visible(&map->OwnerNode->AtkResNode) ||
            window->AreaMap.ComponentMap != null && window->AreaMap.ComponentMap != map ||
            window->AreaMap.MarkerMemory == null || window->AreaMap.MarkerMemorySize is 0 or > 301) return [];
        var result = new List<PvpFieldMarker>(64);
        foreach (ref readonly var item in window->AreaMap.Markers)
        {
            if (!World(item.X, item.Y, out var world)) continue;
            var marker = Component(map, item.NodeContainer);
            if (!Active(marker, window->AreaMap.PlayerPin)) continue;
            var objects = marker->Component->UldManager.Objects;
            if (objects == null || objects->NodeCount is <= 0 or > 64 || objects->NodeList == null) continue;
            // The native ULD object table includes the actual dynamic icon nodes.
            // Duplicate images of one symbol in this container are decorative.
            // Distinct slots at the same position must survive independently.
            var start = result.Count;
            for (var i = 0; i < objects->NodeCount; i++)
            {
                var image = objects->NodeList[i];
                if (image == null || image->Type != NodeType.Image || !PvpNativeMaps.Visible(image)) continue;
                var icon = Icon((AtkImageNode*)image);
                if (!Symbol(icon)) continue;
                var j = start;
                while (j < result.Count && result[j].IconId != icon) j++;
                if (j < result.Count) continue;
                result.Add(new(world, icon, 0, 0, PvpRadarTeam.Unknown, 0, false)
                    { Published = true, Tint = Tint(image) });
            }
        }
        return result.ToArray();
    }

    internal static PvpFieldMarker[] Read(AddonAreaMap* window, PvpNativeArea area, Vector2 origin)
    {
        if (window == null || !window->IsReady || !window->IsVisible || window->Alpha == 0 ||
            !float.IsFinite(origin.LengthSquared()) || !float.IsFinite(area.Projection.PixelsPerMeter) ||
            !(area.Projection.PixelsPerMeter > 0 && area.Min.X < area.Max.X && area.Min.Y < area.Max.Y)) return [];
        var map = window->ComponentMap;
        if (map == null || map->OwnerNode == null || !PvpNativeMaps.Visible(&map->OwnerNode->AtkResNode)) return [];
        ref var uld = ref map->UldManager;
        var root = uld.RootNode;
        if (root == null || !PvpNativeMaps.Visible(root)) return [];

        var markers = new List<PvpFieldMarker>(32);
        var visited = new HashSet<nint>();
        // In areamap.uld the map is component 1005. The base map, discovery
        // texture and view cone are its own images. Only enter child components.
        if (uld.NodeList != null && uld.NodeListCount <= 1024 &&
            (uld.NodeListSize == 0 || uld.NodeListCount <= uld.NodeListSize))
            for (var i = 0; i < uld.NodeListCount; i++) Visit(uld.NodeList[i]);

        // Dynamic marker clones can be attached after the ULD node list is built.
        for (var direction = 0; direction < 2; direction++)
        {
            var child = root->ChildNode;
            for (var i = 0; child != null && i < 1024; i++)
            {
                if (child->ParentNode != root) break;
                Visit(child);
                child = direction == 0 ? child->PrevSiblingNode : child->NextSiblingNode;
            }
        }

        // NodeContainer has no public image fields in API 15. Use the typed
        // duplicate list instead and reject detached templates or stale owners.
        var copies = uld.DuplicateObjectsList;
        if (copies.Count is > 0 and <= 128 && copies.Start != null)
        {
            var list = copies.GetEnumerator();
            var budget = 1024;
            for (var i = 0; i < copies.Count && budget > 0 && list.MoveNext(); i++)
            {
                var group = list.Current.Value;
                if (group == null || group->NodeList == null || group->NodeCount > budget) continue;
                budget -= (int)group->NodeCount;
                for (var j = 0; j < group->NodeCount; j++) Visit(&group->NodeList[j].AtkResNode);
            }
        }
        return markers.ToArray();

        void Visit(AtkResNode* node)
        {
            // API 15 stores the ULD component ID (>= 1000) in Type. Only
            // GetNodeType() normalizes it to NodeType.Component (10000).
            if (node == null || (ushort)node->Type < 1000 || node->ParentNode != root ||
                !PvpNativeMaps.Visible(node) || !visited.Add((nint)node)) return;
            var marker = (AtkComponentNode*)node;
            if (marker == window->AreaMap.PlayerPin || marker == map->MarkerTemplate2 ||
                marker == map->MarkerTemplate3 || marker == map->MarkerTemplate4 || marker == map->MarkerTemplate5 ||
                marker == map->MarkerTemplate6 || marker == map->MarkerTemplate8) return;
            var component = marker->Component;
            if (component == null || component->OwnerNode != marker) return;
            ref var contents = ref component->UldManager;
            if (contents.RootNode == null || contents.NodeList == null || contents.NodeListCount > 64 ||
                contents.NodeListSize != 0 && contents.NodeListCount > contents.NodeListSize) return;
            for (var j = 0; j < contents.NodeListCount; j++)
            {
                var image = contents.NodeList[j];
                if (image == null || image->Type != NodeType.Image || !Shown(image, contents.RootNode) ||
                    !PvpNativeMaps.Bounds(image, out var top, out var size, out _)) continue;
                var icon = Icon((AtkImageNode*)image);
                if (icon is 0 or 60442 or 60561) continue; // place name anchor and the separately drawn user flag
                var center = origin + top + size * .5f;
                var world = area.Projection.World(center);
                if (!(MathF.Abs(world.X) <= 1024 && MathF.Abs(world.Y) <= 1024)) continue;
                // CN textures 60409–11 and 60495–97 are translucent circular
                // overlays. Preserve the complete texture footprint including its
                // soft edge. Ordinary 32px symbols do not imply a capture radius.
                var circle = icon is 60409 or 60410 or 60411 or 60495 or 60496 or 60497;
                var edge = circle ? size.X * .5f : 0;
                if (center.X + edge < area.Min.X || center.Y + edge < area.Min.Y ||
                    center.X - edge > area.Max.X || center.Y - edge > area.Max.Y) continue;
                var radius = circle && MathF.Abs(size.X - size.Y) < .5f
                    ? size.X * .5f / area.Projection.PixelsPerMeter : 0;
                if (radius > 1024 || circle && radius == 0) continue;
                var item = new PvpFieldMarker(world, icon, 0, radius, PvpRadarTeam.Unknown, 0, false)
                    { Published = true, Tint = Tint(image) };
                if (markers.Count < 512 && !markers.Contains(item)) markers.Add(item);
            }
        }
    }

    private static bool Shown(AtkResNode* image, AtkResNode* root)
    {
        for (var i = 0; i < 12 && image != null; i++, image = image->ParentNode)
        {
            if (!PvpNativeMaps.Visible(image)) return false;
            if (image == root) return true;
        }
        return false;
    }

    private static uint Icon(AtkImageNode* node)
    {
        var parts = node->PartsList;
        if (parts == null || parts->Parts == null || parts->PartCount > 4096 || node->PartId >= parts->PartCount) return 0;
        var asset = parts->Parts[node->PartId].UldAsset;
        if (asset == null || asset->AtkTexture.TextureType != TextureType.Resource) return 0;
        var resource = asset->AtkTexture.Resource;
        if (resource == null) return 0;
        if (resource->IconId is > 0 and < 1_000_000) return resource->IconId;
        var file = resource->TexFileResourceHandle;
        if (file == null || file->FileName.Length is 0 or > 260) return 0;
        return IconPath(file->FileName.AsSpan());
    }

    // A direct game icon path can have a language subdirectory or an HD suffix.
    // Atlas parts, map tiles and arbitrary disk paths are never interpreted as icons.
    private static uint IconPath(ReadOnlySpan<byte> path)
    {
        if (!path.StartsWith("ui/icon/"u8) || !path.EndsWith(".tex"u8)) return 0;
        var digits = path[(path.LastIndexOf((byte)'/') + 1)..^4];
        if (digits.EndsWith("_hr1"u8)) digits = digits[..^4];
        if (digits.Length != 6) return 0;
        var id = 0u;
        foreach (var value in digits)
        {
            if (value is < (byte)'0' or > (byte)'9') return 0;
            id = id * 10 + value - '0';
        }
        return id;
    }

    private static uint Tint(AtkResNode* node)
    {
        // ULD multipliers are percentages. Preserve the displayed tint without
        // assigning a faction based on a particular customer's colour settings.
        static uint Channel(byte scale, short add) => (uint)Math.Clamp((scale * 255 + 50) / 100 + add, 0, 255);
        return Channel(node->MultiplyRed, node->AddRed) | Channel(node->MultiplyGreen, node->AddGreen) << 8 |
            Channel(node->MultiplyBlue, node->AddBlue) << 16 | (uint)node->Color.A << 24;
    }
}
