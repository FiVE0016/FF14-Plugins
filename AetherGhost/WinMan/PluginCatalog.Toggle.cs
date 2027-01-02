using Dalamud.Plugin;
using Dalamud.Plugin.Internal.Types.Manifest;

namespace LocalToolkit.WinMan;

internal static partial class PluginCatalog
{
    private const string Changed = "插件或合集状态已变化，请刷新后重试。";
    private const string ProfileOnly = "合集或临时状态由卫月管理，请在原版安装器操作。";
    private const string Unverified = "未能确认插件状态，请检查原版安装器。";

    private static string? Protected(string name)
    {
        if (Names.Equals(name, "LocalToolkit")) return "请在原版安装器管理 AETHER GHOST。";
        if (Names.Equals(name, BossProvider.Original) || Names.Equals(name, BossProvider.Reborn))
            return "请使用 BossMod 互斥切换，避免两版共用接口冲突。";
        return null;
    }

    // Query once per snapshot, then check the exact plugin again before applying. Never create
    // an entry in a collection or persist a temporary override as the user's startup choice.
    internal static Func<object, string?> ToggleGuard(object manager) => Guard(manager, false);

    // The ordinary plugin center keeps its special integrations protected.
    // A deliberate, journalled whole-plugin change has its own confirmation.
    private static Func<object, string?> Guard(object manager, bool overlap)
    {
        try
        {
            var profiles = Service(Api, Profiles);
            if (!Get<bool>(manager, "PluginsReady") || Get<bool>(manager, "SafeMode") ||
                Get<bool>(profiles, "IsBusy") || InstallerBusy(Api))
                return _ => "卫月繁忙、尚未就绪或处于安全模式。";
            var contract = BossPluginLoader.Contract(Api);
            var profile = BossPluginLoader.StateOwner(profiles);
            var persisted = BossPluginLoader.StateSnapshot(profiles, profile, contract.Wants);
            return plugin =>
            {
                try
                {
                    var name = Get<string>(plugin, "InternalName");
                    if (Protected(name) is { } reason && !(overlap && name == "BossModReborn")) return reason;
                    if (overlap && name == "BossModReborn" && Items(manager, "InstalledPlugins").Any(p =>
                        Get<string>(p, "InternalName") == "BossMod" && Get<object>(p, "State").ToString() != "Unloaded"))
                        return "原版 BossMod 未停用，请先核对版本互斥。";
                    if (Get<bool>(plugin, "IsDev")) return "请在原版安装器管理开发插件。";
                    if (Get<bool>(plugin, "IsBanned") || Get<bool>(plugin, "IsOutdated") ||
                        Get<bool>(plugin, "IsOrphaned") || Get<bool>(plugin, "IsDecommissioned") ||
                        Get<ILocalPluginManifest>(plugin, "Manifest").ScheduledForDeletion)
                        return "插件不兼容、已停用或待删除，请在原版检查。";
                    var state = Get<object>(plugin, "State").ToString();
                    if (state is not ("Loaded" or "Unloaded")) return "请等待插件完成切换或在原版检查异常。";
                    var id = Get<Guid>(plugin, "EffectiveWorkingPluginId");
                    if (persisted(id) is not bool wanted || wanted != (state == "Loaded") ||
                        wanted != Get<bool>(plugin, "IsWantedByAnyProfile"))
                        return ProfileOnly;
                    return null;
                }
                catch (Exception) { return Unverified; }
            };
        }
        catch (Exception) { return _ => "当前卫月版本请使用原版安装器启停。"; }
    }

    internal static Task<string> SetEnabledAsync(Installed item, bool enabled) =>
        RunExclusive(() => SetInstalled(item, enabled, false));

    internal static bool? OverlapState(string name, Guid id, string version, out Installed? item)
    {
        item = null;
        if (id == Guid.Empty || !OverlapLedger.Plugins.Contains(name)) return null;
        try
        {
            var manager = Service(Api, Manager);
            var plugin = Items(manager, "InstalledPlugins").Single(p => Get<string>(p, "InternalName") == name);
            var manifest = Get<ILocalPluginManifest>(plugin, "Manifest");
            if (Get<Guid>(plugin, "EffectiveWorkingPluginId") != id || manifest.WorkingPluginId != id ||
                manifest.AssemblyVersion?.ToString() != version || Guard(manager, true)(plugin) != null) return null;
            var state = Get<object>(plugin, "State").ToString()!;
            item = new(name, state, "", null, plugin);
            return state == "Loaded";
        }
        catch (Exception) { return null; }
    }

