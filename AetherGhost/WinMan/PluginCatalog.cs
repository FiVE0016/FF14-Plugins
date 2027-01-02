using System.Collections;
using System.Reflection;
using Dalamud.Plugin;
using Dalamud.Plugin.Internal.Types.Manifest;

namespace LocalToolkit.WinMan;

// Read the host's filtered lists. In particular IsOutdated is an API mismatch, not an update.
internal static partial class PluginCatalog
{
    internal sealed record Snapshot(Entry[] Store, Entry[] Updates, Repository[] Repositories,
        Installed[] Local, string? Warning);
    internal sealed record Entry(string InternalName, string Name, string Author, string Punchline,
        string Tags, string Version, string Source, bool Testing, object Remote, object? Update)
    {
        internal string? BlockReason { get; init; }
    }
    internal sealed record Repository(string Source, string State, bool Enabled, int Count);
    internal sealed record Installed(string InternalName, string State, string Source, string? BlockReason, object Local);

    private const string Manager = "Dalamud.Plugin.Internal.PluginManager";
    private const string Profiles = "Dalamud.Plugin.Internal.Profiles.ProfileManager";
    private const string Host = "Dalamud.Interface.Internal.DalamudInterface";
    private const string AutoUpdater = "Dalamud.Plugin.Internal.AutoUpdate.AutoUpdateManager";
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly Assembly Api = typeof(IDalamudPluginInterface).Assembly;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static int busy;

    // Shared with install/update/uninstall. The host also has its own manual and background jobs.
    internal static bool Busy => Volatile.Read(ref busy) != 0;
    internal static bool TryEnter() => Interlocked.CompareExchange(ref busy, 1, 0) == 0;
    internal static void Exit() => Volatile.Write(ref busy, 0);

    internal static T Get<T>(object target, string name) =>
        target.GetType().GetProperty(name, Instance)?.GetValue(target) is T value
            ? value : throw new MissingMemberException(target.GetType().Name, name);

    private static object[] Items(object target, string name) => Get<IEnumerable>(target, name).Cast<object>().ToArray();

    internal static object Service(Assembly api, string fullName)
    {
        var getter = api.GetType("Dalamud.Service`1", true)!
            .MakeGenericType(api.GetType(fullName, true)!)
            .GetMethod("GetNullable", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(fullName, "GetNullable");
        var mode = Enum.Parse(getter.GetParameters().Single().ParameterType, "None");
        return getter.Invoke(null, [mode]) ?? throw new InvalidOperationException(fullName);
    }

    internal static bool InstallerBusy(Assembly api)
    {
        var manager = Service(api, Manager);
        var updater = Service(api, AutoUpdater);
        var task = updater.GetType().GetField("autoUpdateTask", Instance);
        if (task?.FieldType != typeof(Task)) throw new MissingFieldException(AutoUpdater, "autoUpdateTask");
        if (task.GetValue(updater) is Task { IsCompleted: false }) return true;
        return HasOperations(manager, () =>
        {
            var host = Service(api, Host);
            return host.GetType().GetField("pluginWindow", Instance)?.GetValue(host)
                ?? throw new MissingFieldException(Host, "pluginWindow");
        });
    }

    private static bool HasOperations(object manager, Func<object> legacyWindow)
    {
        // 15.0.5 moved tracking out of the installer window. An unavailable
        // tracker must never be treated as idle or replaced with stale UI state.
        var tracker = manager.GetType().GetProperty("OperationTracker", Instance);
        if (tracker == null) return Get<bool>(legacyWindow(), "AnyOperationInProgress");
        return tracker.GetValue(manager) is not { } current || Get<bool>(current, "HasActiveOperations");
    }

    // 仅在窗口归属未出现在公开列表时复核。启动、更新或无法读取宿主状态时沿用延迟恢复。
    internal static bool IsAbsentForRestore(IDalamudPluginInterface pi, string owner)
    {
        try
        {
            // Service<T> 的静态构造也可能等待宿主。当前实例尚未登记时不能走内部服务。
            if (Busy || string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(pi.InternalName) ||
                !pi.InstalledPlugins.Any(p => p.IsLoaded && Names.Equals(p.InternalName, pi.InternalName))) return false;
            return AbsentFromReadyList(Service(Api, Manager), owner, InstallerBusy(Api));
        }
        catch (Exception) { return false; }
    }

