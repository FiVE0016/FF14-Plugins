using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit.WinMan;

internal sealed unsafe partial class DockManager
{
    // An independent viewport can have an opaque platform background even when
    // ImGui draws no background. Clip only the button's own borderless HWND.
    private readonly Dictionary<uint, (nint Handle, int Size, ExpandButtonCorner Corner)> cornerRegions = [];

    private static uint CornerViewportColor(ImGuiWindowPtr window, uint color)
    {
        if (!window.ViewportOwned || window.Viewport.Handle == null) return color;
        ref var view = ref window.Viewport.Handle->ImGuiViewport;
        if (view.ID != window.ID || view.ID == ImGui.GetMainViewport().ID ||
            ImGui.GetPlatformIO().PlatformSetWindowAlpha == null) return color;
        // The detached surface may clear to opaque black. Apply alpha once to the
        // platform surface and leave its RGB fill solid. Keep a live hit region at zero.
        var alpha = color >> 24;
        window.Viewport.Handle->Alpha = Math.Max(1u, alpha) / 255f;
        return alpha == 0 ? 0u : color | 0xFF000000u;
    }

    private void ClipCornerViewport(ImGuiWindowPtr window, ExpandButtonCorner corner, float size)
    {
        if (!window.ViewportOwned || window.Viewport.Handle == null) return;
        var view = window.Viewport.Handle->ImGuiViewport;
        var main = ImGui.GetMainViewport();
        var hwnd = (nint)view.PlatformHandle;
        if (view.ID != window.ID || view.ID == main.ID || hwnd == 0 || hwnd == (nint)main.PlatformHandle ||
            view.Size != new Vector2(size) || size is < 1 or > 48) return;

        var key = (hwnd, (int)size, corner);
        if (!ImGui.IsWindowAppearing() && cornerRegions.GetValueOrDefault(window.ID) == key) return;
        if (GetWindowThreadProcessId(hwnd, out var process) == 0 || process != (uint)Environment.ProcessId ||
            !GetWindowRect(hwnd, out var rect) || rect.Right - rect.Left != size || rect.Bottom - rect.Top != size)
            return;

        var shape = CornerTriangle.Create(Vector2.Zero, size, corner);
        Point* vertices = stackalloc Point[] { new(shape.Origin), new(shape.A), new(shape.B) };
        var region = CreatePolygonRgn(vertices, 3, 1);
        if (region == 0) return;
        // Windows owns the region on success. The same viewport handles both toggle states.
        if (SetWindowRgn(hwnd, region, true) != 0)
            cornerRegions[window.ID] = key;
        else
            DeleteObject(region);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Point(Vector2 position)
    {
        public readonly int X = (int)position.X;
        public readonly int Y = (int)position.Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CornerRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out CornerRect rect);
    [DllImport("gdi32.dll")] private static extern nint CreatePolygonRgn(Point* vertices, int count, int fillMode);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
