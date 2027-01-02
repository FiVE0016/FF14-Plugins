using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace LocalToolkit;

// UI-thread snapshots. The flag is in world X/Z. Rectangles and the map transform
// are in ImGui screen pixels. No game-owned node survives this draw call.
internal readonly record struct PvpNativeArea(PvpMapProjection Projection, Vector2 Min, Vector2 Max, Vector2? Flag);
internal readonly record struct PvpNativeMini(Vector2 Center, float Radius)
{
    // Radius is in screen pixels. Range is the corresponding world radius in metres.
    internal float Range { get; init; }
}

internal sealed unsafe partial class PvpCombatModule
{
    private long nextNativeMapWarning;

    internal bool NativeAreaOpen()
    {
        var window = gameGui.GetAddonByName<AddonAreaMap>("AreaMap", 1);
        return window != null && window->IsVisible;
    }

    internal bool TryAreaMap(uint zone, PvpMiniLayers layers, out PvpNativeArea area, out bool areaOpen)
    {
        area = default;
        areaOpen = false;
        try
        {
            var stage = NativeMapStage(zone);
            if (stage == null) return false;
            var window = gameGui.GetAddonByName<AddonAreaMap>("AreaMap", 1);
            areaOpen = window != null && window->IsVisible;
            if (!areaOpen)
            {
                if (published != null) nextMapScan = 0;
                published = null;
                return false;
            }
            var view = ImGui.GetMainViewport();
            if (!PvpNativeMaps.Area(window, AgentMap.Instance(), zone, view.Pos, view.Size, out area))
            {
                published = null;
                return false;
            }
            PublishMarkers(zone, window, area, view.Pos);
            layers.CaptureArea(stage, &window->AtkUnitBase, view.Pos, view.Size);
            return layers.Ready;
        }
        catch (Exception ex)
        {
            NativeMapFailure(ex);
            return false;
        }
    }

    internal bool TryMiniMap(uint zone, PvpMiniLayers layers, out PvpNativeMini mini)
    {
        mini = default;
        try
        {
            var stage = NativeMapStage(zone);
            if (stage == null) return false;
            var window = gameGui.GetAddonByName<AddonNaviMap>("_NaviMap", 1);
            var view = ImGui.GetMainViewport();
            if (!PvpNativeMaps.Mini(window, view.Pos, view.Size, out mini))
            {
                miniPublished = null;
                return false;
            }
            PublishMini(zone, window);
            mini = mini with { Range = ReadNativeZoom(window, AgentMap.Instance(), zone) };
            CaptureMiniLayers(stage, layers, zone, mini, window);
            return layers.Ready;
        }
        catch (Exception ex)
        {
            NativeMapFailure(ex);
            return false;
        }
    }

    private long nextMaskSample;
    private uint maskZone;
    private string? lastMaskSample;

    private void CaptureMiniLayers(AtkStage* stage, PvpMiniLayers layers, uint zone, PvpNativeMini mini,
        AddonNaviMap* window, uint layer = 0, ushort order = 0)
    {
        var now = Environment.TickCount64;
        var options = Preferences.Current.PvpMap;
        var inspect = options.FieldDiagnostics && (zone != maskZone || now >= nextMaskSample);
        if (inspect) layers.SampleNextCapture(mini, options.SquareMinimap);
        if (window == null) layers.CaptureStandalone(stage, layer, order);
        else
        {
            var view = ImGui.GetMainViewport();
            layers.Capture(stage, window, view.Pos, view.Size);
        }
        if (!inspect) return;
        nextMaskSample = now + 5000;
        var summary = layers.OverlapSample;
        if (zone != maskZone || summary != lastMaskSample)
            log.Information("[小地图遮挡] 区域 {Zone}，半径 {Radius:0} 像素，覆盖控件相对中心范围（最多六处）{Masks}。",
                zone, mini.Radius, summary ?? "无");
        maskZone = zone;
        lastMaskSample = summary;
    }

    // The big map needs the minimap footprint even when it covers the minimap,
    // when the user keeps the native minimap, or when its HUD element is hidden.
    internal float MiniMapRange(uint zone)
    {
        try
        {
            if (NativeMapStage(zone) == null) return 0;
            var window = gameGui.GetAddonByName<AddonNaviMap>("_NaviMap", 1);
            return ReadNativeZoom(window, AgentMap.Instance(), zone);
        }
        catch (Exception ex)
        {
            NativeMapFailure(ex);
            return 0;
        }
    }

    private AtkStage* NativeMapStage(uint zone)
    {
        if (disposed || zone == 0 || !client.IsLoggedIn || !client.IsPvP || client.TerritoryType != zone) return null;
        return VisibleHudStage();
    }

