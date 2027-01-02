using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace LocalToolkit;

// ImGui is composited after the game's UI. Its background list keeps plugin windows
// above the map, but cannot by itself put a game window above the replacement disk.
// Keep only this frame's screen rectangles; no native object or plugin reference survives.
internal sealed class PvpMiniLayers
{
    private readonly List<(Vector4 Bounds, bool Round)> masks = new(64);
    private readonly Vector4[] commands = new Vector4[7];
    private List<Vector4> visible = new(16), next = new(16);
    private int start, zoomMasks;
    private Vector4 northLock;
    private PvpNativeMini sample;
    private bool sampleSquare;
    private int sampled;
    internal string? OverlapSample { get; private set; }

    internal void SampleNextCapture(PvpNativeMini mini, bool square)
    {
        sample = mini;
        sampleSquare = square;
        sampled = 0;
        OverlapSample = null;
    }

    internal int MaskCount => masks.Count;
    internal Vector4 ZoomGap { get; private set; }
    internal bool Covered(Vector2 min, Vector2 max) => Intersects(min, max, 0);
    internal bool WindowCovered(Vector2 min, Vector2 max) => Intersects(min, max, zoomMasks);
    private bool Intersects(Vector2 min, Vector2 max, int first)
    {
        if (northLock.Z > northLock.X && min.X < northLock.Z && min.Y < northLock.W &&
            max.X > northLock.X && max.Y > northLock.Y) return true;
        for (var i = first; i < masks.Count; i++)
        {
            var (r, round) = masks[i];
            if (min.X >= r.Z || min.Y >= r.W || max.X <= r.X || max.Y <= r.Y) continue;
            if (!round) return true;
            var center = new Vector2(r.X + r.Z, r.Y + r.W) * .5f;
            var radius = (r.Z - r.X) * .5f;
            if (Vector2.DistanceSquared(Vector2.Clamp(center, min, max), center) <= radius * radius) return true;
        }
        return false;
    }
    internal bool Ready { get; private set; }
    internal bool FullyCovered { get; private set; }
    internal bool Suppressed => SkipReason != null;
    internal string? SkipReason { get; private set; }

    // A forced mode works in both directions. When AreaMap owns the drawing,
    // _NaviMap is the peer instead of the map being clipped.
    internal const uint BehindAll = MinimapLayerLink.BehindAll;
    private const uint InFrontOfHud = MinimapLayerLink.InFrontOfHud;
    internal static bool Above(uint mapLayer, ushort mapOrder, uint layer, ushort order) =>
        mapLayer != InFrontOfHud && layer != BehindAll &&
        (mapLayer == BehindAll || layer == InFrontOfHud || layer > mapLayer ||
            layer == mapLayer && order is > 0 and < ushort.MaxValue &&
            mapOrder is > 0 and < ushort.MaxValue && order > mapOrder);

    private void Reset()
    {
        Ready = FullyCovered = false;
        SkipReason = null;
        masks.Clear();
        zoomMasks = 0;
        northLock = ZoomGap = default;
    }

    internal unsafe bool CaptureRadar()
    {
        var stage = AtkStage.Instance();
        var units = stage == null ? null : stage->RaptureAtkUnitManager;
        if (units == null || units->IsEditingHudLayout || units->IsUiFading) { Reset(); return false; }
        var (layer, order) = MinimapLayerLink.Resolve(4, 0, true);
        CaptureStandalone(stage, layer, order);
        return Ready;
    }

    internal unsafe void CaptureArea(AtkStage* stage, AtkUnitBase* area, Vector2 origin, Vector2 size)
    {
        Reset();
        if (area != null && stage != null && stage->RaptureAtkUnitManager != null)
            CaptureWindows(stage, area, area->DepthLayer, area->DrawOrderIndex, origin, size, true);
    }

