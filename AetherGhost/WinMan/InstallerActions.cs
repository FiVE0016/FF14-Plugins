using System.Collections;
using System.Reflection;
using Dalamud.Plugin;
using static LocalToolkit.WinMan.PluginCatalog;

namespace LocalToolkit.WinMan;

internal enum InstallerAction { Install, Update, Uninstall }

// The installer owns all downloads, package validation, plugin files and profile changes.
// Keep the objects selected at confirmation time. Do not resolve a replacement by name alone.
internal static class InstallerActions
{
    private const string Manager = "Dalamud.Plugin.Internal.PluginManager";
    private const string Unavailable = "当前卫月接口不匹配，请使用原版安装器。";
    private const string Stale = "插件列表、来源或版本已变化，请刷新后重新确认。";
    private static Assembly Api => typeof(IDalamudPluginInterface).Assembly;

    private static string? Protected(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id != id.Trim() || id.EndsWith('.') ||
            id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "插件内部名称异常。";
        return id.ToUpperInvariant() switch
        {
            "LOCALTOOLKIT" => "不能在 AETHER GHOST 中改动自身。",
            "BOSSMOD" or "BOSSMODREBORN" => "请在原版安装器操作，并保持两版互斥。",
            _ => null,
        };
    }

    private static bool Https(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.Host.Length != 0;

    private static string Source(object remote) => Get<string>(Get<object>(remote, "SourceRepo"), "PluginMasterUrl");
    private static string InstalledFrom(object local) => Get<string>(Get<object>(local, "Manifest"), "InstalledFromUrl");
    private static string State(object local) => Get<object>(local, "State").ToString()!;
    private static IEnumerable<object> List(object manager, string name) => Get<IEnumerable>(manager, name).Cast<object>();

    private static string? CheckLocal(string id, object local)
    {
        if (Protected(id) is { } reason) return reason;
        if (Get<string>(local, "InternalName") != id) return Stale;
        if (Get<bool>(local, "IsDev")) return "开发版插件请在原版安装器管理。";
        if (Get<bool>(Get<object>(local, "Manifest"), "ScheduledForDeletion")) return "已计划删除，请在原版安装器核对。";
        if (Get<Guid>(local, "EffectiveWorkingPluginId") == Guid.Empty || Get<bool>(local, "IsBanned") ||
            Get<bool>(local, "IsDecommissioned") || State(local) is not ("Loaded" or "Unloaded"))
            return "插件状态异常或正在切换，请稍后在原版安装器核对。";
        return null;
    }

    internal static string? CheckUninstall(Installed installed)
    {
        try
        {
            return CheckLocal(installed.InternalName, installed.Local) ?? installed.BlockReason ??
                (State(installed.Local) != "Unloaded" ? "请先停用此插件。" : null);
        }
        catch { return Unavailable; }
    }

    internal static string? Check(InstallerAction action, Entry entry, bool batch = false)
    {
        try
        {
            if (Protected(entry.InternalName) is { } reason) return reason;
            var remote = entry.Remote;
            if (entry.Testing || Get<bool>(remote, "IsTestingExclusive")) return "测试版请在原版安装器确认。";
            if (Get<int>(remote, "DalamudApiLevel") != Api.GetName().Version!.Major)
                return "插件与当前卫月 API 不兼容。";
            if (Get<string>(remote, "InternalName") != entry.InternalName ||
                Get<Version>(remote, "AssemblyVersion").ToString() != entry.Version) return Stale;
            var repo = Get<object>(remote, "SourceRepo");
            if (!Get<bool>(repo, "IsEnabled") || Get<object>(repo, "State").ToString() != "Success")
                return "仓库未启用或刷新失败。";
            if (!Https(Source(remote)) || !Https(Get<string>(remote, "DownloadLinkInstall")))
                return "仓库或下载地址需要在原版安装器确认。";
            if (action == InstallerAction.Install && !batch && entry.Update == null) return null;
            if (action != InstallerAction.Update || entry.Update == null || Get<bool>(entry.Update, "UseTesting") ||
                !ReferenceEquals(Get<object>(entry.Update, "UpdateManifest"), remote)) return Stale;
            var local = Get<object>(entry.Update, "InstalledPlugin");
            if ((CheckLocal(entry.InternalName, local) ?? entry.BlockReason) is { } blocked) return blocked;
            if (Get<bool>(local, "IsTesting") || InstalledFrom(local) != Source(remote))
                return "来源或版本通道不同，请在原版安装器确认。";
            if (Get<Version>(local, "EffectiveVersion") >= Get<Version>(remote, "AssemblyVersion")) return Stale;
            if (batch && State(local) != "Loaded" &&
                !Get<bool>(Service(Api, "Dalamud.Configuration.Internal.DalamudConfiguration"), "UpdateDisabledPluginsOnManualUpdate"))
                return "卫月设置已排除未启用插件的批量更新。";
            return null;
        }
        catch { return Unavailable; }
    }

    // Bind every operation and every policy predicate before the first mutation.
    private sealed record Methods(MethodInfo Install, MethodInfo Update, MethodInfo Schedule, MethodInfo Remove,
        MethodInfo Eligible, MethodInfo Testing, MethodInfo Incompatible, Type UpdateType);

    private static Methods Contract(Assembly api)
    {
        var manager = api.GetType(Manager, true)!;
        var remote = api.GetType("Dalamud.Plugin.Internal.Types.Manifest.RemotePluginManifest", true)!;
        var local = api.GetType("Dalamud.Plugin.Internal.Types.LocalPlugin", true)!;
        var update = api.GetType("Dalamud.Plugin.Internal.Types.AvailablePluginUpdate", true)!;
        var status = api.GetType("Dalamud.Plugin.Internal.Types.PluginUpdateStatus", true)!;
        var progress = api.GetType(Manager + "+PluginUpdateProgress", true)!;
        const string installer = "Dalamud.Interface.Internal.Windows.PluginInstaller.";
        var capabilities = api.GetType(installer + "Backend.Models.PluginCapabilities")
            ?? api.GetType(installer + "Backend.PluginCapabilities")
            ?? api.GetType(installer + "PluginInstallerWindow", true)!;
        static MethodInfo Require(Type type, string name, Type result, params Type[] parameters)
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.Static | BindingFlags.Instance, parameters);
            return method?.ReturnType == result ? method : throw new MissingMethodException(name);
        }
        var handle = api.GetType("Dalamud.Plugin.Internal.PluginOperationTracker+OperationHandle");
        Type[] parameters = [remote, typeof(bool), typeof(PluginLoadReason)];
        if (handle != null) parameters = [.. parameters, handle, typeof(CancellationToken)];
        var install = Require(manager, "InstallPluginAsync", typeof(Task<>).MakeGenericType(local), parameters);
        if (install.IsStatic || (handle != null && (handle.IsValueType || install.GetParameters().Skip(3).Any(p => !p.IsOptional))))
            throw new NotSupportedException("InstallPluginAsync");
        return new(
            install,
            Require(manager, "UpdatePluginsAsync", typeof(Task<>).MakeGenericType(typeof(IEnumerable<>).MakeGenericType(status)),
                typeof(ICollection<>).MakeGenericType(update), typeof(bool), typeof(bool), typeof(IProgress<>).MakeGenericType(progress)),
            Require(local, "ScheduleDeletion", typeof(void), typeof(bool)), Require(manager, "RemovePlugin", typeof(void), local),
            Require(manager, "IsManifestEligible", typeof(bool), remote), Require(manager, "UseTesting", typeof(bool), remote),
            Require(capabilities, "IsAvailableManifestIncompatible", typeof(bool), remote), update);
    }

    private static object?[] InstallArguments(MethodInfo method, object remote) =>
        method.GetParameters().Length switch
        {
            3 => [remote, false, PluginLoadReason.Installer],
            5 => [remote, false, PluginLoadReason.Installer, null, CancellationToken.None],
            _ => throw new NotSupportedException(method.Name)
        };

    private static bool Ready(object manager) => Get<bool>(manager, "PluginsReady") && !Get<bool>(manager, "SafeMode") &&
        Get<bool>(manager, "ReposReady") && !InstallerBusy(Api) &&
        !Get<bool>(Service(Api, "Dalamud.Plugin.Internal.Profiles.ProfileManager"), "IsBusy");

    private static Task<string> RunAsync(Func<object, Methods, Task<string>> operation) => RunExclusive(() =>
    {
        var manager = Service(Api, Manager);
        return !Ready(manager)
            ? Task.FromResult("卫月正在加载、刷新、执行其他操作或处于安全模式，请稍后重试。")
            : operation(manager, Contract(Api));
    });

    private static object? Find(object manager, string id) =>
        List(manager, "InstalledPlugins").SingleOrDefault(p =>
            string.Equals(Get<string>(p, "InternalName"), id, StringComparison.OrdinalIgnoreCase));

    private static bool Verified(object? local, Entry entry, Guid? expectedId, string? expectedState) =>
        local != null && CheckLocal(entry.InternalName, local) == null &&
        InstalledFrom(local) == Source(entry.Remote) && !Get<bool>(local, "IsTesting") &&
        Get<Version>(local, "EffectiveVersion").ToString() == entry.Version &&
        (!expectedId.HasValue || Get<Guid>(local, "EffectiveWorkingPluginId") == expectedId) &&
        (expectedState == null || State(local) == expectedState);

    // The live list is only a membership check. Never expand the user's selection to include
    // other jobs (or silently replace a manifest after a repository refresh).
    private static Array? SelectedUpdates(Type itemType, Entry[] selected, IEnumerable<object> current)
    {
        var candidates = current.ToHashSet(ReferenceEqualityComparer.Instance);
        var result = Array.CreateInstance(itemType, selected.Length);
        for (var i = 0; i < selected.Length; i++)
        {
            if (selected[i].Update is not { } job || !candidates.Remove(job)) return null;
            result.SetValue(job, i);
        }
        return result;
    }

    internal static Task<string> ExecuteAsync(InstallerAction action, Entry[] entries, bool batch = false)
    {
        var selected = entries.ToArray();
        if (selected.Length == 0 || (selected.Length > 1 && (!batch || action != InstallerAction.Update)) ||
            selected.Select(p => p.InternalName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != selected.Length)
            return Task.FromResult("请选择不重复的插件，安装时一次只选一个。");
        return RunAsync(async (manager, methods) =>
        {
            var previous = new (Guid Id, string State)[selected.Length];
            var available = List(manager, "AvailablePlugins").ToHashSet(ReferenceEqualityComparer.Instance);
            var guard = action == InstallerAction.Update ? ToggleGuard(manager) : null;
            for (var i = 0; i < selected.Length; i++)
            {
                var entry = selected[i];
                if (Check(action, entry, batch) is { } reason) return reason;
                var remote = entry.Remote;
                if (!available.Contains(remote) || !List(manager, "Repos").Any(r => ReferenceEquals(r, Get<object>(remote, "SourceRepo"))) ||
                    methods.Eligible.Invoke(manager, [remote]) is not true || methods.Testing.Invoke(manager, [remote]) is not false ||
                    methods.Incompatible.Invoke(null, [remote]) is not false) return Stale;
                var local = Find(manager, entry.InternalName);
                if (action == InstallerAction.Install)
                {
                    if (local != null || !Ready(manager)) return Stale;
                    // Keep the exact selected manifest. Passing no handle lets the
                    // 15.0.5 installer acquire its own lock and track the operation.
                    var task = (Task)methods.Install.Invoke(manager, InstallArguments(methods.Install, remote))!;
                    await task.ConfigureAwait(false);
                    var added = Find(manager, entry.InternalName);
                    return ReferenceEquals(added, Get<object>(task, "Result")) && Verified(added, entry, null, null)
                        ? $"已安装 {entry.InternalName} {entry.Version}，{(State(added!) == "Loaded" ? "已加载" : "未加载")}。"
                        : "无法核实安装状态，请在原版安装器检查版本和加载结果。";
                }
                if (local == null || !ReferenceEquals(local, Get<object>(entry.Update!, "InstalledPlugin"))) return Stale;
                if (guard!(local) is { } blocked) return blocked;
                previous[i] = (Get<Guid>(local, "EffectiveWorkingPluginId"), State(local));
            }
            var updates = SelectedUpdates(methods.UpdateType, selected, List(manager, "UpdatablePlugins"));
            if (updates == null || !Ready(manager)) return Stale;
            var updateTask = (Task)methods.Update.Invoke(manager, [updates, false, false, null])!;
            await updateTask.ConfigureAwait(false);
            var results = List(updateTask, "Result").ToDictionary(
                status => Get<string>(Get<object>(status, "AffectedPlugin"), "InternalName"),
                status => Get<object>(status, "Status").ToString());
            var issues = new List<string>();
            for (var i = 0; i < selected.Length; i++)
            {
                var entry = selected[i];
                var problem = results.GetValueOrDefault(entry.InternalName) switch
                {
                    "Success" when Verified(Find(manager, entry.InternalName), entry, previous[i].Id, previous[i].State) => null,
                    "FailedDownload" => "下载失败",
                    "FailedUnload" => "停用失败",
                    "FailedLoad" => "加载失败",
                    _ => "结果未确认",
                };
                if (problem != null) issues.Add(entry.InternalName + " " + problem);
            }
            return $"已核实更新 {selected.Length - issues.Count}/{selected.Length} 项。" +
                (issues.Count == 0 ? "" : string.Join("，", issues) + "。请在原版安装器检查。");
        });
    }

    internal static Task<string> UninstallAsync(Installed installed) => RunAsync((manager, methods) =>
    {
        if (CheckUninstall(installed) is { } reason) return Task.FromResult(reason);
        var local = installed.Local;
        if (!ReferenceEquals(local, Find(manager, installed.InternalName))) return Task.FromResult(Stale);
        if (ToggleGuard(manager)(local) is { } blocked) return Task.FromResult(blocked);
        if (State(local) != "Unloaded" || !Ready(manager)) return Task.FromResult(Stale);
        // Same as the native trash button for a disabled non-dev plugin. Never delete its configuration.
        methods.Schedule.Invoke(local, [true]);
        try { methods.Remove.Invoke(manager, [local]); }
        catch
        {
            if (ReferenceEquals(local, Find(manager, installed.InternalName))) methods.Schedule.Invoke(local, [false]);
            throw;
        }
        return Task.FromResult(Find(manager, installed.InternalName) == null &&
            Get<bool>(Get<object>(local, "Manifest"), "ScheduledForDeletion")
            ? $"已移除 {installed.InternalName}，卫月将在清理时删除插件文件，配置保留。"
            : "未能核实移除结果，请在原版安装器检查。");
    });
}
