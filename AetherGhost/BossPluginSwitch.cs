using System.Collections;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

internal sealed class BossPluginSwitch(IDalamudPluginInterface pi, ICondition condition, IPluginLog log,
    NavigationManager? navigation, CombatApproach? approach)
{
    private Task<string>? pending;
    private string? status;
    internal bool Switching => pending != null;

    internal void Draw()
    {
        if (pending is { IsCompleted: true } completed)
        {
            status = completed.IsCompletedSuccessfully ? completed.Result : "切换失败，请查看卫月日志。";
            pending = null;
        }
        var plugins = pi.InstalledPlugins;
        var original = plugins.FirstOrDefault(p => p.InternalName == BossProvider.Original);
        var reborn = plugins.FirstOrDefault(p => p.InternalName == BossProvider.Reborn);
        var first = original?.IsLoaded == true;
        var second = reborn?.IsLoaded == true;
        var busy = pending != null;
        ImGui.TextWrapped(busy ? "正在切换，请稍候…" : first && second ? "两版均已加载，请选择要保留的版本。" :
            first ? $"当前使用原版 BossMod {original!.Version}" :
            second ? $"当前使用 BossMod Reborn {reborn!.Version}" : "两个版本均未加载。");
        var issue = original == null || reborn == null ? "如需切换，请在卫月下载缺少的版本。只用一个版本时无需另装。" :
            !busy && WinMan.PluginCatalog.Busy ? "插件中心正在处理操作，请稍候。" :
            condition[ConditionFlag.InCombat] ? "战斗结束后可以切换。" :
            condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ? "切换区域后可以切换。" : null;
        void Button(bool useReborn)
        {
            var label = useReborn ? "切换到 Reborn" : "切换到原版（QST）";
            ImGui.BeginDisabled(issue != null || pending != null);
            if (ImGui.Button(label) && issue == null && pending == null) Start(useReborn);
            ImGui.EndDisabled();
        }
        if (!first || second) Button(false);
        if (first == second) ImGui.SameLine();
        if (!second || first) Button(true);
        if (issue != null) ImGui.TextWrapped(issue);
        if (status != null) ImGui.TextWrapped(status);
        ImGui.TextWrapped("两版各用自己的配置。QST 16 自动任务需要原版和 MappingTheRealm 2.0 以上。切换前请停止自动任务和跑本。");
        ImGui.Separator();
    }

    private void Start(bool useReborn)
    {
        try
        {
            var quest = pi.GetIpcSubscriber<bool>("Questionable.IsRunning");
            if (quest.HasFunction && quest.InvokeFunc())
            {
                status = "QST 正在执行任务，请先停止任务。";
                return;
            }
            if (approach?.Busy == true || navigation?.Poll(force: true).Active == true)
            {
                status = "正在计算或执行路线，请在寻路结束后切换。";
                return;
            }
            var duty = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => !a.IsDynamic &&
                a.GetName().Name == "AutoDuty" && pi.GetPlugin(a) is { InternalName: "AutoDuty", IsLoaded: true });
            if (duty != null && new DutyActivity(duty, pi, (ex, _) => Report(ex)).Read(default)
                is DutyActivity.State.Route or DutyActivity.State.Navigation)
            {
                status = "AutoDuty 正在运行，请先停止跑本。";
                return;
            }
            var ipc = pi.GetIpcSubscriber<IReadOnlyList<string>, bool, IReadOnlyList<string>>("BossMod.Configuration");
            var rebornIpc = pi.GetIpcSubscriber<List<string>, bool, List<string>>("BossModReborn.Configuration");
            var (original, reborn) = BossPluginLoader.Bind(typeof(IDalamudPluginInterface).Assembly);
            status = null;
            pending = WinMan.PluginCatalog.RunExclusive(async () =>
            {
                try
                {
                    var result = await BossSwitchPlan.Switch(useReborn ? original : reborn, useReborn ? reborn : original,
                        () => ipc.HasFunction || rebornIpc.HasFunction, Report).ConfigureAwait(false);
                    log.Information("[BossMod 切换] {Result}", result);
                    return result;
                }
                catch (Exception ex) { Report(ex); return "无法核实切换结果，请检查卫月插件列表。"; }
            });
        }
        catch (Exception ex)
        {
            Report(ex);
            status = ex is BossSwitchUnavailable ? ex.Message : "切换接口未就绪，请等待卫月加载完成或在插件列表切换。";
        }
    }

    private void Report(Exception ex) => log.Warning("[BossMod 切换] {Error}", DiagnosticPrivacy.Error(ex.GetBaseException()));
}