    internal unsafe void Capture(AtkStage* stage, AddonNaviMap* nav, Vector2 origin, Vector2 size)
    {
        Reset();
        if (nav == null || stage == null || stage->RaptureAtkUnitManager == null) return;
        // Button bounds may extend into the circular disk. Reserve them for the
        // square map and labels only. Nothing here creates an input region.
        var upper = Protect(nav->ZoomInButton, origin);
        var lower = Protect(nav->ZoomOutButton, origin);
        zoomMasks = masks.Count;
        if (zoomMasks == 2)
        {
            if (upper.Y > lower.Y) (upper, lower) = (lower, upper);
            ZoomGap = new(Math.Max(upper.X, lower.X), upper.W, Math.Min(upper.Z, lower.Z), lower.Y);
        }
        // Preserve north lock even when a zoom button is hidden and the switch
        // needs a fallback position. This is an input guard, not a terrain mask.
        var north = nav->LockNorthCheckbox;
        if (north != null && north->OwnerNode != null)
        {
            var node = &north->OwnerNode->AtkResNode;
            if (PvpNativeMaps.Visible(node) && PvpNativeMaps.Bounds(node, out var p, out var span, out _))
                northLock = new(origin + p, origin.X + p.X + span.X, origin.Y + p.Y + span.Y);
        }
        var (depth, order) = MinimapLayerLink.Resolve(nav->DepthLayer, nav->DrawOrderIndex, false);
        CaptureWindows(stage, &nav->AtkUnitBase, depth, order, origin, size);
    }

    internal unsafe void CaptureStandalone(AtkStage* stage, uint mapLayer, ushort mapOrder)
    {
        Reset();
        if (stage == null || stage->RaptureAtkUnitManager == null) return;
        var view = ImGui.GetMainViewport();
        CaptureWindows(stage, null, mapLayer, mapOrder, view.Pos, view.Size);
    }

    private unsafe void CaptureWindows(AtkStage* stage, AtkUnitBase* map, uint mapLayer, ushort mapOrder,
        Vector2 origin, Vector2 size, bool large = false)
    {
        var manager = stage->RaptureAtkUnitManager;
        ref var loaded = ref manager->AllLoadedUnitsList;
        var entries = loaded.Entries;
        if (loaded.Count > entries.Length || !(size.X > 0 && size.Y > 0)) return;
        for (var i = 0; i < loaded.Count; i++)
        {
            var unit = entries[i].Value;
            if (unit == null || unit == map || !unit->IsReady || !unit->IsVisible || unit->Alpha == 0 ||
                unit->UiFlagsHideCount != 0) continue;
            var isMini = unit->Name.StartsWith("_NaviMap\0"u8);
            if (isMini && !large) continue;
            var area = unit->Name.StartsWith("AreaMap\0"u8);
            var (depth, order) = isMini
                ? MinimapLayerLink.Resolve(unit->DepthLayer, unit->DrawOrderIndex, false)
                : (unit->DepthLayer, unit->DrawOrderIndex);
            if (!Above(mapLayer, mapOrder, depth, order))
            {
                var orderUnknown = depth == mapLayer &&
                    (order is 0 or ushort.MaxValue || mapOrder is 0 or ushort.MaxValue);
                // When the relative order is missing, AreaMap wins the tie
                // on both passes, including a hovered or focused minimap.
                if (!orderUnknown || isMini || (!area && unit != manager->FocusedAddon &&
                    (stage->AtkCollisionManager == null || unit != stage->AtkCollisionManager->IntersectingAddon)))
                    continue;
            }
            var root = unit->RootNode;
            if (root == null || !PvpNativeMaps.Visible(root)) continue;
            var first = masks.Count;
            CaptureUnit(unit, area || isMini, mapLayer == BehindAll, origin, size);
            if (sample.Radius > 0 && masks.Count > first && sampled < 6)
                SampleMasks(unit->Name, first);
        }
        sample = default;
        Ready = true;
    }

