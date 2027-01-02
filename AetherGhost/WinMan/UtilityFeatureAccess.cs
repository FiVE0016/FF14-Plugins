using System.Reflection;
using Dalamud.Plugin;

namespace LocalToolkit.WinMan;

// Only live provider-owned settings. QST overlays and AutoHook's preset storage
// are not interchangeable with the default JSON configuration on disk.
internal sealed class UtilityFeatureAccess(IDalamudPluginInterface pi)
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private sealed record Slot(Func<bool> Get, Action<bool> Write, Action? Save);

    private static bool Supported(string plugin, string key, Version? version) =>
        (plugin, key) switch
        {
            ("AutoHook", "ResetAfkTimer") => version == new Version(6, 1, 1, 7),
            ("Questionable", "RepairGear" or "ClearTimeManeuvers" or "SkipSniping" or "ConfigureTextAdvance") => version == new Version(16, 1, 0, 1),
            _ => false,
        };

    private Slot? Inspect(string plugin, string key, bool change)
    {
        var p = pi.InstalledPlugins.SingleOrDefault(x => x.InternalName == plugin);
        if (p is not { IsLoaded: true, IsDev: false } || p.Manifest?.ScheduledForDeletion != false ||
            !Supported(plugin, key, p.Version)) return null;
        var assembly = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a =>
            !a.IsDynamic && a.FullName?.StartsWith(plugin + ",", StringComparison.Ordinal) == true && a.GetName().Name == plugin && a.GetName().Version == p.Version &&
            pi.GetPlugin(a) is { IsLoaded: true } active && ReferenceEquals(p.Manifest, active.Manifest));
        if (assembly == null) return null;
        if (plugin == "AutoHook")
        {
            var type = assembly.GetType("AutoHook.Presets.Config.Configuration", true)!;
            var config = type.GetProperty("C", Static)?.GetValue(null);
            if (config?.GetType() != type || type.GetField(key) is not { IsInitOnly: false, IsStatic: false } flag ||
                flag.FieldType != typeof(bool)) return null;
            // Save() schedules the native debounced writer. Never wait for disk I/O here.
            var started = type.GetField("_savingStarted", Static)?.GetValue(null) is true;
            Action? save = change && started ? type.GetMethod("Save", Static, Type.EmptyTypes)?.CreateDelegate<Action>() : null;
            return new(() => (bool)flag.GetValue(config)!, value => flag.SetValue(config, value), save);
        }
        else
        {
            var type = assembly.GetType("Questionable.Configuration", true)!;
            var config = type.GetMethod("Instance", Static, Type.EmptyTypes)?.Invoke(null, null);
            return config?.GetType() == type ? QuestOption(config, key, change, QuestIdle) : null;
        }
    }

    private bool QuestIdle()
    {
        var running = pi.GetIpcSubscriber<bool>("Questionable.IsRunning");
        return running.HasFunction && !running.InvokeFunc();
    }

    private static Slot? QuestOption(object config, string key, bool change, Func<bool> idle)
    {
        if (key is not ("RepairGear" or "ClearTimeManeuvers" or "SkipSniping" or "ConfigureTextAdvance")) return null;
        var type = config.GetType();
        var general = type.GetProperty("General", Instance)?.GetValue(config);
        if (general?.GetType().GetProperty(key) is not { CanRead: true, CanWrite: true } option ||
            option.PropertyType != typeof(bool)) return null;
        // Do not apply a backup from the base profile to a character-scoped patch.
        var writable = change && type.GetProperty("ActiveProfileName", Instance) is { } profile &&
            profile.GetValue(config) == null && ReferenceEquals(type.GetProperty("BaseGeneral", Instance)?.GetValue(config), general)
            && idle();
        return new(() => (bool)option.GetValue(general)!, value => option.SetValue(general, value),
            writable ? type.GetMethod("Save", Instance, Type.EmptyTypes)?.CreateDelegate<Action>(config) : null);
    }

    internal bool? Read(string plugin, string key)
    {
        try { return Inspect(plugin, key, false)?.Get(); }
        catch (Exception) { return null; }
    }

    internal bool CanChange(string plugin, string key)
    {
        try { return Inspect(plugin, key, true)?.Save != null; }
        catch (Exception) { return false; }
    }

    internal void Set(string plugin, string key, bool enabled)
    {
        var slot = Inspect(plugin, key, true);
        if (slot?.Save == null) throw new InvalidOperationException("插件未就绪、任务执行中或正在使用独立配置。");
        Apply(slot, enabled);
        if (Read(plugin, key) != enabled) throw new InvalidOperationException("插件状态发生变化，请在原插件检查。");
    }

    private static void Apply(Slot slot, bool enabled)
    {
        var original = slot.Get();
        if (slot.Save == null || original == enabled) throw new InvalidOperationException("插件配置已变化，请重新检查。");
        try
        {
            slot.Write(enabled);
            slot.Save();
            if (slot.Get() != enabled) throw new InvalidOperationException("插件未接受本次修改。");
        }
        catch
        {
            if (slot.Get() == enabled) slot.Write(original);
            slot.Save();
            throw;
        }
    }
}