    private AtkStage* VisibleHudStage()
    {
        if (gameGui.GameUiHidden || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
            condition[ConditionFlag.LoggingOut] || condition[ConditionFlag.OccupiedInCutSceneEvent] ||
            condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78]) return null;
        var stage = AtkStage.Instance();
        if (stage == null || stage->RaptureAtkUnitManager == null) return null;
        var units = stage->RaptureAtkUnitManager;
        return units->IsEditingHudLayout || units->IsUiFading || (units->Flags & AtkUnitManagerFlags.UiHidden) != 0
            ? null : stage;
    }

    private void NativeMapFailure(Exception ex)
    {
        var now = Environment.TickCount64;
        if (now < nextNativeMapWarning) return;
        nextNativeMapWarning = now + 15000;
        log.Warning("[PvP] 无法读取当前地图窗口，保留原版显示。{Error}", DiagnosticPrivacy.Error(ex));
    }
}

internal static unsafe class PvpNativeMaps
{
    private const float DiskDiameter = 156f;
    private const float MaskDiameter = 176f;

    internal static float WorldRadius(AddonNaviMap* window, AgentMap* agent, uint zone)
    {
        if (window == null || !window->IsReady) return 0;
        return RadiusAtZoom(agent, zone, PvpMiniZoom.FirstValid(window->NaviMap.MarkerPositionScaling,
            window->MarkerPositionScaling));
    }

    internal static float RadiusAtZoom(AgentMap* agent, uint zone, float zoom)
    {
        if (agent == null || zone == 0 ||
            agent->CurrentMapId == 0 || !MatchesTerritory(zone, agent->CurrentTerritoryId, agent->CurrentMapId))
            return 0;

        // In navimap.uld the visible disk spans 156 logical pixels. Both the
        // marker position and the disk scale with the HUD and high-resolution
        // layout, so those factors cancel. Use current, never browsed map scale.
        var factor = agent->CurrentMapSizeFactorFloat;
        if (!(factor > 0 && float.IsFinite(factor))) factor = agent->CurrentMapSizeFactor / 100f;
        if (!(zoom > 0 && factor > 0 && float.IsFinite(zoom))) return 0;
        var radius = DiskDiameter * .5f / (zoom * factor);
        return float.IsFinite(radius) && radius > 0 ? radius : 0;
    }

    internal static bool Area(AddonAreaMap* window, AgentMap* agent, uint zone, Vector2 origin, Vector2 size,
        out PvpNativeArea area)
    {
        area = default;
        if (window == null || !Ready(&window->AtkUnitBase) || agent == null || zone == 0 ||
            agent->SelectedMapId == 0 || agent->SelectedMapId != agent->CurrentMapId ||
            !MatchesTerritory(zone, agent->CurrentTerritoryId, agent->CurrentMapId) ||
            !MatchesTerritory(zone, agent->SelectedTerritoryId, agent->SelectedMapId) ||
            agent->SelectedMapSizeFactor <= 0 || agent->SelectedMapSizeFactor != agent->CurrentMapSizeFactor ||
            agent->SelectedOffsetX != agent->CurrentOffsetX || agent->SelectedOffsetY != agent->CurrentOffsetY)
            return false;
        var map = window->ComponentMap;
        if (map == null || map->OwnerNode == null || !(map->MapScale > 0) ||
            !(map->MapWidth > 0 && map->MapHeight > 0)) return false;
        var node = &map->OwnerNode->AtkResNode;
        if (!Visible(node) || !Bounds(node, out var top, out var extent, out var scale)) return false;

        // The center of the 2048-square texture is (-offsetX, -offsetY) in world space.
        // Drag offsets are texture pixels before zoom. Clipping must never shift the center.
        var pan = new Vector2(map->MapOffsetX, map->MapOffsetY);
        var center = origin + top + (new Vector2(map->MapWidth, map->MapHeight) * .5f - pan * map->MapScale) * scale;
        var ppm = scale * map->MapScale * (agent->SelectedMapSizeFactor / 100f);
        var min = origin + Vector2.Max(top, Vector2.Zero);
        var max = origin + Vector2.Min(top + extent, size);
        if (!(min.X < max.X && min.Y < max.Y) || !float.IsFinite(center.LengthSquared()) ||
            !float.IsFinite(ppm) || ppm <= 0) return false;
        var projection = new PvpMapProjection(new(-agent->SelectedOffsetX, -agent->SelectedOffsetY), center, ppm);
        area = new(projection, min, max, ReadFlag(agent, zone));
        return true;
    }