    private unsafe void CaptureUnit(AtkUnitBase* unit, bool peerMap, bool bottom, Vector2 origin, Vector2 size)
    {
        // World labels can have both a WindowNode and child artwork. Neither
        // should cut holes in a map or steal its click target.
        var name = unit->Name;
        if (name.StartsWith("NamePlate\0"u8) || name.StartsWith("_NamePlate\0"u8) ||
            name.StartsWith("_TargetCursor\0"u8) || name.StartsWith("_PopUpText\0"u8)) return;
        var hotbar = HotbarSlots(unit->Name);
        if (hotbar != 0)
        {
            CaptureIcons((AddonActionBarBase*)unit, hotbar, origin);
            return;
        }
        var window = unit->WindowNode;
        // A HUD's root can span the whole row of slots, including the empty
        // space between the minimap and the first painted command icon.
        // Only actual windows and the other native map own a solid body.
        if (peerMap || window != null && !(bottom && CompactHud(unit->Name)))
        {
            var body = window == null ? unit->RootNode : &window->AtkResNode;
            if (!PvpNativeMaps.Visible(body) || !Bounds(body, out var pos, out var span)) return;
            if (!unit->Name.StartsWith("ChatLog"u8) || !Canvas(span, size))
            {
                if (unit->Name.StartsWith("ActionDetail\0"u8) || unit->Name.StartsWith("ItemDetail\0"u8))
                    CoverDetail(origin + pos, span, body);
                else Cover(origin + pos, origin + pos + span);
                return;
            }
        }
        // Windowless HUDs and chat can have a screen-sized transparent
        // canvas. Only reserve their visible artwork, never hit rectangles.
        if (!bottom) return;
        var budget = 512;
        var main = name.StartsWith("_MainCommand\0"u8);
        if (main) Array.Clear(commands);
        CaptureArtwork(unit->RootNode, origin, size, 0, ref budget, main);
        if (main)
            foreach (var button in commands)
                if (button.Z > 0) CoverCommand(new(button.X, button.Y), new(button.Z, button.W));
    }

    // Sample the actual disk, excluding the empty corners of its bounding box.
    // Record addon keys and relative geometry only, never UI text or player data.
    private void SampleMasks(ReadOnlySpan<byte> name, int first)
    {
        var len = name.IndexOf((byte)0);
        if (len >= 0) name = name[..len];
        for (var i = first; i < masks.Count && sampled < 6; i++)
        {
            var r = masks[i].Bounds;
            var min = new Vector2(r.X, r.Y) - sample.Center;
            var max = new Vector2(r.Z, r.W) - sample.Center;
            var nearest = Vector2.Clamp(Vector2.Zero, min, max);
            if (!PvpWorldMap.InMiniView(nearest, sample.Radius, sampleSquare)) continue;
            var key = name.Length is > 0 and <= 32 &&
                !name.ContainsAnyExcept("_abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"u8)
                    ? System.Text.Encoding.ASCII.GetString(name) : "HUD";
            OverlapSample += $"{key}({min.X:0},{min.Y:0}~{max.X:0},{max.Y:0}) ";
            sampled++;
        }
    }

    private static bool Canvas(Vector2 span, Vector2 size) => span.X >= size.X * .75f && span.Y >= size.Y * .65f;

    // ScreenX/Y and Transform already include the parent transforms. Keep
    // nonuniform scaling and rotation out of map projection, but account for
    // all four corners when locating an overlapping HUD element.
    private static unsafe bool Bounds(AtkResNode* node, out Vector2 pos, out Vector2 span)
    {
        // While measuring an empty tooltip the game can expose a negative
        // extent in the unsigned ULD field (e.g. -46 as 65490). It is not a
        // screen-wide panel. Reject it before any transform or clipping.
        if (node->Width > short.MaxValue || node->Height > short.MaxValue)
        {
            pos = span = default;
            return false;
        }
        var m = node->Transform;
        var x = new Vector2(m.M11, m.M12) * node->Width;
        var y = new Vector2(m.M21, m.M22) * node->Height;
        pos = new Vector2(node->ScreenX, node->ScreenY) + Vector2.Min(x, Vector2.Zero) + Vector2.Min(y, Vector2.Zero);
        span = Vector2.Abs(x) + Vector2.Abs(y);
        return span.X is > 0 and <= short.MaxValue && span.Y is > 0 and <= short.MaxValue &&
            float.IsFinite((pos + span).LengthSquared());
    }