internal sealed class BossSwitchUnavailable(string reason) : Exception(reason);

// Use the same individual load/unload operations as the CN API 15 plugin installer.
// No profile-wide apply, raw config writes or dependency changes.
internal static class BossPluginLoader
{
    private const string Local = "Dalamud.Plugin.Internal.Types.LocalPlugin";
    private const string Profiles = "Dalamud.Plugin.Internal.Profiles.";
    private const string Manager = "Dalamud.Plugin.Internal.PluginManager";
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static T Read<T>(object instance, string name) =>
        instance.GetType().GetProperty(name)?.GetValue(instance) is T value ? value : throw new MissingMemberException(name);

    private static MethodInfo ServiceGetter(Assembly api, string name) =>
        api.GetType("Dalamud.Service`1", true)!.MakeGenericType(api.GetType(name, true)!)
            .GetMethod("GetNullable", Static) ?? throw new MissingMethodException(name);

    private static object Service(Assembly api, string name)
    {
        var getter = ServiceGetter(api, name);
        return getter.Invoke(null, [Enum.Parse(getter.GetParameters().Single().ParameterType, "None")]) ??
            throw new BossSwitchUnavailable("卫月插件管理器尚未就绪。");
    }

    // CN 15.0.5 moved individual settings out of DefaultProfile. Its profiles
    // are now collections, and must never be edited to toggle a single plugin.
    // The newer host stores independent choices on the active profile and
    // groups plugins into folders. Bind only a complete known API pair.
    private static (MethodInfo Member, MethodInfo Stored) CollectionMethods(Type manager)
    {
        bool folders = manager.GetProperty("ActiveProfile")?.GetMethod != null;
        var member = manager.GetMethod(folders ? "IsInAnyCustomFolder" : "IsInAnyCustomProfile", [typeof(Guid)]);
        var stored = manager.GetMethod(folders ? "GetStoredPluginStateIDs" : "GetStoredPluginStateIds", Type.EmptyTypes);
        if (member?.ReturnType != typeof(bool) || member.IsStatic ||
            stored?.ReturnType != typeof(IReadOnlyList<Guid>) || stored.IsStatic)
            throw new NotSupportedException("未能核实卫月插件合集接口。");
        return (member, stored);
    }

    private static (MethodInfo Save, MethodInfo Wants) StateMethods(Type manager)
    {
        var legacy = manager.GetProperty("DefaultProfile");
        var owner = legacy?.PropertyType ?? manager;
        var save = owner.GetMethod(legacy == null ? "SetPluginEnabledStateAsync" : "AddOrUpdateAsync",
            [typeof(Guid), typeof(string), typeof(bool), typeof(bool)]);
        var wants = owner.GetMethod(legacy == null ? "TryGetPluginEnabledState" : "WantsPlugin", [typeof(Guid)]);
        if (save?.ReturnType != typeof(Task) || save.IsStatic || save.GetParameters()[3].Name != "apply" ||
            wants?.ReturnType != typeof(bool?) || wants.IsStatic ||
            legacy != null && (legacy.GetMethod == null || manager.GetProperty("Profiles")?.GetMethod == null ||
                               owner.GetProperty("Plugins")?.GetMethod == null))
            throw new NotSupportedException("未能核实卫月单插件启用状态接口。");
        if (legacy == null) _ = CollectionMethods(manager);
        return (save, wants);
    }

    internal static object StateOwner(object profiles) => profiles.GetType().GetProperty("DefaultProfile") == null
        ? profiles : Read<object>(profiles, "DefaultProfile");

    // The manager object survives profile switches. Recheck the original
    // active profile before each write, including rollback after an await.
    internal static Func<Guid, bool?> BindState(object profiles, object owner, MethodInfo wants)
    {
        var active = profiles.GetType().GetProperty("ActiveProfile");
        object? original = active?.GetValue(profiles);
        return id => active == null || original != null && ReferenceEquals(active.GetValue(profiles), original)
            ? StateSnapshot(profiles, owner, wants)(id) : null;
    }

