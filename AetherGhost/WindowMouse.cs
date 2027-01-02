using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace LocalToolkit;

// Raw ImGui windows don't go through Dalamud's WindowHost. Use the same
// per-frame native UI gate as WindowSystem, without overriding any other owner.
internal static unsafe class WindowMouse
{
    private static readonly Action<bool>? inhibit = Bind();
    internal static bool Supported => inhibit != null;

    private static Action<bool>? Bind()
    {
        try
        {
            var property = typeof(WindowSystem).GetProperty("ShouldInhibitAtkCollisions",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            return property?.GetSetMethod(true)?.CreateDelegate<Action<bool>>();
        }
        catch (Exception) { return null; }
    }

    // The host resets this before UiBuilder.Draw. Never clear another window's request.
    internal static void Inhibit() => inhibit?.Invoke(true);

    internal static ImGuiWindowFlags Flags(bool allowThrough) =>
        !allowThrough || ShortcutKeys.Interacting ? ImGuiWindowFlags.None :
            ImGuiWindowFlags.NoMouseInputs | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize |
            ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoFocusOnAppearing;

    internal static void Finish()
    {
        if (OwnsMouse()) Inhibit();
    }

    // Also used by the combination strip, which is drawn earlier in NewFramePost.
    internal static bool OwnsMouse()
    {
        var root = ImGuiP.GetCurrentWindow().Handle;
        if (root == null || root->Hidden != 0) return false;
        if ((root->Flags & ImGuiWindowFlags.NoMouseInputs) != 0)
        {
            PassChildren(root);
            return false;
        }

        var ctx = ImGui.GetCurrentContext();
        if (BelongsTo(ctx.HoveredWindow.Handle, root)) return true;
        // Keep a drag that started here until release, even beyond the window edge.
        if (ctx.ActiveId == 0 || !BelongsTo(ctx.ActiveIdWindow.Handle, root)) return false;
        return ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseDown(ImGuiMouseButton.Right) ||
               ImGui.IsMouseDown(ImGuiMouseButton.Middle);
    }

    private static bool BelongsTo(ImGuiWindow* window, ImGuiWindow* root)
    {
        if (window == null || window->Hidden != 0 || (window->Flags & ImGuiWindowFlags.NoMouseInputs) != 0 ||
            window->ViewportId != ImGui.GetMainViewport().ID) return false;
        // A popup may extend past its parent, and a docked tab can have a shared root.
        for (var depth = 0; window != null && depth < 64; depth++)
        {
            if (window == root) return true;
            if ((window->Flags & (ImGuiWindowFlags.ChildWindow | ImGuiWindowFlags.Popup)) == 0) return false;
            window = window->ParentWindowInBeginStack;
        }
        return false;
    }

    private static void PassChildren(ImGuiWindow* root)
    {
        // BeginChild does not consistently inherit NoMouseInputs. Only touch our own
        // submitted children. Begin rebuilds the flags next frame.
        var list = root->DC.ChildWindows;
        for (var i = 0; i < list.Size; ++i)
        {
            ImGuiWindowPtr child = list[i];
            if (child.Handle == null || !child.Active || child.Handle->ParentWindow != root ||
                (child.Flags & (ImGuiWindowFlags.Popup | ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.Modal)) != 0) continue;
            child.Handle->Flags |= ImGuiWindowFlags.NoMouseInputs | ImGuiWindowFlags.NoScrollWithMouse;
            PassChildren(child.Handle);
        }
    }
}