    private unsafe void CoverDetail(Vector2 pos, Vector2 span, AtkResNode* node)
    {
        // The WindowF frame used by ActionDetail/ItemDetail has a five-unit
        // transparent shadow on each edge. Follow the unit's actual HUD scale.
        if (node->Width <= 10 || node->Height <= 10) return;
        var scale = span / new Vector2(node->Width, node->Height);
        var min = pos + 5 * scale;
        var max = pos + span - 5 * scale;
        var x = new Vector2(2 * scale.X, 0);
        var y = new Vector2(0, 2 * scale.Y);
        if (node->Width <= 14 || node->Height <= 14) { Cover(min, max); return; }
        Cover(min + x, new(max.X - x.X, min.Y + y.Y));
        Cover(min + y, max - y);
        Cover(new(min.X + x.X, max.Y - y.Y), max - x);
    }

    private static unsafe bool HasPart(AtkUldPartsList* parts, uint index) =>
        parts != null && parts->Parts != null && index < parts->PartCount && parts->Parts[index].UldAsset != null;

    private static unsafe bool Painted(AtkResNode* node)
    {
        switch (node->Type)
        {
            case NodeType.Image:
                var image = (AtkImageNode*)node;
                return HasPart(image->PartsList, image->PartId);
            case NodeType.NineGrid:
                var grid = (AtkNineGridNode*)node;
                return HasPart(grid->PartsList, grid->PartId);
            case NodeType.Text:
                var text = (AtkTextNode*)node;
                return text->TextColor.A != 0 && !text->NodeText.IsEmpty && text->NodeText.StringPtr.Value != null &&
                    text->NodeText.Length is > 0 and <= 65535;
            case NodeType.Counter:
                var counter = (AtkCounterNode*)node;
                return counter->NodeText.Length is > 0 and <= 65535 && HasPart(counter->PartsList, counter->PartId);
            default:
                return false;
        }
    }

    private unsafe void CaptureArtwork(AtkResNode* node, Vector2 origin, Vector2 size, int depth, ref int budget,
        bool mainCommands)
    {
        if (--budget < 0 || depth >= 16 || !PvpNativeMaps.Visible(node)) return;
        if (Painted(node) && Bounds(node, out var pos, out var span) && !Canvas(span, size))
        {
            if (pos.X < size.X && pos.Y < size.Y && pos.X + span.X > 0 && pos.Y + span.Y > 0)
            {
                if (mainCommands && node->Type == NodeType.Image && node->Width == 32 && node->Height == 32 &&
                    MathF.Abs(span.X - span.Y) < 1)
                {
                    // Some HUD layouts only expose the seven root shadows, not
                    // the nested images. Use the CN ULD offset to locate each
                    // button once. Its own image wins regardless of visit order.
                    var part = ((AtkImageNode*)node)->PartId;
                    if (part is >= 1 and <= 7) commands[part - 1] = new(origin + pos, span.X, span.Y);
                    else if (part == 0 && node->NodeId is >= 9 and <= 15 && node->ParentNode != null &&
                        node->ParentNode->NodeId == 1 && commands[node->NodeId - 9].Z == 0)
                    {
                        var offset = span * new Vector2(2, 1) / 32;
                        commands[node->NodeId - 9] = new(origin + pos - offset, span.X, span.Y);
                    }
                    else if (part > 7) Cover(origin + pos, origin + pos + span);
                }
                else Cover(origin + pos, origin + pos + span);
            }
        }
        // Component bounds are layout/hit rectangles too. Some expose their
        // content through the ordinary child chain, others own a separate ULD.
        var first = node->ChildNode;
        if (first == null || first->ParentNode != node)
        {
            if ((ushort)node->Type < 1000) return;
            var owner = (AtkComponentNode*)node;
            var component = owner->Component;
            if (component == null || component->OwnerNode != owner) return;
            var content = component->UldManager.RootNode;
            if (content != null && content != node && (content->ParentNode == null || content->ParentNode == node))
                CaptureArtwork(content, origin, size, depth + 1, ref budget, mainCommands);
            return;
        }
        for (var child = first; child != null && budget > 0 && child->ParentNode == node; child = child->PrevSiblingNode)
            CaptureArtwork(child, origin, size, depth + 1, ref budget, mainCommands);
        for (var child = first->NextSiblingNode; child != null && budget > 0 && child->ParentNode == node; child = child->NextSiblingNode)
            CaptureArtwork(child, origin, size, depth + 1, ref budget, mainCommands);
    }

