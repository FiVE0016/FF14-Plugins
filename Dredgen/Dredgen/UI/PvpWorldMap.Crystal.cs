using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    internal PvpCrystalWheel? Wheel { get; set; }

    internal void FinishCrystalWheel()
    {
        if (crystalAreaZone != 0 && crystalInputFrame != ImGui.GetFrameCount()) Wheel?.ClearClick();
        if (crystalWheelFrame == -2 || crystalWheelFrame == ImGui.GetFrameCount()) return;
        crystalWheelFrame = -2;
        crystalWheelRemainder = 0;
        Wheel?.Clear();
    }

    private float crystalWheelRemainder;
    private int crystalWheelFrame = -2;
    private Vector2 crystalWheelCenter;

    // Hit-test the disk already drawn on the background list. No invisible window
    // over the terrain: a click or drag must continue to reach the game normally.
    private unsafe void DrawCrystalWheel(ToolboxPreferences prefs, PvpNativeMini mini)
    {
        var io = ImGui.GetIO();
        var cfg = prefs.Current;
        var mouse = ImGui.GetMousePos();
        var frame = ImGui.GetFrameCount();
        if (!cfg.PvpMap.CrystalWheel || !cfg.PvpMap.CrystalIndependent || ShortcutKeys.Held(cfg.OriginalMapKey) ||
            cfg.MouseClickThrough && !ShortcutKeys.Held(cfg.InteractKey) || !ImGui.IsMousePosValid() ||
            ImGui.GetCurrentContext().HoveredWindow.Handle != null || ImGui.IsAnyItemActive() ||
            ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup) ||
            !InMiniView(mouse - mini.Center, mini.Radius, cfg.PvpMap.SquareMinimap) ||
            miniLayers.Covered(mouse, mouse + Vector2.One))
        {
            crystalWheelRemainder = 0;
            Wheel?.Clear();
            return;
        }
        if (crystalWheelFrame == frame) return;
        if (crystalWheelFrame != frame - 1 || crystalWheelCenter != mini.Center) crystalWheelRemainder = 0;
        crystalWheelFrame = frame;
        crystalWheelCenter = mini.Center;
        Wheel?.Publish(mouse - ImGui.GetMainViewport().Pos);
        // Use the framework message route exclusively when available. In standalone
        // ImGui hosts (including offline tests), the event is already in IO.
        var wheel = Wheel is { Active: true } router ? router.Consume() : io.MouseWheel;
        if (!float.IsFinite(wheel) || wheel == 0) return;
        if (wheel * crystalWheelRemainder < 0) crystalWheelRemainder = 0;
        crystalWheelRemainder += Math.Clamp(wheel, -12, 12);
        var steps = (int)crystalWheelRemainder;
        if (steps == 0) return;
        crystalWheelRemainder -= steps;
        MaintenancePanel.StepCrystalRange(prefs, steps > 0, Math.Abs(steps));
    }

    // The standalone window has two small input targets. Keep all terrain and
    // labels on the shared background layer so neither captures game input.
    private void DrawCrystalControls(ToolboxPreferences prefs, PvpNativeMini mini, float unit,
        Vector2 origin, Vector2 viewport)
    {
        DrawCrystalWheel(prefs, mini);
        var side = MathF.Round(Math.Clamp(1.4f * unit, 18, 36));
        var size = new Vector2(side, 2 * side);
        var pos = ZoomOrigin(mini, side, origin, viewport, prefs.Current.PvpMap.MinimapInfoSide);
        var end = pos + size;
        if (pos.X < origin.X || pos.Y < origin.Y || end.X > origin.X + viewport.X ||
            end.Y > origin.Y + viewport.Y || miniLayers.Covered(pos, end)) return;
        ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
        ImGui.SetNextWindowPos(pos, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav |
            WindowMouse.Flags(prefs.Current.MouseClickThrough);
        var visible = ImGui.Begin("###Dredgen.CrystalMini", flags);
        try
        {
            if (MinimapLayerLink.Current != null) ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
            if (!visible) return;
            var draw = ImGui.GetWindowDrawList();
            for (var i = 0; i < 2; ++i)
            {
                var top = pos + new Vector2(0, i * side);
                ImGui.SetCursorScreenPos(top);
                var closer = i == 0;
                if (ImGui.InvisibleButton(closer ? "##in" : "##out", new Vector2(side)))
                    MaintenancePanel.StepCrystalRange(prefs, closer);
                var hover = ImGui.IsItemHovered();
                var center = top + new Vector2(side * .5f);
                draw.AddCircleFilled(center, side * .47f, hover ? 0xF01E1945 : 0xDF100E11, 24);
                draw.AddCircle(center, side * .45f, 0xBE787878, 24);
                var length = side * .22f;
                draw.AddLine(center - Vector2.UnitX * length, center + Vector2.UnitX * length, prefs.Current.PvpRadarColors.ZoomInk, 1.8f);
                if (closer)
                    draw.AddLine(center - Vector2.UnitY * length, center + Vector2.UnitY * length, prefs.Current.PvpRadarColors.ZoomInk, 1.8f);
                if (hover) ImGui.SetTooltip($"水晶冲突小地图{(closer ? "放大" : "缩小")} · 当前半径 {mini.Range:0} 米");
            }
        }
        finally
        {
            WindowMouse.Finish();
            ImGui.End();
            ImGui.PopStyleVar(3);
        }
    }
}
