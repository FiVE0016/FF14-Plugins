using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    private static Vector2 ZoomOrigin(PvpNativeMini mini, float side, Vector2 origin, Vector2 viewport,
        PvpMinimapInfoSide info)
    {
        var right = mini.Center.X + mini.Radius + 3;
        var left = mini.Center.X - mini.Radius - side - 3;
        var x = info == PvpMinimapInfoSide.Right && left >= origin.X || right + side > origin.X + viewport.X
            ? left : right;
        return new(MathF.Floor(x), MathF.Floor(mini.Center.Y - side));
    }

    private bool SwitchPosition(PvpMapSettings settings, PvpNativeMini mini, bool crystal, ref float side,
        Vector2 origin, Vector2 viewport, out Vector2 pos)
    {
        // The free strip between the two native hit boxes crosses the edge of
        // the disk. Fit the input window itself, not just its painted arrows.
        var gap = miniLayers.ZoomGap;
        var room = MathF.Min(gap.Z - gap.X, gap.W - gap.Y);
        if (!crystal && room >= 8)
        {
            side = MathF.Min(side, MathF.Floor(room - 1));
            pos = new(MathF.Round((gap.X + gap.Z - side) * .5f), MathF.Round((gap.Y + gap.W - side) * .5f));
            var end = pos + new Vector2(side);
            return pos.X >= origin.X && pos.Y >= origin.Y && end.X <= origin.X + viewport.X &&
                end.Y <= origin.Y + viewport.Y && !miniLayers.WindowCovered(pos, end);
        }
        var zoom = ZoomOrigin(mini, side, origin, viewport, settings.MinimapInfoSide);
        var bottom = zoom + new Vector2(0, side * 2 + 2);
        var top = zoom - new Vector2(0, side + 2);
        var right = new Vector2(mini.Center.X + mini.Radius + 3, mini.Center.Y - side * .5f);
        var left = new Vector2(mini.Center.X - mini.Radius - side - 3, right.Y);
        Span<Vector2> candidates = [bottom, top, right, left];
        foreach (var p in candidates)
        {
            pos = new(MathF.Floor(p.X), MathF.Floor(p.Y));
            var end = pos + new Vector2(side);
            if (pos.X < origin.X || pos.Y < origin.Y || end.X > origin.X + viewport.X ||
                end.Y > origin.Y + viewport.Y || miniLayers.Covered(pos, end)) continue;
            if (crystal && pos.X < zoom.X + side && end.X > zoom.X &&
                pos.Y < zoom.Y + 2 * side && end.Y > zoom.Y) continue;
            if (!crystal)
            {
                var near = Vector2.Clamp(mini.Center, pos, end);
                if (InMiniView(near - mini.Center, mini.Radius, settings.SquareMinimap)) continue;
            }
            return true;
        }
        pos = default;
        return false;
    }

    // A single small input rectangle, separate from both radar and zoom controls.
    // Keep an identical ID and position on both sides of a map switch.
    internal bool DrawSwitchButton(Configuration cfg, PvpNativeMini mini, bool crystal, bool original,
        float unit, Vector2 origin, Vector2 viewport)
    {
        var side = MathF.Round(Math.Clamp(1.4f * unit, 18, 36));
        if (!cfg.PvpMap.SwitchButton || !SwitchPosition(cfg.PvpMap, mini, crystal, ref side, origin, viewport, out var pos))
            return false;
        ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
        ImGui.SetNextWindowPos(pos, ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(side), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus |
            ImGuiWindowFlags.NoNav | WindowMouse.Flags(cfg.MouseClickThrough);
        var visible = ImGui.Begin("###Dredgen.MapSwitch", flags);
        try
        {
            if (MinimapLayerLink.Current != null) ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
            if (!visible) return false;
            var clicked = ImGui.InvisibleButton("##switch-map", new Vector2(side));
            var hover = ImGui.IsItemHovered();
            var draw = ImGui.GetWindowDrawList();
            var mid = pos + new Vector2(side * .5f);
            var ink = original ? cfg.PvpRadarColors.OriginalSwitch : cfg.PvpRadarColors.TacticalSwitch;
            draw.AddCircleFilled(mid, side * .47f, hover ? 0xFA302335 : 0xF3120D14, 28);
            var stroke = MathF.Min(1.7f, side * .095f);
            draw.AddCircle(mid, side * .45f, ink, 28, MathF.Min(stroke, 1.5f));
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var tip = mid + new Vector2(.235f, -.105f) * (side * sign);
                var dx = new Vector2(.11f * side * sign, 0);
                var dy = new Vector2(0, .105f * side * sign);
                draw.AddLine(tip - 4 * dx, tip, ink, stroke);
                draw.AddLine(tip, tip - dx - dy, ink, stroke);
            }
            if (hover) ImGui.SetTooltip(original ? "当前为原版地图，点击返回 DREDGEN" : "当前为 DREDGEN 地图，点击切换至原版");
            return clicked;
        }
        finally
        {
            WindowMouse.Finish();
            ImGui.End();
            ImGui.PopStyleVar(3);
        }
    }
}
