using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    private enum CrystalPart { None, Map, Pan, Move, Resize, Lock, Close }
    private (CrystalPart Part, int Frame, Vector2 Press, Vector4 Start, Vector2 Origin, Vector2 Screen,
        bool Locked, bool Dragged) crystalDrag;

    private static float CrystalSide(float side, Vector2 screen, float unit)
    {
        var limit = MathF.Floor(Math.Min(screen.X, screen.Y));
        return Math.Clamp(MathF.Round(side), Math.Min(limit, Math.Max(200, MathF.Ceiling(unit * 10))), limit);
    }

    internal static Vector4 CrystalLayoutBounds(Vector2 origin, Vector2 viewport, float unit,
        Vector4? native, Configuration cfg)
    {
        var anchor = new Vector2(cfg.PvpCrystalAreaX, cfg.PvpCrystalAreaY);
        if (cfg.PvpCrystalAreaSize <= 0 || !float.IsFinite(anchor.LengthSquared()))
            return CrystalAreaBounds(origin, viewport, unit, native);
        if (viewport.X < 160 || viewport.Y < 160 || !(unit > 0) ||
            !float.IsFinite(unit + (origin + viewport).LengthSquared())) return default;
        var side = CrystalSide(cfg.PvpCrystalAreaSize, viewport, unit);
        var free = viewport - new Vector2(side);
        var offset = Vector2.Round(Vector2.Clamp(anchor, Vector2.Zero, Vector2.One) * free);
        return new(origin + Vector2.Min(offset, free), side, side);
    }

    private static CrystalPart CrystalHit(Vector4 box, Vector2 mouse, float unit, bool locked)
    {
        var right = box.X + box.Z - mouse.X;
        var down = mouse.Y - box.Y;
        if (right < 0 || right > box.Z || down < 0 || down > box.W) return CrystalPart.None;
        var button = 2.1f * unit;
        if (down <= button && right <= 2 * button) return right <= button ? CrystalPart.Close : CrystalPart.Lock;
        if (!locked && right <= button && box.W - down <= button) return CrystalPart.Resize;
        return CrystalPart.Map;
    }

    // Position the actual ImGui window before Begin. Use total motion from the press,
    // so hitting a screen edge never makes the pointer drift away from the handle.
    private Vector4 PreviewCrystalLayout(Vector4 box, Vector2 origin, Vector2 screen, float unit, Configuration cfg)
    {
        if (crystalDrag.Part == CrystalPart.None) return box;
        if (ImGui.GetFrameCount() != crystalDrag.Frame + 1 ||
            crystalDrag.Origin != origin || crystalDrag.Screen != screen ||
            crystalDrag.Locked != cfg.PvpCrystalAreaLocked || !ImGui.IsMousePosValid() ||
            cfg.MouseClickThrough && !ShortcutKeys.Interacting ||
            !ImGui.IsMouseDown(ImGuiMouseButton.Left) && !ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            crystalDrag = default;
            return box;
        }
        var delta = ImGui.GetMousePos() - crystalDrag.Press;
        var threshold = Math.Max(3, ImGui.GetIO().MouseDragThreshold);
        crystalDrag.Dragged |= delta.LengthSquared() >= threshold * threshold;
        if (!crystalDrag.Dragged || crystalDrag.Part is not (CrystalPart.Move or CrystalPart.Resize)) return box;
        var start = crystalDrag.Start;
        var at = new Vector2(start.X, start.Y) - origin;
        var side = start.Z;
        if (crystalDrag.Part == CrystalPart.Move) at += delta;
        else
        {
            // Same-direction drags use the longer axis. Opposing axes cancel
            // continuously when the pointer crosses the opposite diagonal.
            var change = MathF.Max(0, MathF.Max(delta.X, delta.Y)) + MathF.Min(0, MathF.Min(delta.X, delta.Y));
            side = CrystalSide(side + change, screen, unit);
        }
        var offset = Vector2.Clamp(Vector2.Round(at), Vector2.Zero, screen - new Vector2(side));
        return new(origin + offset, side, side);
    }

    private void CrystalLayoutInput(ToolboxPreferences prefs, Vector4 box, Vector2 origin, Vector2 screen, float unit)
    {
        var cfg = prefs.Current;
        if (cfg.MouseClickThrough && !ShortcutKeys.Interacting || !ImGui.IsMousePosValid())
        {
            crystalDrag = default;
            return;
        }
        var mouse = ImGui.GetMousePos();
        var frame = ImGui.GetFrameCount();
        var locked = cfg.PvpCrystalAreaLocked;
        var hit = CrystalHit(box, mouse, unit, locked);
        if (ImGui.IsItemActivated())
        {
            var part = hit;
            if (part == CrystalPart.Map)
            {
                var reset = crystalZoom > 1 && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
                if (reset) crystalZoom = 1;
                part = reset || locked || crystalZoom > 1 ? CrystalPart.Pan : CrystalPart.Move;
            }
            crystalDrag = (part, frame, mouse, box, origin, screen, locked, false);
        }
        if (crystalDrag.Part == CrystalPart.None) return;
        if (ImGui.IsItemActive())
        {
            crystalDrag.Frame = frame;
            return;
        }

        var drag = crystalDrag;
        crystalDrag = default;
        if (!ImGui.IsMouseReleased(ImGuiMouseButton.Left) || !ImGui.IsItemDeactivated()) return;
        string? error = null;
        if (!drag.Dragged && drag.Part == hit)
        {
            if (hit == CrystalPart.Close) ToggleCrystalArea(crystalAreaZone, "关闭键");
            if (hit == CrystalPart.Lock)
                error = MaintenancePanel.SaveCrystalLayout(prefs, next => next.PvpCrystalAreaLocked = !locked);
        }
        else if (!locked && drag.Dragged && drag.Part is (CrystalPart.Move or CrystalPart.Resize) && box != drag.Start)
        {
            var free = screen - new Vector2(box.Z);
            error = MaintenancePanel.SaveCrystalLayout(prefs, next =>
            {
                next.PvpCrystalAreaSize = (int)box.Z;
                next.PvpCrystalAreaX = free.X > 0 ? (box.X - origin.X) / free.X : 0;
                next.PvpCrystalAreaY = free.Y > 0 ? (box.Y - origin.Y) / free.Y : 0;
            });
        }
        if (error != null) ReportCrystalArea?.Invoke(crystalAreaZone, error);
    }

    private void DrawCrystalTools(ImDrawListPtr draw, Vector4 box, float unit, PvpRadarColors colors,
        bool locked, CrystalPart hit, string name, MapCounts counts)
    {
        var button = 2.1f * unit;
        var end = new Vector2(box.X + box.Z, box.Y + box.W);
        var close = new Vector2(end.X, box.Y) + new Vector2(-.5f, .5f) * button;
        var padlock = close - new Vector2(button, 0);
        var ink = colors.HudText;
        var back = PvpRadarColors.Opacity(colors.HudBack, 220);
        draw.AddCircleFilled(close, .42f * button, hit == CrystalPart.Close ? 0xDE3D46BA : back, 24);
        var diagonal = new Vector2(button * .15f);
        draw.AddLine(close - diagonal, close + diagonal, ink, 1.6f);
        diagonal.X = -diagonal.X;
        draw.AddLine(close - diagonal, close + diagonal, ink, 1.6f);

        draw.AddCircleFilled(padlock, .42f * button, hit == CrystalPart.Lock ? 0xE050504D : back, 24);
        var r = unit * .25f;
        var shackle = padlock - Vector2.UnitY * r;
        draw.PathArcTo(shackle, r, MathF.PI, MathF.Tau, 12);
        draw.PathStroke(ink, ImDrawFlags.None, 1.6f);
        draw.AddLine(shackle - new Vector2(r, 0), padlock + new Vector2(-r, .5f * r), ink, 1.6f);
        if (locked) draw.AddLine(shackle + new Vector2(r, 0), padlock + new Vector2(r, 0), ink, 1.6f);
        var left = padlock + new Vector2(-1.5f * r, locked ? -.2f * r : .4f * r);
        draw.AddRectFilled(left, left + new Vector2(3 * r, 1.9f * r), ink, .4f * r);
        if (!locked)
        {
            for (var i = 1; i <= 3; ++i)
            {
                var corner = end - new Vector2(.27f * unit);
                var length = .42f * unit * i;
                draw.AddLine(corner - Vector2.UnitX * length, corner - Vector2.UnitY * length, ink, 1.6f);
            }
        }
        if (hit == CrystalPart.Close) ImGui.SetTooltip("收起战术大地图");
        if (hit == CrystalPart.Lock) ImGui.SetTooltip(locked ? "解锁位置和大小" : "锁定位置和大小");
        if (hit == CrystalPart.Resize || crystalDrag.Part == CrystalPart.Resize)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNwse);
            ImGui.SetTooltip($"拖动调整大小 · {box.Z:0} px");
        }
        else if (crystalDrag is { Part: CrystalPart.Move, Dragged: true }) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        else if (hit == CrystalPart.Map && !ImGui.IsItemActive() &&
                 Vector2.DistanceSquared(ImGui.GetMousePos(), new Vector2(end.X - 1.55f * unit, box.Y + 3.65f * unit)) < 2 * unit * unit)
            ImGui.SetTooltip($"{name}  ·  敌 {counts.Enemies}  友 {counts.Allies}");
    }
}