    // A missing, duplicated, temporarily overridden or collection-managed entry
    // is ineligible, even if its current enabled value happens to match.
    internal static Func<Guid, bool?> StateSnapshot(object profiles, object owner, MethodInfo wants)
    {
        if (!ReferenceEquals(StateOwner(profiles), owner)) return _ => null;
        var read = wants.CreateDelegate<Func<Guid, bool?>>(owner);
        if (ReferenceEquals(profiles, owner))
        {
            var methods = CollectionMethods(profiles.GetType());
            var member = methods.Member.CreateDelegate<Func<Guid, bool>>(profiles);
            var stored = methods.Stored.CreateDelegate<Func<IReadOnlyList<Guid>>>(profiles)();
            var unique = stored.GroupBy(id => id).Where(g => g.Key != Guid.Empty && g.Count() == 1)
                .Select(g => g.Key).ToHashSet();
            return id => unique.Contains(id) && !member(id) ? read(id) : null;
        }
        var others = Read<IEnumerable>(profiles, "Profiles").Cast<object>().Where(p => !ReferenceEquals(p, owner))
            .Select(p => wants.CreateDelegate<Func<Guid, bool?>>(p)).ToArray();
        var saved = new Dictionary<Guid, bool?>();
        foreach (var entry in Read<IEnumerable>(owner, "Plugins"))
        {
            var id = Read<Guid>(entry, "WorkingPluginId");
            if (!saved.TryAdd(id, Read<bool>(entry, "IsEnabled"))) saved[id] = null;
        }
        return id => id != Guid.Empty && saved.TryGetValue(id, out var state) && state.HasValue &&
            state == read(id) && !others.Any(other => other(id).HasValue) ? state : null;
    }

    internal static (MethodInfo Save, MethodInfo Wants, MethodInfo Load, MethodInfo Unload, object Mode) Contract(Assembly api)
    {
        var plugin = api.GetType(Local, true)!;
        var (save, wants) = StateMethods(api.GetType(Profiles + "ProfileManager", true)!);
        var mode = api.GetType("Dalamud.Plugin.Internal.Types.PluginLoaderDisposalMode", true)!;
        var load = plugin.GetMethod("LoadAsync", [typeof(PluginLoadReason), typeof(bool), typeof(CancellationToken)]);
        var unload = plugin.GetMethod("UnloadAsync", [mode]);
        if (load?.ReturnType != typeof(Task) || unload?.ReturnType != typeof(Task))
            throw new NotSupportedException();
        foreach (var type in new[] { Manager, Profiles + "ProfileManager" })
            _ = Enum.Parse(ServiceGetter(api, type).GetParameters().Single().ParameterType, "None");
        return (save, wants, load, unload, Enum.Parse(mode, "WaitBeforeDispose"));
    }

    internal static (BossEndpoint Original, BossEndpoint Reborn) Bind(Assembly api)
    {
        var contract = Contract(api);
        var manager = Service(api, Manager);
        var profiles = Service(api, Profiles + "ProfileManager");
        if (!Read<bool>(manager, "PluginsReady") || Read<bool>(manager, "SafeMode") || Read<bool>(profiles, "IsBusy"))
            throw new BossSwitchUnavailable("卫月正在加载、应用合集或处于安全模式，暂时不能切换。");
        var profile = StateOwner(profiles);
        var persisted = BindState(profiles, profile, contract.Wants);
        var all = Read<IEnumerable>(manager, "InstalledPlugins").Cast<object>().ToArray();
        BossEndpoint Find(string name)
        {
            var matches = all.Where(p => Read<string>(p, "InternalName") == name).ToArray();
            if (matches.Length != 1 || Read<bool>(matches[0], "IsDev"))
                throw new BossSwitchUnavailable($"请确认卫月只安装了一份正式的 {name}。");
            var p = matches[0];
            if (Read<bool>(p, "IsBanned") || Read<bool>(p, "IsOutdated") || Read<bool>(p, "IsDecommissioned") ||
                Read<bool>(Read<object>(p, "Manifest"), "ScheduledForDeletion"))
                throw new BossSwitchUnavailable($"{name} 已过期、停用或计划删除，请先在卫月检查。");
            var id = Read<Guid>(p, "EffectiveWorkingPluginId");
            bool Wanted() => persisted(id) is bool enabled &&
                enabled == Read<bool>(p, "IsWantedByAnyProfile") ? enabled :
                throw new BossSwitchUnavailable("请在卫月检查插件合集、临时状态和启用设置。");
            Task Save(bool enabled)
            {
                _ = Wanted();
                return (Task)contract.Save.Invoke(profile, [id, name, enabled, false])!;
            }
            _ = Wanted();
            return new(name, () => Read<object>(p, "State").ToString()!, Wanted, Save,
                () => (Task)contract.Unload.Invoke(p, [contract.Mode])!,
                () => (Task)contract.Load.Invoke(p, [PluginLoadReason.Installer, false, CancellationToken.None])!);
        }
        return (Find(BossProvider.Original), Find(BossProvider.Reborn));
    }
}