    private static bool AbsentFromReadyList(object manager, string owner, bool busy)
    {
        if (busy || string.IsNullOrWhiteSpace(owner) || !Get<bool>(manager, "PluginsReady") ||
            Get<bool>(manager, "SafeMode")) return false;

        var installed = Items(manager, "InstalledPlugins");
        if (installed.Length == 0) return false;
        foreach (var plugin in installed)
        {
            var name = Get<string>(plugin, "InternalName");
            if (string.IsNullOrWhiteSpace(name) || Names.Equals(name, owner)) return false;
        }
        return true;
    }

    internal static Snapshot Read()
    {
        try
        {
            var manager = Service(Api, Manager);
            var channel = manager.GetType().GetMethod("UseTesting",
                [Api.GetType("Dalamud.Plugin.Internal.Types.Manifest.RemotePluginManifest", true)!]);
            bool Testing(object manifest) => channel?.ReturnType == typeof(bool)
                ? (bool)channel.Invoke(manager, [manifest])! : throw new MissingMethodException(Manager, "UseTesting");
            var hidden = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                var config = Service(Api, "Dalamud.Configuration.Internal.DalamudConfiguration");
                hidden.UnionWith(Get<IEnumerable<string>>(config, "HiddenPluginInternalName"));
            }
            catch (Exception) { /* Optional display filter; keep the other lists available. */ }
            return SnapshotOf(manager, Testing, ToggleGuard(manager), hidden);
        }
        catch (Exception)
        {
            return new([], [], [], [], "卫月目录暂时无法读取，请稍后重试或使用原版安装器。");
        }
    }

    private static Snapshot SnapshotOf(object manager, Func<object, bool> useTesting, Func<object, string?> guard,
        HashSet<string> hidden)
    {
        // Host lists can change independently during a refresh. Skip malformed rows without
        // dropping unrelated installed plugins, and never present a partial list as complete.
        var incomplete = false;
        void Collect(string property, Action<object> add)
        {
            object[] items;
            try { items = Items(manager, property); }
            catch (Exception) { incomplete = true; return; }
            foreach (var item in items)
            {
                try { add(item); }
                catch (Exception) { incomplete = true; }
            }
        }
        var sources = new Dictionary<string, string>(Names);
        var repos = new List<Repository>();
        var failures = 0;
        var pendingRepo = false;
        Collect("Repos", repo =>
        {
            var url = Get<string>(repo, "PluginMasterUrl");
            var source = $"#{repos.Count + 1} {Origin(url)}";
            var enabled = Get<bool>(repo, "IsEnabled");
            var nativeState = Get<object>(repo, "State").ToString();
            pendingRepo |= enabled && nativeState is not ("Success" or "Fail");
            var state = nativeState switch
            {
                "Success" => "已就绪",
                "InProgress" => "刷新中",
                "Fail" => "刷新失败",
                _ => "等待刷新",
            };
            if (state == "刷新失败") failures++;
            repos.Add(new(source, state, enabled, Get<ICollection>(repo, "PluginMaster").Count));
            sources[url] = source;
        });

        string Source(string? url) => url != null && sources.TryGetValue(url, out var name)
            ? name : Origin(url);
        var installed = new List<Installed>();
        var duplicates = new HashSet<string>(Names);
        var ids = new HashSet<string>(Names);
        Collect("InstalledPlugins", p =>
        {
            var id = Get<string>(p, "InternalName");
            if (!ids.Add(id)) duplicates.Add(id);
            var manifest = Get<ILocalPluginManifest>(p, "Manifest");
            var source = Get<bool>(p, "IsDev") ? "开发插件" : Source(manifest.InstalledFromUrl);
            var state = manifest.ScheduledForDeletion ? "待删除" : Get<object>(p, "State").ToString() switch
            {
                "Loaded" => "已加载",
                "Unloaded" => "未加载",
                "Loading" => "加载中",
                "Unloading" => "停用中",
                "LoadError" => "加载失败",
                "UnloadError" => "停用失败",
                "DependencyResolutionFailed" => "依赖异常",
                _ => "状态未知",
            };
            installed.Add(new(id, state, source, guard(p), p));
        });
        for (var i = 0; i < installed.Count; i++)
            if (duplicates.Contains(installed[i].InternalName))
                installed[i] = installed[i] with { BlockReason = "同名插件有多个实例，请在原版管理。" };

        Entry Row(IPluginManifest manifest, object? update)
        {
            var repo = Get<object>(manifest, "SourceRepo");
            var testing = update == null ? manifest.IsTestingExclusive || useTesting(manifest) : Get<bool>(update, "UseTesting");
            var version = testing ? manifest.TestingAssemblyVersion : manifest.AssemblyVersion;
            var tags = manifest.Tags;
            var categories = manifest.GetType().GetProperty("CategoryTags")?.GetValue(manifest) as List<string>;
            var terms = categories is not { Count: > 0 } ? tags == null ? "" : string.Join(' ', tags)
                : tags is not { Count: > 0 } ? string.Join(' ', categories)
                : string.Join(' ', tags.Concat(categories).Distinct(Names));
            return new(manifest.InternalName, manifest.Name, manifest.Author ?? "", manifest.Punchline ?? "",
                terms, version?.ToString() ?? "—",
                Source(Get<string>(repo, "PluginMasterUrl")), testing, manifest, update);
        }

        // Keep same-name offerings from distinct sources separate. Preserve the native object for
        // identity checks at confirmation time; never select an install or update by title alone.
        var store = new List<Entry>();
        var updates = new List<Entry>();
        Collect("AvailablePlugins", item =>
        {
            var m = (IPluginManifest)item;
            if (!ids.Contains(m.InternalName) && !hidden.Contains(m.InternalName)) store.Add(Row(m, null));
        });
        Collect("UpdatablePlugins", update =>
        {
            var entry = Row(Get<IPluginManifest>(update, "UpdateManifest"), update);
            var plugin = Get<object>(update, "InstalledPlugin");
            var local = installed.Find(i => ReferenceEquals(i.Local, plugin));
            updates.Add(entry with { BlockReason = local == null ? Changed : local.BlockReason });
        });
        bool Ready(string property) => manager.GetType().GetProperty(property, Instance)?.GetValue(manager) is true;
        // Some hosts expose ReposReady without a separate initial-load flag.
        bool Loaded() => manager.GetType().GetProperty("HasLoadedRepos", Instance) is { } marker
            ? marker.GetValue(manager) is true : !pendingRepo;
        var warning = incomplete ? "部分插件或仓库记录暂不可用，请刷新或在原版安装器核对。"
            : !Ready("PluginsReady") ? "卫月正在加载插件，列表可能尚未完整。"
            : !Ready("ReposReady") ? "卫月正在刷新仓库，商店和更新列表可能尚未完整。"
            : !repos.Any(repo => repo.Enabled) ? "当前没有已启用的仓库。"
            : !Loaded() ? "卫月尚未完成仓库加载。"
            : failures > 0 ? $"有 {failures} 个仓库刷新失败，商店和更新可能仍使用缓存。"
            : null;
        return new(store.OrderBy(m => m.Name, Names).ThenBy(m => m.Source, Names).ToArray(),
            updates.OrderBy(m => m.Name, Names).ToArray(), repos.ToArray(), installed.ToArray(), warning);
    }

