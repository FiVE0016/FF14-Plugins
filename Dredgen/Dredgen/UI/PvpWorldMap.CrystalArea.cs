using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    internal Action<uint, string>? ReportCrystalArea { get; init; }
    private bool crystalDrawConfirmed;
    private uint crystalAreaZone;
    private bool crystalAreaOpen, crystalPressed;
    private int crystalInputFrame = -1;
    private Vector2 crystalPressAt;
    private Vector4? crystalPlacement;
    private Vector2 crystalScreen, crystalCenter;
    private float crystalZoom = 1;

    internal void CrystalAreaZone(uint zone)
    {
        if (zone == crystalAreaZone) return;
        var next = PvpMapSheet.Find(zone)?.IsCrystal == true ? zone : 0;
        if (next == crystalAreaZone) return;
        Wheel?.ClearClick();
        crystalAreaZone = next;
        crystalPressed = crystalAreaOpen = false;
        crystalInputFrame = -1;
        crystalPlacement = null;
    }

    internal void ToggleCrystalArea(uint zone, string source)
    {
        CrystalAreaZone(zone);
        if (crystalAreaZone == 0) return;
        crystalAreaOpen = !crystalAreaOpen;
        crystalDrawConfirmed = false;
        crystalPlacement = null;
        crystalZoom = 1;
        ReportCrystalArea?.Invoke(zone, source + (crystalAreaOpen ? "展开" : "收起"));
    }

    // Observe a press and a release over the same visible map. A drag to
    // rotate the game camera never becomes a map click on its way back.
    private unsafe void CrystalAreaInput(uint zone, Configuration cfg, PvpNativeMini mini)
    {
        CrystalAreaZone(zone);
        if (crystalAreaZone == 0) return;
        var frame = ImGui.GetFrameCount();
        if (frame == crystalInputFrame) return;
        if (frame != crystalInputFrame + 1) crystalPressed = false;
        crystalInputFrame = frame;
        var mouse = ImGui.GetMousePos();
        if (!ImGui.IsMousePosValid() || ImGui.GetCurrentContext().HoveredWindow.Handle != null ||
            ImGui.IsAnyItemActive() || ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup) ||
            ShortcutKeys.Held(cfg.OriginalMapKey) || cfg.MouseClickThrough && !ShortcutKeys.Held(cfg.InteractKey) ||
            !InMiniView(mouse - mini.Center, mini.Radius, cfg.PvpMap.SquareMinimap) ||
            miniLayers.Covered(mouse, mouse + Vector2.One))
        {
            Wheel?.ClearClick();
            crystalPressed = false;
            return;
        }
        var threshold = Math.Max(3f, ImGui.GetIO().MouseDragThreshold);
        // A background draw list does not own the mouse. Dalamud can omit
        // both button events from ImGui. Use one input source per frame.
        if (Wheel is { Active: true } input)
        {
            crystalPressed = false;
            var origin = ImGui.GetMainViewport().Pos;
            var click = input.PollClick(mouse - origin, mini.Center - origin, mini.Radius,
                cfg.PvpMap.SquareMinimap, threshold);
            if (click is { } hit)
            {
                var down = origin + hit.Down;
                var up = origin + hit.Up;
                if (miniLayers.Covered(down, down + Vector2.One) || miniLayers.Covered(up, up + Vector2.One))
                    ReportCrystalArea?.Invoke(zone, "点击处被界面遮挡");
                else ToggleCrystalArea(zone, "单击小图");
            }
            return;
        }
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            crystalPressed = true;
            crystalPressAt = mouse;
        }
        if (!crystalPressed) return;
        if (Vector2.DistanceSquared(crystalPressAt, mouse) > threshold * threshold ||
            ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            crystalPressed = false;
            return;
        }
        if (!ImGui.IsMouseReleased(ImGuiMouseButton.Left)) return;
        crystalPressed = false;
        ToggleCrystalArea(zone, "界面单击");
    }

    internal static Vector4 CrystalAreaBounds(Vector2 origin, Vector2 viewport, float unit, Vector4? saved)
    {
        if (!(unit > 0) || !float.IsFinite(unit + (origin + viewport).LengthSquared()) ||
            viewport.X < 160 || viewport.Y < 160) return default;
        var margin = MathF.Min(MathF.Round(unit), MathF.Min(viewport.X, viewport.Y) * .06f);
        var header = MathF.Round(2.1f * unit);
        var start = new Vector2(margin);
        var side = Math.Clamp(MathF.Round(unit * 35), 360, 780);
        if (saved is { } area && float.IsFinite(area.LengthSquared()) && area.X >= 0 && area.Y >= 0 &&
            area.X < viewport.X * .5f && area.Y < viewport.Y * .5f && area.Z >= 200 && area.W >= 200 &&
            area.X + area.Z <= viewport.X && area.Y + area.W <= viewport.Y)
        {
            start = new(area.X, area.Y);
            side = MathF.Min(area.Z, area.W - header);
        }
        side = MathF.Floor(MathF.Min(side, MathF.Min(viewport.X - start.X, viewport.Y - start.Y - header) - margin));
        return side >= Math.Max(120, unit * 7) ? new(origin + start, side, side + header) : default;
    }

    private void DrawCrystalArea(PvpCombatModule combat, Configuration cfg, PvpMapSheet sheet,
        PvpTerrain terrain, PvpMapFrame frame, float unit)
    {
        var viewport = ImGui.GetMainViewport();
        if (crystalPlacement == null || crystalScreen != viewport.Size)
        {
            crystalScreen = viewport.Size;
            crystalPlacement = combat.CrystalAreaAnchor(crystalScreen) ?? Vector4.Zero;
            crystalCenter = sheet.Center;
            crystalZoom = 1;
        }
        var box = CrystalAreaBounds(viewport.Pos, viewport.Size, unit, crystalPlacement);
        if (box.Z <= 0) return;
        var top = new Vector2(box.X, box.Y);
        var size = new Vector2(box.Z, box.W);
        var header = box.W - box.Z;
        ImGui.SetNextWindowViewport(viewport.ID);
        ImGui.SetNextWindowPos(top, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | WindowMouse.Flags(cfg.MouseClickThrough);
        var visible = ImGui.Begin("###Dredgen.CrystalArea", flags);
        try
        {
            if (!visible) return;
            var draw = ImGui.GetWindowDrawList();
            var colors = cfg.PvpRadarColors;
            var ink = colors.HudText;
            var end = top + size;
            var start = top + new Vector2(0, header);
            var control = new Vector2(end.X - header, top.Y);
            draw.AddRectFilled(top, new Vector2(end.X, start.Y), colors.HudBack | 0xFF000000u);
            var counts = CountPlayers(frame);
            var title = $"{sheet.Name}   ·   敌 {counts.Enemies}   友 {counts.Allies}";
            if (ImGui.CalcTextSize(title).X > size.X - header * 2) title = sheet.Name;
            DredgenTheme.Label(draw, top + new Vector2(.7f * unit, (header - unit) * .5f), ink, title);
            ImGui.SetCursorScreenPos(control);
            if (ImGui.InvisibleButton("##close", new Vector2(header))) ToggleCrystalArea(frame.Zone, "关闭键");
            if (ImGui.IsItemHovered())
            {
                draw.AddRectFilled(control, control + new Vector2(header), 0x503D46EA);
                ImGui.SetTooltip("收起战术大地图");
            }
            var middle = control + new Vector2(header * .5f);
            var diagonal = new Vector2(header * .16f);
            draw.AddLine(middle - diagonal, middle + diagonal, ink, 1.6f);
            diagonal.X = -diagonal.X;
            draw.AddLine(middle - diagonal, middle + diagonal, ink, 1.6f);
            ImGui.SetCursorScreenPos(start);
            ImGui.InvisibleButton("##arena", end - start);
            var hover = ImGui.IsItemHovered();
            var mouse = ImGui.GetMousePos();
            var axes = LargeAxes(cfg.PvpMap, frame, ShortcutKeys.Held(cfg.NorthUpKey));
            // Fit the complete square even while the camera faces diagonally.
            var span = sheet.Span * (axes is { } a ? MathF.Abs(a.Forward.X) + MathF.Abs(a.Forward.Y) : 1f);
            var camera = PvpMapProjection.FitCanvas(start, end - start, crystalCenter, span, crystalZoom);
            var wheel = ImGui.GetIO().MouseWheel;
            if (hover && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) crystalZoom = 1;
            else if (hover && wheel != 0 && float.IsFinite(wheel))
            {
                var next = Math.Clamp(crystalZoom * MathF.Pow(1.2f, wheel), 1, PvpMapProjection.MaxZoom);
                crystalCenter = ZoomAt(camera, mouse, next / crystalZoom, axes);
                crystalZoom = next;
            }
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left) && crystalZoom > 1)
                crystalCenter -= WorldDelta(ImGui.GetIO().MouseDelta, camera.PixelsPerMeter, axes);
            var half = new Vector2(sheet.Span * .5f);
            crystalCenter = crystalZoom == 1 ? sheet.Center :
                Vector2.Clamp(crystalCenter, sheet.Center - half, sheet.Center + half);
            camera = PvpMapProjection.FitCanvas(start, end - start, crystalCenter, span, crystalZoom);
            draw.PushClipRect(start, end, true);
            try
            {
                draw.AddRectFilled(start, end, colors.Canvas | 0xFF000000u);
                terrain.Draw(draw, camera, cfg.PvpMap, axes, 0, colors);
                DrawBattlefield(draw, combat, frame, camera, start, end, unit, colors, mouse, hover, out _, axes);
                DrawScale(draw, start, end, camera.PixelsPerMeter, unit, axes, colors);
            }
            finally { draw.PopClipRect(); }
            draw.AddRect(top, end, PvpRadarColors.Opacity(ink, 112));
            if (crystalAreaOpen && !crystalDrawConfirmed)
            {
                crystalDrawConfirmed = true;
                ReportCrystalArea?.Invoke(frame.Zone, "左上角大图已绘制");
            }
        }
        finally
        {
            WindowMouse.Finish();
            ImGui.End();
            ImGui.PopStyleVar(2);
        }
    }
}
