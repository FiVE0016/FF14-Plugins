using System.Collections.Concurrent;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;

namespace LocalToolkit.WinMan;

internal sealed unsafe partial class DockManager
{
    internal readonly record struct InterruptedOwner(ManagedMember Member, string Owner, long Started, long NextCheck);
    internal readonly ConcurrentQueue<InterruptedOwner> Interrupted = new();

    internal void OwnerChanged(string[] owners)
    {
        if (owners.Length == 0) return;
        actions.Enqueue(() =>
        {
            var frame = ImGui.GetFrameCount();
            foreach (var group in config.Groups)
            foreach (var member in group.Members)
                if (owners.Contains(member.LiveOwner, StringComparer.OrdinalIgnoreCase))
                    InterruptOwner(member, frame);
        });
    }

    private bool OwnerMissing(ManagedMember member)
    {
        if (pi == null || member.LiveOwner.Length == 0 || member.LiveOwner == "LocalToolkit") return false;
        try
        {
            foreach (var plugin in pi.InstalledPlugins)
                if (plugin != null && string.Equals(plugin.InternalName, member.LiveOwner, StringComparison.OrdinalIgnoreCase))
                    return !plugin.IsLoaded;
        }
        catch (Exception) { /* ActivePluginsChanged will retry when the inventory settles. */ }
        return false;
    }

    private void InterruptOwner(ManagedMember member, int frame)
    {
        if (!member.OwnerInterrupted(frame)) return;
        var now = Environment.TickCount64;
        Interrupted.Enqueue(new(member, member.LiveOwner, now, now + 1200));
    }
}

internal sealed partial class WindowManagerModule
{
    private void OnWindowOwnerChanged(IActivePluginsChangedEventArgs args)
    {
        // This callback may arrive on a worker. All layout changes are deferred
        // to the render thread. A related plugin changing must not affect others.
        if (!disposed && args.Kind is PluginListInvalidationKind.Unloaded or PluginListInvalidationKind.Loaded)
            manager?.OwnerChanged(args.AffectedInternalNames.ToArray());
    }

    private long nextOwnerCheck;

    private void RestoreInterruptedOwners()
    {
        if (manager == null || manager.Interrupted.IsEmpty || restoreAt != null) return;
        long now = Environment.TickCount64;
        if (now < nextOwnerCheck) return;
        nextOwnerCheck = now + 300;
        // Plugin entry points sometimes toggle instead of opening a window.
        // Wait for an automatic redraw first, then call each UI at most once.
        var requested = new HashSet<(string, bool)>();
        var queue = manager.Interrupted;
        var count = queue.Count;
        while (count-- > 0 && queue.TryDequeue(out var item))
        {
            var member = item.Member;
            if (member.LiveOwner != item.Owner || now - item.Started >= 60_000 ||
                !CanStillRestore(member) || IsSettingsWindow(member) || BossWindowLink.IsAuxiliary(member)) continue;
            if (item.NextCheck > now) { queue.Enqueue(item); continue; }
            try
            {
                var plugin = FindPluginFor(member);
                if (plugin == null || !plugin.IsLoaded)
                {
                    queue.Enqueue(item with { NextCheck = now + 1000 });
                    continue;
                }
                var settings = ShouldOpenConfig(member, plugin);
                if ((!settings && !plugin.HasMainUi) || !requested.Add((item.Owner, settings)) ||
                    HasRenderedEntry(plugin, settings) || member.HasRendered) continue;
                TryOpenPluginWindow(DiagnosticIds.LabelFor(member), plugin, settings);
            }
            catch (Exception ex) { log.Debug("窗口归属变化，保留启动设置。{Error}", DiagnosticPrivacy.Error(ex)); }
        }
    }
}