    // A repository address can contain an access token, account, local path or query parameters.
    private static string Origin(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            ? uri.Host : "未知来源";

    internal static async Task<string> RunExclusive(Func<Task<string>> job)
    {
        if (!TryEnter()) return "插件中心正在处理其他操作，请稍候。";
        try { return await Task.Run(job).ConfigureAwait(false); }
        catch (Exception) { return "未能确认操作结果，请检查原版安装器。"; }
        finally { Exit(); }
    }

    private static Task? ReloadRepositories(object manager)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.ExactBinding;
        var type = manager.GetType();
        var refresh = type.GetMethod("ReloadAllReposAsync", flags, [typeof(bool)]) ??
            type.GetMethod("ReloadAllReposAsync", flags, Type.EmptyTypes);
        if (refresh?.ReturnType != typeof(Task) || refresh.ContainsGenericParameters) return null;
        return (Task?)refresh.Invoke(manager, refresh.GetParameters().Length == 0 ? null : [true]);
    }

    internal static Task<string> RefreshAsync() => RunExclusive(async () =>
    {
        var manager = Service(Api, Manager);
        if (!Get<bool>(manager, "PluginsReady") || Get<bool>(manager, "SafeMode") || InstallerBusy(Api))
            return "卫月尚未就绪、正在操作插件或处于安全模式。";
        if (!Get<bool>(manager, "ReposReady")) return "卫月正在刷新仓库，请稍候。";
        if (Items(manager, "Repos").Length == 0) return "请先在卫月设置中启用仓库。";
        var refresh = ReloadRepositories(manager);
        if (refresh == null) return "请在原版安装器刷新仓库。";
        await refresh.ConfigureAwait(false);
        var repos = Items(manager, "Repos");
        var ready = repos.Count(r => Get<object>(r, "State").ToString() == "Success");
        return $"已刷新 {ready}/{repos.Length} 个仓库。" + (ready == repos.Length ? "" : "请在仓库列表查看失败项。");
    });
}
