using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// BMR 7.5.8.39 and .40 keep transient values in an owner stack separate from Stored/LastJson.
// Never use Config.Set or replay a cached value: the user or another owner may have changed it.
internal sealed class BossManualSettings(IDalamudPluginInterface pi, IPluginLog log, ToolboxPreferences prefs) : IDisposable
{
    private static readonly string[] Modes = ["跟随 BMR", "临时开启", "临时关闭"];
    private readonly Setting[] settings =
    [
        new("UseManualQueue2", "手动技能队列"),
        new("PreferMouseover", "鼠标悬停目标"),
        new("SmartTargeting", "智能选人"),
    ];

    private sealed class Setting(string key, string label)
    {
        internal readonly string Path = "actions.tweaks." + key;
        internal readonly string Owner = "LocalToolkit.ManualPriority." + key;
        internal readonly string Label = label;
        internal bool? Actual;
        internal bool Owned, Paused;
        private int observed;

        internal void Reselect()
        {
            Paused = false;
            observed = 0;
        }

        internal void ForgetProvider()
        {
            // A replacement provider owns a new override stack. Never send a
            // cleanup request for a previous instance to the replacement.
            Actual = null;
            Owned = false;
            observed = 0;
        }

        internal void Release(Func<string, int> clear)
        {
            if (!Owned) return;
            // Retain the cleanup obligation if IPC throws. ClearTemporary returns 0
            // when a direct user edit has already removed our overlay.
            _ = clear(Owner);
            Owned = false;
        }

        internal void Sync(int mode, bool active, Func<string, string?> read,
            Func<string, string, string, bool> apply, Func<string, int> clear)
        {
            Actual = null;
            var requested = mode is 1 or 2 ? mode : 0;
            if (requested != observed)
            {
                Release(clear);
                observed = 0;
                Paused = false;
            }
            if (!active || requested == 0 || Paused)
            {
                Release(clear);
                if (!Paused) observed = 0;
                Actual = Parse(read(Path));
                return;
            }

            var desired = requested == 1;
            var live = Parse(read(Path));
            if (observed != 0 && live != desired)
            {
                Paused = true;
                Release(clear);
                Actual = Parse(read(Path));
                return;
            }
            Actual = live;
            if (live == null) return;
            observed = requested;
            if (live == desired) return;
            Owned = true;
            try
            {
                if (apply(Owner, Path, desired ? "true" : "false") && Parse(read(Path)) == desired)
                {
                    Actual = desired;
                    return;
                }
            }
            catch
            {
                Paused = true;
                Release(clear);
                throw;
            }
            Paused = true;
            Release(clear);
            Actual = Parse(read(Path));
        }

        private static bool? Parse(string? value) => value switch { "true" => true, "false" => false, _ => null };
    }

    private WeakReference<Assembly>? provider;
    private bool wasActive, disposed;
    private long next, visibleUntil, nextError;
    private string? issue, saveError, configPrefix;

    private static string? ConfigPrefix(Assembly assembly)
    {
        if (!BossProvider.IsReborn39Or40(assembly)) return null;
        var tweaks = assembly.GetType("BossMod.ActionTweaksConfig");
        const BindingFlags instance = BindingFlags.Public | BindingFlags.Instance;
        if (tweaks?.GetField("UseManualQueue2", instance)?.FieldType != typeof(bool) ||
            tweaks.GetField("PreferMouseover", instance)?.FieldType != typeof(bool) ||
            tweaks.GetField("SmartTargeting", instance)?.FieldType != typeof(bool)) return null;
        // .39 registered under the original name. .40 has its own namespace,
        // even when the original BossMod is absent. Never probe by writing.
        if (assembly.GetName().Version!.Revision == 39) return "BossMod.Config.";
        return assembly.GetType("BossMod.IPCProvider")?.GetField("Prefix") is { IsLiteral: true } prefix &&
            prefix.GetRawConstantValue() is "BossModReborn." ? "BossModReborn.Config." : null;
    }