    private void CoverCommand(Vector2 pos, Vector2 span)
    {
        // Half-alpha contour of the CN 32px and 64px MainCommand icons.
        var center = pos + span * .5f;
        var radius = span.X * (span.X >= 48 ? 14.2f : 14.4f) / 32;
        masks.Add((new(center - new Vector2(radius), center.X + radius, center.Y + radius), true));
    }

    private static bool CompactHud(ReadOnlySpan<byte> name) =>
        name.StartsWith("JobHud"u8) || name.StartsWith("_PartyList\0"u8) ||
        name.StartsWith("_ParameterWidget\0"u8) || name.StartsWith("_MainCommand\0"u8) ||
        name.StartsWith("_TargetInfo"u8) || name.StartsWith("_FocusTargetInfo\0"u8) ||
        name.StartsWith("_EnemyList\0"u8) || name.StartsWith("_AllianceList"u8);

    // Only known API 15 action-bar layouts can be interpreted as AddonActionBarBase.
    private static int HotbarSlots(ReadOnlySpan<byte> name)
    {
        if (name.StartsWith("_ActionCross\0"u8)) return 16;
        if (name.StartsWith("_ActionBar\0"u8)) return 12;
        return name.Length >= 13 && name.StartsWith("_ActionBar0"u8) &&
            name[11] is >= (byte)'1' and <= (byte)'9' && name[12] == 0 ? 12 : 0;
    }

    private unsafe void CaptureIcons(AddonActionBarBase* bar, int expected, Vector2 origin)
    {
        ref var vector = ref bar->ActionBarSlotVector;
        if (bar->DragDropInProgress || bar->DisplayPetBar || vector.First == null ||
            vector.Count < expected || vector.Count > 16 || vector.Last > vector.End) return;
        for (var i = 0; i < expected; i++)
        {
            var slot = vector[i].ComponentDragDrop;
            if (slot == null || slot->OwnerNode == null || !PvpNativeMaps.Visible(&slot->OwnerNode->AtkResNode)) continue;
            var icon = slot->AtkComponentIcon;
            if (icon == null || icon->IconId is 0 or uint.MaxValue || icon->OwnerNode == null ||
                !PvpNativeMaps.Visible(&icon->OwnerNode->AtkResNode)) continue;
            var image = icon->IconImage;
            if (image == null || !PvpNativeMaps.Visible(&image->AtkResNode) ||
                PvpMapImageLease.Asset(image) == null ||
                !PvpNativeMaps.Bounds(&image->AtkResNode, out var pos, out var span, out _) ||
                span.X is < 8 or > 160 || span.Y is < 8 or > 160 || MathF.Abs(span.X - span.Y) > 4) continue;
            Cover(origin + pos, origin + pos + span);
        }
    }

    private unsafe Vector4 Protect(AtkComponentButton* button, Vector2 origin)
    {
        if (button == null || button->OwnerNode == null) return default;
        var node = &button->OwnerNode->AtkResNode;
        if (!PvpNativeMaps.Visible(node) || !PvpNativeMaps.Bounds(node, out var p, out var span, out var scale))
            return default;
        p += origin;
        Cover(p, p + span);
        // CN NaviMap.uld components 1002/1003 use a 20x20 hit box at (4,2)
        // within a 28x28 image. Reserve the full image for terrain clipping.
        // Unknown layouts conservatively reserve the whole button for input too.
        if (node->Width == 28 && node->Height == 28)
        {
            p += new Vector2(4, 2) * scale;
            span = new Vector2(20 * scale);
        }
        return new(p, p.X + span.X, p.Y + span.Y);
    }

