using System.Numerics;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace LocalToolkit;

// Only swap the image node's parts pointer for AtkUnitBase.Draw. The game's
// ULD assets, texture handles, other users of that texture and marker lists
// stay intact. A matching PostDraw (or PreFinalize) unwinds in reverse order.
internal sealed unsafe class PvpMapImageLease : IDisposable
{
    private struct Copy
    {
        public AtkImageNode* Image;
        public AtkUldPartsList* Saved;
        public AtkUldPartsList List;
        public AtkUldAsset Asset;
    }

    private const int Slots = 10, Parts = 32;
    private Copy* storage;
    private int count;
    internal nint Owner { get; private set; }
    internal int Count => count;

    internal static bool SameMap(PvpMapSheet sheet, AgentMap* agent, bool small)
    {
        if (agent == null || !sheet.IsLargeBattle || sheet.BattlefieldMapId == 0 ||
            agent->CurrentMapId != sheet.BattlefieldMapId ||
            !PvpNativeMaps.MatchesTerritory(sheet.Zone, agent->CurrentTerritoryId, agent->CurrentMapId) ||
            agent->CurrentMapSizeFactor != 100 || agent->CurrentOffsetX != 0 || agent->CurrentOffsetY != 0) return false;
        return small || agent->SelectedMapId == agent->CurrentMapId &&
            PvpNativeMaps.MatchesTerritory(sheet.Zone, agent->SelectedTerritoryId, agent->SelectedMapId) &&
            agent->SelectedMapSizeFactor == 100 && agent->SelectedOffsetX == 0 && agent->SelectedOffsetY == 0;
    }

    internal static AtkUldAsset* Asset(AtkImageNode* image)
    {
        if (image == null || image->Type != NodeType.Image) return null;
        var list = image->PartsList;
        return list == null || list->Parts == null || list->PartCount > Parts || image->PartId >= list->PartCount
            ? null : list->Parts[image->PartId].UldAsset;
    }

    internal static bool Matches(AtkUldAsset* asset, ReadOnlySpan<byte> path)
    {
        if (asset == null || asset->AtkTexture.TextureType != TextureType.Resource) return false;
        var texture = asset->AtkTexture.Resource;
        if (texture == null || texture->TexFileResourceHandle == null) return false;
        ref var file = ref texture->TexFileResourceHandle->FileName;
        return file.Length == (ulong)path.Length && file.AsSpan().SequenceEqual(path);
    }

    internal bool Bind(nint owner, AtkImageNode* image, Texture* texture)
    {
        if (owner == 0 || texture == null || count >= Slots || Owner != 0 && owner != Owner) return false;
        var asset = Asset(image);
        if (asset == null || asset->AtkTexture.TextureType != TextureType.Resource) return false;
        if (storage == null)
            storage = (Copy*)NativeMemory.AllocZeroed((nuint)(Slots * (sizeof(Copy) + Parts * sizeof(AtkUldPart))));
        var slot = &storage[count];
        slot->Image = image;
        slot->Saved = image->PartsList;
        slot->List = *slot->Saved;
        slot->List.Parts = (AtkUldPart*)(storage + Slots) + Parts * count;
        var length = (int)slot->List.PartCount;
        new ReadOnlySpan<AtkUldPart>(slot->Saved->Parts, length).CopyTo(new Span<AtkUldPart>(slot->List.Parts, length));
        slot->Asset = *asset;
        slot->Asset.AtkTexture.KernelTexture = texture;
        slot->Asset.AtkTexture.TextureType = TextureType.KernelTexture;
        slot->List.Parts[image->PartId].UldAsset = &slot->Asset;
        Owner = owner;
        count++;
        image->PartsList = &slot->List;
        return true;
    }

    internal void Restore(nint owner)
    {
        if (Owner != owner) return;
        while (count > 0)
        {
            var slot = &storage[--count];
            if (slot->Image->PartsList == &slot->List)
                slot->Image->PartsList = slot->Saved;
            *slot = default;
        }
        Owner = 0;
    }

    internal void ForgetRetired()
    {
        // The original addon has been destroyed. Do not dereference any old image.
        while (count > 0) storage[--count] = default;
        Owner = 0;
    }

