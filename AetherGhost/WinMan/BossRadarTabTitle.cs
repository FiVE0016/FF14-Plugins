using System.Reflection;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;

namespace LocalToolkit.WinMan;

internal sealed class BossRadarTabTitle(IDalamudPluginInterface pluginInterface)
{
    internal const string WindowId = "###Boss module";
    private const string WindowType = "BossMod.BossModuleMainWindow";
    private long nextRead;
    private string? currentTitle;

    internal string Resolve(string fallback)
    {
        var now = Environment.TickCount64;
        if (now >= nextRead)
        {
            nextRead = now + 200;
            currentTitle = ReadCurrent();
        }
        return currentTitle ?? fallback;
    }

    private string? ReadCurrent()
    {
        try
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (BossProvider.IsLoaded(pluginInterface, assembly))
                    return ReadCaption(assembly);
            }
        }
        catch (Exception)
        {
            // BossMod can unload or clear its window system between these reads.
        }
        return null;
    }

    internal static string? ReadCaption(Assembly assembly)
    {
        var service = assembly.GetType("BossMod.Service");
        if (service?.GetField("WindowSystem", BindingFlags.Static | BindingFlags.Public)?.GetValue(null) is not IWindowSystem windows)
            return null;

        foreach (var window in windows.Windows)
        {
            if (window.GetType().FullName != WindowType || !window.IsOpen)
                continue;
            var name = window.WindowName;
            if (!name.EndsWith(WindowId, StringComparison.Ordinal))
                continue;
            var title = name[..^WindowId.Length].Trim();
            if (assembly.GetName().Name == "BossModReborn")
            {
                // BMR puts the class name in the window title. Prefer the live, localized
                // encounter actor for the tab, but never use it for a zone module.
                if (title.StartsWith("Boss module (", StringComparison.Ordinal) &&
                    window.GetType().GetField("_lastBossMod", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(window) is { } module &&
                    module.GetType().GetField("PrimaryActor")?.GetValue(module) is { } actor &&
                    actor.GetType().GetField("Name")?.GetValue(actor) is string boss && !string.IsNullOrWhiteSpace(boss))
                    return boss;
                if (title == "Loaded boss modules") return "已加载的首领模块";
            }
            if (title.Length > 0)
                return title;
        }
        return null;
    }
}