    // CC duties share the same map. CN TerritoryType[1273] also uses Map[167],
    // whose TerritoryType is still 376. This exception is one-way: never load new
    // terrain for a player in the old duty. The caller checks the real player zone.
    internal static bool MatchesTerritory(uint zone, uint other, uint mapId) => zone == other ||
        (zone == 1273 && other == 376 && mapId == 167) ||
        (PvpMapSheet.Find(zone) is { } sheet && ReferenceEquals(sheet, PvpMapSheet.Find(other)));

    private static Vector2? ReadFlag(AgentMap* agent, uint zone)
    {
        var flags = agent->FlagMapMarkers;
        var count = Math.Min((int)agent->FlagMarkerCount, flags.Length);
        for (var i = 0; i < count; i++)
        {
            ref readonly var flag = ref flags[i];
            if (flag.MapId != agent->CurrentMapId || !MatchesTerritory(zone, flag.TerritoryId, flag.MapId)) continue;
            var world = new Vector2(flag.XFloat, flag.YFloat);
            if (float.IsFinite(world.LengthSquared())) return world;
        }
        return null;
    }

    internal static bool Mini(AddonNaviMap* window, Vector2 origin, Vector2 size, out PvpNativeMini mini)
    {
        mini = default;
        if (window == null || !Ready(&window->AtkUnitBase) ||
            !Bounds(window->RootNode, out var top, out var extent, out _)) return false;

        // In navimap.uld the 176px mask has a 10px empty border on all four sides
        // (20px at 2x). MainCollision already measures just the 156px inner disk.
        const float maskFraction = DiskDiameter / MaskDiameter;
        for (var i = 0; i < 3; i++)
        {
            var node = i == 0 ? (AtkResNode*)window->Mask :
                i == 1 ? (AtkResNode*)window->MainCollision : (AtkResNode*)window->MapBase;
            if (node == null || !Visible(node) || !Bounds(node, out var pos, out var span, out _)) continue;
            var diameter = MathF.Min(span.X, span.Y);
            if (diameter < 16 || MathF.Abs(span.X - span.Y) > diameter * .05f) continue;
            var center = pos + span * .5f;
            var delta = Vector2.Abs(center - (top + extent * .5f));
            if (delta.X > extent.X * .08f || delta.Y > extent.Y * .08f ||
                diameter > MathF.Min(extent.X, extent.Y) * 1.1f) continue;
            var radius = diameter * .5f * (i == 1 ? 1 : maskFraction);
            if (center.X < radius || center.Y < radius || center.X + radius > size.X || center.Y + radius > size.Y ||
                !float.IsFinite((origin + center).LengthSquared())) return false;
            mini = new(origin + center, radius);
            return true;
        }
        return false;
    }

    private static bool Ready(AtkUnitBase* window) =>
        window->IsReady && window->IsVisible && window->Alpha != 0 &&
        window->UiFlagsHideCount == 0 && window->NumBlockingAddons == 0 &&
        (window->VisibilityState & AtkUnitBaseVisibilityState.TransitionComplete) != 0 &&
        (window->AppliedVisibilityState & AtkUnitBaseVisibilityState.Hide) == 0 &&
        window->RootNode != null && Visible(window->RootNode);

    internal static bool Visible(AtkResNode* node) =>
        (node->NodeFlags & NodeFlags.Visible) != 0 && node->Color.A != 0 && !node->IsDrawDisabled;

    internal static bool Bounds(AtkResNode* node, out Vector2 top, out Vector2 extent, out float scale)
    {
        var matrix = node->Transform;
        scale = matrix.M11;
        top = new(node->ScreenX, node->ScreenY);
        extent = new Vector2(node->Width, node->Height) * scale;
        // Native zoom has a single scale. Never stretch the overlay onto a distorted or rotated node.
        return scale > 0 && MathF.Abs(matrix.M22 - scale) < .001f &&
            MathF.Abs(matrix.M12) < .001f && MathF.Abs(matrix.M21) < .001f &&
            extent.X > 0 && extent.Y > 0 && float.IsFinite((top + extent).LengthSquared());
    }

    internal static bool Overlaps(AtkUnitBase* other, Vector2 min, Vector2 max) =>
        other != null && other->IsVisible && other->RootNode != null &&
        Bounds(other->RootNode, out var pos, out var span, out _) &&
        pos.X < max.X && pos.Y < max.Y && pos.X + span.X > min.X && pos.Y + span.Y > min.Y;

    internal static bool Covered(AtkStage* stage, AtkUnitBase* window, Vector2 min, Vector2 max)
    {
        var focus = stage->RaptureAtkUnitManager->FocusedAddon;
        if (focus != window && focus != null && focus->WindowNode != null && Overlaps(focus, min, max)) return true;
        var collision = stage->AtkCollisionManager;
        var hovered = collision == null ? null : collision->IntersectingAddon;
        return hovered != null && hovered != window && hovered->WindowNode != null && Overlaps(hovered, min, max);
    }
}