    private string? VerifiedPrefix()
    {
        var loaded = 0;
        foreach (var plugin in pi.InstalledPlugins)
        {
            if (!plugin.IsLoaded) continue;
            if (plugin.InternalName == BossProvider.Original) return null;
            if (plugin.InternalName == BossProvider.Reborn) ++loaded;
        }
        if (loaded != 1) return null;
        if (provider != null && provider.TryGetTarget(out var previous) && BossProvider.IsLoaded(pi, previous))
            return configPrefix;
        var current = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a =>
            BossProvider.IsReborn39Or40(a) && BossProvider.IsLoaded(pi, a));
        if (current == null || ConfigPrefix(current) is not { } prefix) return null;
        if (provider != null)
            foreach (var item in settings) item.ForgetProvider();
        provider = new(current);
        return configPrefix = prefix;
    }

    private static int Mode(Configuration c, int index) => index switch
    {
        0 => c.ManualBmrQueue, 1 => c.ManualBmrMouseover, _ => c.ManualBmrSmartTarget,
    };

    internal void Tick(bool active)
    {
        if (disposed) return;
        var now = Environment.TickCount64;
        if (active == wasActive && now < next) return;
        wasActive = active;
        next = now + 1500;
        var c = prefs.Current;
        if (now > visibleUntil && !settings.Any(x => x.Owned) && (!active ||
            c.ManualBmrQueue == 0 && c.ManualBmrMouseover == 0 && c.ManualBmrSmartTarget == 0)) return;
        try
        {
            issue = "等待已核对的 BMR 7.5.8.39 或 7.5.8.40 独立加载。";
            if (VerifiedPrefix() is not { } prefix) return;
            var get = pi.GetIpcSubscriber<string, string?>(prefix + "Get");
            var set = pi.GetIpcSubscriber<string, string, string, bool>(prefix + "SetTemporary");
            var clear = pi.GetIpcSubscriber<string, int>(prefix + "ClearTemporary");
            if (!clear.HasFunction) { issue = "临时设置接口不可用，暂停协调。"; return; }
            if (!get.HasFunction || !set.HasFunction)
            {
                issue = "BMR 设置接口未就绪，仅撤销机灵的临时设置。";
                foreach (var option in settings) option.Release(owner => clear.InvokeFunc(owner));
                return;
            }
            issue = null;
            for (var i = 0; i < settings.Length; ++i)
            {
                var item = settings[i];
                var prior = (item.Owned, item.Paused);
                try
                {
                    item.Sync(Mode(c, i), active, path => get.InvokeFunc(path),
                        (owner, path, value) => set.InvokeFunc(owner, path, value), owner => clear.InvokeFunc(owner));
                    if (prior != (item.Owned, item.Paused))
                        log.Information("[手动技能优先] BMR {Key} 临时接管 {Owned}，暂停 {Paused}，当前 {Actual}。",
                            item.Path, item.Owned, item.Paused, item.Actual?.ToString() ?? "未知");
                }
                catch (Exception ex) { Report(ex); }
            }
        }
        catch (Exception ex) { Report(ex); }
    }

    private void Report(Exception ex)
    {
        issue = "未能核对 BMR 设置，等待接口恢复。";
        if (Environment.TickCount64 < nextError) return;
        nextError = Environment.TickCount64 + 15000;
        log.Warning("[手动技能优先] BMR 临时设置接口异常。{Error}", DiagnosticPrivacy.Error(ex));
    }

    internal void Draw()
    {
        var now = Environment.TickCount64;
        if (now > visibleUntil) next = 0;
        visibleUntil = now + 2000;
        ImGui.TextColored(ToolboxUi.Accent, "BossMod Reborn 临时设置");
        ToolboxHelp.Inline(ToolboxHelp.ManualBmr);
        ImGui.TextWrapped("跟随原设置时不接管。临时设置仅在 PvE 手动优先生效期间使用，退出时撤销。");
        if (issue != null) ImGui.TextWrapped(issue);
        if (saveError != null) ImGui.TextWrapped(saveError);
        for (var i = 0; i < settings.Length; ++i)
        {
            var item = settings[i];
            var mode = Mode(prefs.Current, i);
            ImGui.PushID(item.Path);
            try
            {
                var actual = issue != null ? "待核实" : item.Actual switch { true => "开", false => "关", _ => "待核实" };
                ImGui.TextUnformatted($"{item.Label}  ·  当前{actual}");
                ToolboxHelp.SameLineIfFits(ImGui.GetFontSize() * 9);
                ImGui.SetNextItemWidth(ImGui.GetFontSize() * 8.5f);
                if (ImGui.BeginCombo("##mode", Modes[mode is 1 or 2 ? mode : 0]))
                {
                    try
                    {
                        for (var value = 0; value < Modes.Length; ++value)
                        {
                            if (!ImGui.Selectable(Modes[value], value == mode)) continue;
                            try
                            {
                                prefs.Update(x =>
                                {
                                    if (i == 0) x.ManualBmrQueue = value;
                                    else if (i == 1) x.ManualBmrMouseover = value;
                                    else x.ManualBmrSmartTarget = value;
                                });
                                item.Reselect();
                                next = 0;
                                saveError = null;
                            }
                            catch (Exception) { saveError = "保存失败，沿用原选项。"; }
                        }
                    }
                    finally { ImGui.EndCombo(); }
                }
                if (item.Paused) ImGui.TextWrapped("外部设置已变化或核对失败，已让出。重新选择后再接管。");
            }
            finally { ImGui.PopID(); }
        }
        ImGui.TextWrapped("队列也会接收部分宏和插件请求。悬停目标可替换当前目标，智能选人依赖 BMR 队列。关闭队列会影响依赖它的地面选点和位移保护。");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (!settings.Any(x => x.Owned)) return;
        try
        {
            if (VerifiedPrefix() is not { } prefix) return;
            var clear = pi.GetIpcSubscriber<string, int>(prefix + "ClearTemporary");
            if (clear.HasFunction)
                foreach (var item in settings)
                    try { item.Release(owner => clear.InvokeFunc(owner)); }
                    catch (Exception ex) { Report(ex); }
        }
        catch (Exception ex) { Report(ex); }
    }
}