    // Native map components use their ULD object table to find the icon.
    // Never disable a whole marker: a second image may be a player or a flag.
    private void HideBadge(AtkComponentNode* marker, uint zone, Vector2 world, Texture* clear,
        ReadOnlySpan<Vector2> home)
    {
        if (marker == null || (ushort)marker->Type < 1000 || marker->Component == null ||
            marker->Component->OwnerNode != marker) return;
        var objects = marker->Component->UldManager.Objects;
        if (objects == null || objects->NodeCount is <= 0 or > 64 || objects->NodeList == null) return;
        for (var i = 0; i < objects->NodeCount; i++)
        {
            var image = (AtkImageNode*)objects->NodeList[i];
            var asset = Asset(image);
            if (asset == null || asset->AtkTexture.TextureType != TextureType.Resource ||
                asset->AtkTexture.Resource == null) continue;
            var icon = asset->AtkTexture.Resource->IconId;
            if (PvpBaseZones.IsBaseIcon(zone, icon, world)) Bind(Owner, image, clear);
            else if (icon == 60549)
                foreach (var pos in home)
                    if (Vector2.DistanceSquared(world, pos) <= .01f)
                    {
                        Bind(Owner, image, clear);
                        break;
                    }
        }
    }

    internal static int HomeLocations(AgentMap* agent, uint zone, Span<Vector2> result)
    {
        Span<bool> listed = stackalloc bool[PvpFieldReader.MaxEvents];
        if (!PvpFieldReader.IndexPublished(agent, listed, out var count, out _)) return 0;
        var found = 0;
        for (var i = 0; i < count && found < result.Length; i++)
        {
            if (!listed[i]) continue;
            ref readonly var item = ref agent->EventMarkers[i];
            if (item.IconId is < 60597 or > 60599 || item.Radius != 0 ||
                !PvpFieldReader.CurrentEvent(zone, agent->CurrentMapId, item, DateTimeOffset.UtcNow.ToUnixTimeSeconds())) continue;
            var pos = new Vector2(item.Position.X, item.Position.Z);
            if (PvpBaseZones.IsHomeZone(zone, 60549, pos, item.IconId, pos)) result[found++] = pos;
        }
        return found;
    }

    internal void MiniBadges(AddonNaviMap* mini, uint zone, Texture* clear, ReadOnlySpan<Vector2> home)
    {
        foreach (ref readonly var item in mini->NaviMap.NaviMapMarkers)
        {
            var world = new Vector2(item.X, item.Y) / 16;
            if (item.IconId == 60549 || PvpBaseZones.IsBaseIcon(zone, item.IconId, world))
                HideBadge(item.ComponentNode, zone, world, clear, home);
        }
    }

    // API 15 exposes the five typed container pools but not the component field.
    // Only use an entry belonging to the current window and one of these pools.
    // Layout matches the CN 2026.11.25 client: container size 136, component at 112.
    internal void AreaBadges(AddonAreaMap* area, uint zone, Texture* clear, ReadOnlySpan<Vector2> home)
    {
        var map = area->ComponentMap;
        if (sizeof(MapMarkerNodeContainer) != 136 || area->AreaMap.MarkerMemory == null ||
            area->AreaMap.MarkerMemorySize is 0 or > 301) return;
        foreach (ref readonly var item in area->AreaMap.Markers)
        {
            if (item.NodeContainer == null) continue;
            var world = new Vector2(item.X, item.Y) / 16;
            if (!PvpBaseZones.InBase(zone, world)) continue;
            var entry = item.NodeContainer;
            if (!InPool(entry, map->MarkerNodeContainerMemoryType0, map->NumMarkersType0, 0) &&
                !InPool(entry, map->MarkerNodeContainerMemoryType1, map->NumMarkersType1, 1) &&
                !InPool(entry, map->MarkerNodeContainerMemoryType2, map->NumMarkersType2, 2) &&
                !InPool(entry, map->MarkerNodeContainerMemoryType3, map->NumMarkersType3, 3) &&
                !InPool(entry, map->MarkerNodeContainerMemoryType4, map->NumMarkersType4, 4)) continue;
            var marker = *(AtkComponentNode**)((byte*)entry + 112);
            if (marker != area->AreaMap.PlayerPin) HideBadge(marker, zone, world, clear, home);
        }
    }

    private static bool InPool(MapMarkerNodeContainer* entry, MapMarkerNodeContainer* pool, uint length, byte type) =>
        pool != null && length is > 0 and <= 301 && entry >= pool && entry - pool < length &&
        ((byte*)entry - (byte*)pool) % sizeof(MapMarkerNodeContainer) == 0 && ((byte*)entry)[128] == type;

    public void Dispose()
    {
        if (Owner != 0) Restore(Owner);
        NativeMemory.Free(storage);
        storage = null;
    }
}