    // OverlapMonitor already holds the installer lock before writing the journal.
    internal static Task<string> SetOverlapAsync(FeatureBackup record, bool enabled) => Task.Run(() =>
    {
        if (OverlapState(record.Key, record.Installation, record.Version, out var item) != !enabled || item == null)
            return Task.FromResult(Changed);
        return SetInstalled(item, enabled, true);
    });

    private static Task<string> SetInstalled(Installed item, bool enabled, bool overlap)
    {
        if (item.BlockReason != null) return Task.FromResult(item.BlockReason);
        var manager = Service(Api, Manager);
        var plugin = item.Local;
        var name = item.InternalName;
        bool SameInstance()
        {
            var matches = Items(manager, "InstalledPlugins").Where(p => Names.Equals(Get<string>(p, "InternalName"), name));
            return matches.SequenceEqual([plugin], ReferenceEqualityComparer.Instance);
        }

        if (!SameInstance()) return Task.FromResult(Changed);
        if (Guard(manager, overlap)(plugin) is { } reason) return Task.FromResult(reason);
        var contract = BossPluginLoader.Contract(Api);
        var profiles = Service(Api, Profiles);
        var profile = BossPluginLoader.StateOwner(profiles);
        var persisted = BossPluginLoader.BindState(profiles, profile, contract.Wants);
        var id = Get<Guid>(plugin, "EffectiveWorkingPluginId");

        string State() => Get<object>(plugin, "State").ToString()!;
        bool Wanted() => persisted(id) is bool wanted &&
            wanted == Get<bool>(plugin, "IsWantedByAnyProfile") ? wanted : throw new InvalidOperationException();
        bool Current() => SameInstance() && id == Get<Guid>(plugin, "EffectiveWorkingPluginId") &&
            !Get<ILocalPluginManifest>(plugin, "Manifest").ScheduledForDeletion &&
            !Get<bool>(profiles, "IsBusy") && !Get<bool>(manager, "SafeMode") && !InstallerBusy(Api) &&
            persisted(id).HasValue;
        Task Save(bool value) => (Task)contract.Save.Invoke(profile, [id, name, value, false])!;
        Task Load() => (Task)contract.Load.Invoke(plugin, [PluginLoadReason.Installer, false, CancellationToken.None])!;
        Task Unload() => (Task)contract.Unload.Invoke(plugin, [contract.Mode])!;
        return Change(new BossEndpoint(name, State, Wanted, Save, Unload, Load), enabled, Current);
    }

    // Match the native installer order. Persist just this plugin (apply:false), never reload
    // unrelated plugins. On failure undo only changes still attributable to this operation.
    private static async Task<string> Change(BossEndpoint plugin, bool enabled, Func<bool> current)
    {
        var before = enabled ? "Unloaded" : "Loaded";
        var after = enabled ? "Loaded" : "Unloaded";
        if (!current() || plugin.State() != before || plugin.Wanted() == enabled) return Changed;
        var saving = false;
        var loading = false;
        try
        {
            if (!enabled) await plugin.Unload().ConfigureAwait(false);
            if (!current() || plugin.State() != "Unloaded" || plugin.Wanted() == enabled) return Unverified;
            saving = true;
            await plugin.Save(enabled).ConfigureAwait(false);
            if (!current() || plugin.Wanted() != enabled || plugin.State() != "Unloaded") throw new InvalidOperationException();
            if (enabled)
            {
                loading = true;
                await plugin.Load().ConfigureAwait(false);
            }
            if (current() && plugin.State() == after && plugin.Wanted() == enabled)
                return $"已{(enabled ? "启用" : "停用")} {plugin.Name}。";
        }
        catch (Exception) { /* Recheck both runtime and saved state below. */ }

        try
        {
            if (!current()) return Unverified;
            if (loading && plugin.State() is "LoadError" or "DependencyResolutionFailed")
            {
                // A failed dependency cannot always be unloaded. Restore the startup choice even
                // if native cleanup now needs a restart, and report the runtime state separately.
                if (plugin.Wanted()) await plugin.Save(false).ConfigureAwait(false);
                if (current() && plugin.State() == "LoadError") await plugin.Unload().ConfigureAwait(false);
            }
            if (plugin.State() == "Unloaded" && current())
            {
                if (saving && plugin.Wanted() == enabled) await plugin.Save(!enabled).ConfigureAwait(false);
                if (!enabled && current() && plugin.Wanted()) await plugin.Load().ConfigureAwait(false);
            }
            if (current() && plugin.State() == before && plugin.Wanted() != enabled)
                return $"操作失败，已保留或恢复 {plugin.Name} 原有状态。";
        }
        catch (Exception) { /* Never report recovery until both states have been checked. */ }
        return Unverified;
    }
}
