using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;

namespace LocalToolkit;

internal static class PluginNotice
{
    // Read only when a user opens the relevant settings or invokes an action.
    // Never infer installation from an unavailable IPC, a busy route or a version check.
    private static PluginNoticePolicy? Read(IDalamudPluginInterface pi)
    {
        try
        {
            var result = new PluginNoticePolicy();
            var any = false;
            foreach (var plugin in pi.InstalledPlugins)
            {
                any = true;
                result = result.Observe(plugin.InternalName, plugin.IsLoaded);
            }
            return any ? result : null;
        }
        catch (Exception) { return null; } // Installer or plugin list changing.
    }

    // Commands take a fresh snapshot. Only the UI reuses a short-lived result.
    internal static string? Missing(IDalamudPluginInterface? pi, PluginNeed need) =>
        pi == null ? null : Read(pi)?.Missing(need);

    private sealed class PanelCache
    {
        private long next;
        private PluginNoticePolicy? snapshot;

        internal PluginNoticePolicy? Get(IDalamudPluginInterface pi)
        {
            var now = Environment.TickCount64;
            if (now >= next)
            {
                next = now + 750;
                snapshot = Read(pi);
            }
            return snapshot;
        }
    }

    private static readonly ConditionalWeakTable<IDalamudPluginInterface, PanelCache> Panels = new();

    internal static string? PanelMissing(IDalamudPluginInterface? pi, PluginNeed need, PluginNeed also = PluginNeed.None) =>
        pi == null ? null : Panels.GetValue(pi, static _ => new()).Get(pi)?.Missing(need, also);

    internal static void Draw(IDalamudPluginInterface? pi, PluginNeed need, string? feature = null,
        PluginNeed also = PluginNeed.None)
    {
        if (PanelMissing(pi, need, also) is not { } hint) return;
        ImGui.PushStyleColor(ImGuiCol.Text, ToolboxUi.Accent);
        ImGui.PushTextWrapPos(0f);
        try
        {
            var label = feature == null ? "" : $"「{feature}」";
            ImGui.TextUnformatted($"{label}{hint}");
        }
        finally
        {
            ImGui.PopTextWrapPos();
            ImGui.PopStyleColor();
        }
    }
}