    internal void Cover(Vector2 a, Vector2 b)
    {
        if (a.X < b.X && a.Y < b.Y && float.IsFinite(a.LengthSquared() + b.LengthSquared()))
            masks.Add((new(MathF.Floor(a.X), MathF.Floor(a.Y), MathF.Ceiling(b.X), MathF.Ceiling(b.Y)), false));
    }

    // Subtract each covering rectangle. The output is disjoint, so translucent
    // lines never get drawn twice at the seams of overlapping game windows.
    private bool Subtract(Vector4 mask, Vector3 disk)
    {
        next.Clear();
        foreach (var r in visible)
        {
            var x = Math.Max(r.X, mask.X);
            var y = Math.Max(r.Y, mask.Y);
            var z = Math.Min(r.Z, mask.Z);
            var w = Math.Min(r.W, mask.W);
            if (x >= z || y >= w) { next.Add(r); continue; }
            if (r.Y < y) next.Add(new(r.X, r.Y, r.Z, y));
            if (w < r.W) next.Add(new(r.X, w, r.Z, r.W));
            if (r.X < x) next.Add(new(r.X, y, x, w));
            if (z < r.Z) next.Add(new(z, y, r.Z, w));
        }
        if (disk.Z > 0)
        {
            // A cut along the rim creates many strips on its far side that
            // contain no map pixels. Don't count or replay those draw calls.
            var center = new Vector2(disk.X, disk.Y);
            for (var i = next.Count - 1; i >= 0; --i)
            {
                var r = next[i];
                var near = Vector2.Clamp(center, new(r.X, r.Y), new(r.Z, r.W));
                if (Vector2.DistanceSquared(near, center) >= disk.Z * disk.Z) next.RemoveAt(i);
            }
        }
        (visible, next) = (next, visible);
        return visible.Count is > 0 and <= 32;
    }

    private bool CutCommand(Vector4 rect, Vector4 bounds, Vector3 disk, int step)
    {
        var center = new Vector2(bounds.X + bounds.Z, bounds.Y + bounds.W) * .5f;
        var radius = (bounds.Z - bounds.X) * .5f;
        var map = new Vector2(disk.X, disk.Y);
        if (disk.Z > 0 && Vector2.DistanceSquared(center, map) >= (disk.Z + radius) * (disk.Z + radius))
            return true;
        // Quantize at pixel centers and merge equal adjacent scan lines. Ignore
        // the transparent corners of the circular map before spending scissors.
        var startY = MathF.Ceiling(Math.Max(rect.Y, bounds.Y) - .5f);
        var endY = MathF.Ceiling(Math.Min(rect.W, bounds.W) - .5f);
        Vector4 band = default;
        for (var y = startY; y < endY; y += step)
        {
            var bottom = Math.Min(y + step, endY);
            var dy = (y + bottom) * .5f - center.Y;
            var half = MathF.Sqrt(Math.Max(0, radius * radius - dy * dy));
            var x = MathF.Ceiling(center.X - half - .5f);
            var right = MathF.Ceiling(center.X + half - .5f);
            if (x >= right || x >= rect.Z || right <= rect.X) continue;
            if (disk.Z > 0)
            {
                var nearest = Vector2.Clamp(map, new(x + .5f, y + .5f), new(right - .5f, bottom - .5f));
                if (Vector2.DistanceSquared(nearest, map) > disk.Z * disk.Z) continue;
            }
            if (band.X == x && band.Z == right && band.W == y) band.W = bottom;
            else
            {
                if (band.Z > band.X && !Subtract(band, disk)) return false;
                band = new(x, y, right, bottom);
            }
        }
        return band.Z <= band.X || Subtract(band, disk);
    }

