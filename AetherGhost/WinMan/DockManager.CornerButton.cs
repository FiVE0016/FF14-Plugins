using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Component.GUI;
using LocalToolkit.WinMan.Core;

namespace LocalToolkit.WinMan;

internal sealed unsafe partial class DockManager
{
    private readonly Dictionary<ScreenRect, int> cornerSlots = [];
    internal Dalamud.Plugin.Services.IGameGui? GameGui { get; init; }

    private long nextBagProbe;
    private string? lastBagLayout;
    private int reviewed;
    private bool bagProbeFailed;
    private long lastBagClick;
    private string? previousBagClick;
    private static readonly Func<bool>? bagGate = FindBagGate();
    private static Func<bool>? FindBagGate()
    {
        try
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            return typeof(Dalamud.Interface.Windowing.WindowSystem).GetProperty("ShouldInhibitAtkCollisions", flags)
                ?.GetGetMethod(true)?.CreateDelegate<Func<bool>>();
        }
        catch (Exception) { return null; }
    }

    // A game click need not reach ImGui. Observe the native target independently
    // of the corner triangle, without consuming input or logging window titles.
    private void ObserveInventory()
    {
        if (GameGui is not { } gui || bagProbeFailed) return;
        try
        {
            var native = InventoryCloseButton.NativeEdges();
            var left = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
            var up = ImGui.IsMouseReleased(ImGuiMouseButton.Left);
            var edge = native.Down || native.Up || left || up;
            var now = Environment.TickCount64;
            if (!edge && now < nextBagProbe) return;
            nextBagProbe = now + 500;
            if (gui.GameUiHidden) return;
            foreach (var name in InventoryCloseButton.Panels)
            {
                var addon = gui.GetAddonByName(name);
                if (addon.IsNull || !addon.IsReady || !addon.IsVisible) continue;
                var unit = (AtkUnitBase*)addon.Address;
                var root = unit->RootNode;
                if (root == null || unit->Alpha != 255) continue;
                if (lastBagLayout != name) { lastBagLayout = name; reviewed = 0; }
                if (!edge && reviewed == 7) return;
                var gate = bagGate?.Invoke();
                var frame = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
                var focused = frame != null && frame->CursorInputs.IsGameWindowFocused;
                var sample = 1 | (gate == false ? 2 : 0) | (focused && gate == false ? 4 : 0);
                if (!edge && (reviewed & sample) == sample) return;
                var hit = InventoryCloseButton.Collision(unit, out var enabled);
                if ((reviewed & sample) != sample)
                {
                    reviewed |= sample;
                    var size = hit == null ? "未定位" :
                        $"{hit->Width * hit->Transform.M11:F1}×{hit->Height * hit->Transform.M22:F1}";
                    var report = $"{name}，可用 {enabled}，{size}，阻塞 {unit->NumBlockingAddons}，焦点 {focused}，" +
                        $"卫月拦截 {gate}，帧末覆盖 {CoveringWindows(hit)}，{InventoryCloseButton.Describe(unit, hit)}";
                    log.Information("[窗口组合] 背包关闭键 · {Report}", report);
                }
                if (!edge) return;
                var local = native.Down || native.Up ? native.Local : ImGui.GetMousePos() - ImGui.GetMainViewport().Pos;
                var scale = root->Transform.M11;
                var dx = root->ScreenX + root->Width * scale - local.X;
                var dy = local.Y - root->ScreenY;
                if (!InventoryCloseButton.Contains(hit, local, 10) &&
                    !(dx >= 0 && dx <= 52 * scale && dy >= 0 && dy <= 45 * scale)) continue;
                var stage = AtkStage.Instance();
                var cursor = stage == null ? null : stage->AtkCollisionManager;
                var owner = cursor == null || cursor->IntersectingAddon == null ? "无" :
                    cursor->IntersectingAddon != unit ? cursor->IntersectingAddon->NameString :
                    hit != null && (nint)cursor->IntersectingCollisionNode == (nint)hit ? "原生关闭键" : "背包其他节点";
                var window = ImGui.GetCurrentContext().HoveredWindow;
                var hover = window.Handle == null ? "无" : OverlayKind(window);
                var detail = $"{name} · 游戏按/松 {native.Down}/{native.Up} · ImGui 按/松 {left}/{up} · " +
                    $"有效区内 {InventoryCloseButton.Contains(hit,local)} · 可用 {enabled} · 命中 {owner} · " +
                    $"悬停 {hover} · 占用 {ImGui.GetIO().WantCaptureMouse} · 卫月拦截 {gate} · " +
                    $"组合拦截 {MouseFrame == ImGui.GetFrameCount()} · 阻塞窗口 {unit->NumBlockingAddons}";
                if (detail != previousBagClick || now - lastBagClick >= 500)
                {
                    previousBagClick = detail;
                    lastBagClick = now;
                    log.Information("[窗口组合] 背包点击 · {Detail}", detail);
                }
                return;
            }
            lastBagLayout = null;
        }
        catch (Exception ex)
        {
            bagProbeFailed = true;
            log.Warning("[窗口组合] 背包点击观察不可用，{Type}。", ex.GetType().Name);
        }
    }

    // The non-selected tabs are hidden at EndFramePre. Their old rectangles
    // must not be counted as interactive windows while plugins are drawing.
    private string CoveringWindows(AtkResNode* hit)
    {
        if (hit == null) return "未知";
        var view = ImGui.GetMainViewport();
        var center = view.Pos + new Vector2(hit->ScreenX + hit->Width * hit->Transform.M11 / 2,
            hit->ScreenY + hit->Height * hit->Transform.M22 / 2);
        var windows = ImGui.GetCurrentContext().Windows;
        var covers = new HashSet<string>();
        for (int i = 0; i < windows.Size; ++i)
        {
            var w = windows[i];
            if (w.Handle == null || w.Hidden || !w.Active || w.IsFallbackWindow || w.ViewportId != view.ID ||
                (w.Flags & ImGuiWindowFlags.NoMouseInputs) != 0) continue;
            var r = w.OuterRectClipped;
            if (center.X < r.Min.X || center.Y < r.Min.Y || center.X >= r.Max.X || center.Y >= r.Max.Y) continue;
            var root = w.RootWindow.Handle != null ? w.RootWindow : w;
            covers.Add(config.Groups.Any(g => g.NativeName == Name(root)) ? "组合标签栏" : OverlayKind(root));
        }
        return covers.Count == 0 ? "无" : string.Join("、", covers);
    }

    private static string OverlayKind(ImGuiWindowPtr window)
    {
        var name = Name(window);
        if (name.Contains("LocalToolkit.WinMan.Expand.")) return "角落三角";
        foreach (var tag in new[] { "LocalToolkit", "Wayfinder", "Dredgen", "Sparrow" })
            if (name.Contains(tag, StringComparison.OrdinalIgnoreCase)) return tag;
        return "其他插件窗口";
    }

    private static float CornerButtonSize() => Math.Clamp(MathF.Ceiling(ImGui.GetFrameHeight() + 4), 28, 40);

    internal static uint CornerButtonTint(Configuration settings, bool hovered, bool pressed)
    {
        var rgb = settings.CornerButtonColor & 0x00FFFFFFu;
        var alpha = ((100 - settings.CornerButtonTransparency) * 255 + 50) / 100;
        if (!hovered) return rgb | (uint)alpha << 24;
        // Preserve the original 112 / 156 / 196 alpha at the default transparency.
        // At full opacity use a contrasting tint so the button can still respond.
        if (alpha == 255)
        {
            var original = ImGui.ColorConvertU32ToFloat4(rgb | 0xFF000000u);
            var contrast = original.X + original.Y + original.Z < 1.5f ? Vector4.One : new Vector4(0, 0, 0, 1);
            return ImGui.ColorConvertFloat4ToU32(Vector4.Lerp(original, contrast, pressed ? .4f : .2f));
        }
        alpha += ((255 - alpha) * (pressed ? 59 : 31) + 50) / 100;
        return rgb | (uint)alpha << 24;
    }

    internal static void DrawCornerPreview(Configuration settings)
    {
        var size = CornerButtonSize();
        var pos = ImGui.GetCursorScreenPos();
        var mid = pos + new Vector2(size / 2);
        var end = pos + new Vector2(size);
        var shape = CornerTriangle.Create(pos, size, settings.ExpandCorner);
        ImGui.InvisibleButton("##cornerPreview", new Vector2(size));
        var hover = ImGui.IsItemHovered() && shape.Contains(ImGui.GetMousePos());
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, end, 0xFF777777u);
        draw.AddRectFilled(pos, mid, 0xFFCCCCCCu);
        draw.AddRectFilled(mid, end, 0xFFCCCCCCu);
        draw.AddTriangleFilled(shape.Origin, shape.A, shape.B, CornerButtonTint(settings, hover, ImGui.IsItemActive()));
        if (hover) ImGui.SetTooltip("预览悬停和按下的效果，不会收起组合。");
    }

    private void CollapseToCorner(ManagedGroup group)
    {
        // The normal host is not submitted at all. Its viewport must not cover the
        // desktop while only an expand triangle is visible.
        var changed = !group.Collapsed || group.Dirty;
        group.CornerButtonVisible = true;
        group.Collapsed = true;
        group.PendingCollapse = null;
        group.WasMoving = false;
        group.Dirty = false;
        if (tabDragGroupId == group.Id) tabDrag.Reset();
        if (changed) save();
    }

    private void DrawCornerButton(ManagedGroup group, bool collapsed)
    {
        // Even a borderless group needs a reachable button when the taskbar is visible.
        var viewport = ImGui.GetMainViewport();
        var area = (ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.ViewportsEnable) != 0
            ? MonitorLayout.WindowArea(group.Bounds, false)
            : new ScreenRect(viewport.WorkPos.X, viewport.WorkPos.Y, viewport.WorkSize.X, viewport.WorkSize.Y);
        if (area.Width <= 0 || area.Height <= 0) return;
        var slot = cornerSlots.GetValueOrDefault(area);
        cornerSlots[area] = slot + 1;
        var size = CornerButtonSize();
        var corner = config.ExpandCorner;
        var pos = CornerPosition(area, corner, size, slot);
        var shape = CornerTriangle.Create(pos, size, corner);
        var windowClass = new ImGuiWindowClass
        {
            ViewportFlagsOverrideSet = ImGuiViewportFlags.NoDecoration | ImGuiViewportFlags.NoTaskBarIcon |
                ImGuiViewportFlags.NoFocusOnAppearing,
        };
        ImGui.SetNextWindowClass(ref windowClass);
        PreferGameViewport(pos, new Vector2(size));
        ImGui.SetNextWindowPos(pos, ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(size), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNavFocus;
        var mouse = ImGui.GetMousePos();
        bool inTriangle = shape.Contains(mouse);
        var nativeClose = inTriangle && GameGui is { } game ? InventoryCloseButton.HitTest(game, mouse) : null;
        if (nativeClose != null || mouse.X >= pos.X && mouse.X < pos.X + size &&
            mouse.Y >= pos.Y && mouse.Y < pos.Y + size && !inTriangle)
            flags |= ImGuiWindowFlags.NoMouseInputs;
        flags |= WindowMouse.Flags(MouseClickThrough?.Invoke() == true);
        var visible = ImGui.Begin($"###LocalToolkit.WinMan.Expand.{group.Id}", flags);
        try
        {
            if (!visible) return;
            var window = ImGuiP.GetCurrentWindow();
            UpdateHostTopMost(window);
            // The restored host and its active tab must never take the next click here.
            ImGuiP.BringWindowToDisplayFront(window);
            shape = CornerTriangle.Create(ImGui.GetWindowPos(), size, corner);
            ClipCornerViewport(window, corner, size);
            bool interactive = (flags & ImGuiWindowFlags.NoMouseInputs) == 0 && shape.Contains(mouse);
            var clicked = ImGui.InvisibleButton("##Expand", new Vector2(size)) && interactive &&
                shape.Contains(ImGui.GetIO().MouseClickedPos[0]);
            var hovered = interactive && ImGui.IsItemHovered();
            if (inTriangle && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                log.Information("[窗口组合] 角落点击，背包关闭键 {Panel}，三角接收 {Captured}。",
                    nativeClose ?? "无", hovered);
            var pressed = hovered && ImGui.IsItemActive();
            var show = !config.CornerButtonHoverOnly || hovered;
            var color = CornerViewportColor(window, show ? CornerButtonTint(config, hovered, pressed) : 0u);
            if ((color >> 24) != 0)
                ImGui.GetWindowDrawList().AddTriangleFilled(shape.Origin, shape.A, shape.B, color);
            if (hovered && config.Groups.Count > 1)
                ImGui.SetTooltip($"{group.Title} · {(collapsed ? "展开" : "收起")}");
            if (clicked)
            {
                group.PendingCollapse = !collapsed;
                if (collapsed)
                {
                    group.Collapsed = false;
                    save();
                }
            }
        }
        finally
        {
            if (visible && nativeClose == null && shape.Contains(mouse)) RecordGroupMouse();
            ImGui.End();
            ImGui.PopStyleVar(4);
        }
    }

    private readonly record struct CornerTriangle(Vector2 Origin, Vector2 A, Vector2 B)
    {
        internal static CornerTriangle Create(Vector2 pos, float size, ExpandButtonCorner corner)
        {
            var left = corner is ExpandButtonCorner.TopLeft or ExpandButtonCorner.BottomLeft;
            var top = corner is ExpandButtonCorner.TopLeft or ExpandButtonCorner.TopRight;
            var origin = pos + new Vector2(left ? 0 : size, top ? 0 : size);
            var x = origin + new Vector2(left ? size : -size, 0);
            var y = origin + new Vector2(0, top ? size : -size);
            // ImGui filled paths use clockwise winding, including mirrored corners.
            return left == top ? new(origin, x, y) : new(origin, y, x);
        }

        internal bool Contains(Vector2 mouse)
        {
            var min = Vector2.Min(A, B);
            var max = Vector2.Max(A, B);
            if (mouse.X < min.X || mouse.Y < min.Y || mouse.X >= max.X || mouse.Y >= max.Y)
                return false;
            var distance = Vector2.Abs(new Vector2(MathF.Floor(mouse.X), MathF.Floor(mouse.Y)) + new Vector2(0.5f) - Origin);
            return distance.X + distance.Y <= max.X - min.X;
        }
    }

    internal static Vector2 CornerPosition(ScreenRect area, ExpandButtonCorner corner, float size, int slot)
    {
        const float spacing = 6f;
        var step = size + spacing;
        var columns = Math.Max(1, (int)((area.Width + spacing) / step));
        var x = slot % columns * step;
        var y = slot / columns * step;
        var left = corner is ExpandButtonCorner.TopLeft or ExpandButtonCorner.BottomLeft;
        var bottom = corner is ExpandButtonCorner.BottomLeft or ExpandButtonCorner.BottomRight;
        var maxX = Math.Max(area.X, area.Right - size);
        var maxY = Math.Max(area.Y, area.Bottom - size);
        return new Vector2(Math.Clamp(left ? area.X + x : maxX - x, area.X, maxX),
            Math.Clamp(bottom ? maxY - y : area.Y + y, area.Y, maxY));
    }
}