    private bool Cut(Vector4 rect, bool reserveZoomButtons, Vector3 disk)
    {
        // A single rim normally needs only a handful of pixel-exact cuts.
        // Coarsen only round buttons if several overlap the same square.
        for (var step = 1; ; step *= 2)
        {
            visible.Clear();
            visible.Add(rect);
            var round = false;
            for (var i = reserveZoomButtons ? 0 : zoomMasks; i < masks.Count; i++)
            {
                var (mask, command) = masks[i];
                if (mask.X >= rect.Z || mask.Z <= rect.X || mask.Y >= rect.W || mask.W <= rect.Y) continue;
                round |= command;
                if (!(command ? CutCommand(rect, mask, disk, step) : Subtract(mask, disk))) break;
            }
            if (visible.Count is > 0 and <= 32) return true;
            if (visible.Count == 0 || !round || step >= 16) break;
        }
        FullyCovered = visible.Count == 0;
        SkipReason = FullyCovered ? "上层控件完全覆盖" : "遮挡区域过于分散";
        return false;
    }

    internal bool Begin(ImDrawListPtr draw, Vector2 min, Vector2 max, bool reserveZoomButtons = true) =>
        BeginClip(draw, min, max, reserveZoomButtons, default);

    internal bool BeginDisk(ImDrawListPtr draw, Vector2 center, float radius) =>
        BeginClip(draw, center - new Vector2(radius), center + new Vector2(radius), false, new(center, radius));

    private bool BeginClip(ImDrawListPtr draw, Vector2 min, Vector2 max, bool reserveZoomButtons, Vector3 disk)
    {
        var limit = draw.CmdHeader.ClipRect;
        min = Vector2.Max(min, new(limit.X, limit.Y));
        max = Vector2.Min(max, new(limit.Z, limit.W));
        FullyCovered = false;
        SkipReason = null;
        if (min.X >= max.X || min.Y >= max.Y)
        {
            SkipReason = "超出当前绘制区域";
            return false;
        }
        if (!Cut(new(min, max.X, max.Y), reserveZoomButtons, disk)) return false;
        // Even a single partial scissor must not shift the camera of the
        // large map or the radar. Keep the full projection until submission.
        if (visible.Count == 1 && visible[0] == new Vector4(min, max.X, max.Y))
        {
            var r = visible[0];
            draw.PushClipRect(new(r.X, r.Y), new(r.Z, r.W), true);
            start = -1;
        }
        else
        {
            draw.PushClipRect(min, max, true);
            // Isolate our geometry even if the previous overlay used the same clip.
            if (draw.CmdBuffer[draw.CmdBuffer.Size - 1].ElemCount != 0) draw.AddDrawCmd();
            start = draw.CmdBuffer.Size - 1;
        }
        return true;
    }

    internal void End(ImDrawListPtr draw)
    {
        try
        {
            if (start < 0) return;
            // API 15's DX11 renderer honors each command's IdxOffset / VtxOffset.
            // Reuse the same vertices for each scissor, without reprojecting the map.
            var end = draw.CmdBuffer.Size;
            for (var i = start; i < end; i++)
            {
                var cmd = draw.CmdBuffer[i];
                if (cmd.ElemCount == 0) continue;
                // A radar may push a narrower clip for its nested terrain.
                // Never widen that clip when replaying the command.
                var clip = cmd.ClipRect;
                var written = false;
                foreach (var r in visible)
                {
                    var cut = new Vector4(Math.Max(r.X, clip.X), Math.Max(r.Y, clip.Y),
                        Math.Min(r.Z, clip.Z), Math.Min(r.W, clip.W));
                    if (cut.X >= cut.Z || cut.Y >= cut.W) continue;
                    if (written) draw.AddDrawCmd();
                    cmd.ClipRect = cut;
                    draw.CmdBuffer[written ? draw.CmdBuffer.Size - 1 : i] = cmd;
                    written = true;
                }
                if (!written)
                {
                    cmd.ClipRect = default;
                    draw.CmdBuffer[i] = cmd;
                }
            }
            draw.AddDrawCmd();
        }
        finally { draw.PopClipRect(); }
    }
}
