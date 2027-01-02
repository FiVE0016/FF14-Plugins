using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit.WinMan;

internal sealed class OverlapMonitor : IDisposable
{
    internal sealed record Finding(string Key, string Title, FeatureBackup? Backup, bool? Current, bool CanChange,
        bool Verified, string? Profile, string? Parts, string Peers)
    {
        internal bool Whole => !Key.Contains('.');
        internal string Owner => OverlapRule.Owner(Key);
    }
    internal sealed record Pair(OverlapRule Rule, Finding Left, Finding Right, bool Suspended, bool Verified);
    internal sealed record Report(Pair[] Rows, Dictionary<string, Finding> Controls,
        Dictionary<string, OverlapAccess.Provider> Providers, string[] Unreadable, DateTime CheckedAt, bool IncompatibleQuest);
    internal sealed record OutsideChange(DateTime Time, string Key, string Title, string Detail);
    private sealed record Disk(Dictionary<string, OverlapAccess.Provider> Providers, Dictionary<string, bool> Flags,
        Dictionary<string, FeatureBackup> Recovery, HashSet<string> Damaged, bool Confirmed);
    private readonly OverlapAccess access;
    private readonly OverlapLedger ledger;
    private readonly string configDirectory;
    private readonly IPluginLog log;
    private Task<Disk>? scan;
    private Task<bool?>? verify;
    private Task<string>? switching;
    private Finding? requested;
    private FeatureBackup? checking;
    private bool restoring, locked, wasVisible, disposed;
    private long nextScan, nextPoll, timeout;
    private readonly List<OutsideChange> changes = [];
    private readonly Dictionary<string, (bool Value, string? Parts, string? Profile)> observed = [];
    private readonly Dictionary<string, OverlapAccess.Provider> known = [];
    private bool initialized;
    private string? ownKey;
    internal Report? Last { get; private set; }
    internal string? Message { get; private set; }
    internal IReadOnlyList<OutsideChange> Changes => changes;
    internal bool Scanning => scan != null;
    internal bool Busy => requested != null || locked;

    internal OverlapMonitor(IDalamudPluginInterface pi, ToolboxPreferences preferences, IPluginLog log, string directory)
    {
        this.log = log;
        access = new(pi, preferences);
        configDirectory = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory))!;
        ledger = new(Path.Combine(directory, "feature-backups"));
    }

    internal void Refresh() => nextScan = 0;
    internal void Dismiss() => Message = null;
    internal void ClearChanges() => changes.Clear();

    internal void Request(Finding item)
    {
        if (Busy || disposed || !item.CanChange || Last?.Controls.GetValueOrDefault(item.Key) != item) return;
        requested = item;
        Message = null;
    }

    private Disk ReadDisk(Dictionary<string, OverlapAccess.Provider> providers, Finding? action)
    {
        var versions = providers.Where(p => p.Value.Loaded).ToDictionary(pair => pair.Key, pair => pair.Value.Version);
        var flags = OverlapSnapshot.Read(configDirectory, versions);
        var recovery = new Dictionary<string, FeatureBackup>();
        var damaged = new HashSet<string>();
        foreach (var key in OverlapLedger.Keys)
        {
            try { if (ledger.Read(key) is { } entry) recovery[key] = entry; }
            catch (Exception) { damaged.Add(key); }
        }
        foreach (var name in versions.Keys) flags[name] = true;
        // The aggregate flag alone cannot distinguish two different sets
        // of active job presets or duty phases. Recheck the exact subset.
        var confirmed = true;
        if (action is { Whole: false } && providers.TryGetValue(action.Owner, out var source) &&
            (action.Parts != null || action.Backup?.OriginalParts != null || action.Owner is "MappingTheRealm" or "AutoDuty"))
        {
            var record = action.Backup ?? new FeatureBackup(action.Key, source.Id, source.Version, true,
                DateTime.UtcNow, action.Profile) { OriginalParts = action.Parts };
            confirmed = OverlapAccess.ReadSaved(configDirectory, record) == action.Current;
        }
        return new(providers, flags, recovery, damaged, confirmed);
    }

    internal static bool SameProviders(Dictionary<string, OverlapAccess.Provider> first,
        Dictionary<string, OverlapAccess.Provider> second) =>
        first.Count == second.Count && first.All(p => second.GetValueOrDefault(p.Key) == p.Value);

    private static readonly Dictionary<string, string> Titles = OverlapLedger.Modules.ToDictionary(key => key, key =>
        key switch
        {
            "Wayfinder.Advance" => "自动进行对话",
            "Wayfinder.SkipDialogue" => "自动跳过所有对话",
            "Wayfinder.SkipCutscenes" => "自动跳过所有动画 CG",
            "Wayfinder.SkipOnAccept" => "智能接取任务时跳过一切",
            "Dredgen.Radar" => "前线雷达（点位和人物）",
            "Questionable.ConfigureTextAdvance" => "任务期间接管 TextAdvance",
            _ => OverlapRules.All.First(r => key == r.Target || key == r.Keep).Title,
        });

    internal static bool Compatible(FeatureBackup backup, OverlapAccess.Provider provider) =>
        backup.Installation == provider.Id && (backup.Version == provider.Version ||
            backup is { Key: "Navex.EnableDTR" or "Navex.ShowWaypoints", Profile: null, OriginalParts: null,
                Version: "1.0.4.0" or "1.0.6.0" or "1.0.7.0" } && provider.Version is "1.0.6.0" or "1.0.7.0" or "1.0.8.0");

    private Report Evaluate(Disk data, bool visible)
    {
        var states = data.Flags;
        access.AddPreferences(states);
        var questBlocked = states.ContainsKey("BossModReborn") || !states.ContainsKey("BossMod") ||
            !states.ContainsKey("MappingTheRealm");
        var controls = new Dictionary<string, Finding>();
        var unreadable = new HashSet<string>();
        foreach (var key in OverlapLedger.Keys)
        {
            var owner = OverlapRule.Owner(key);
            var whole = owner == key;
            var provider = data.Providers.GetValueOrDefault(owner);
            var backup = data.Recovery.GetValueOrDefault(key);
            if (provider == null && backup == null && !data.Damaged.Contains(key)) continue;
            var title = whole ? "整个插件" : Titles[key];
            var loaded = provider is { Loaded: true };
            var same = provider != null && (provider.Id != Guid.Empty || owner is "LocalToolkit" or "Dredgen" or "Wayfinder") &&
                (backup == null || Compatible(backup, provider));
            var safe = !data.Damaged.Contains(key);
            if (!safe) unreadable.Add("恢复记录 · " + OverlapRule.Label(owner) + " " + title);
            bool? current = null;
            string? profile = null, parts = null;
            var verified = false;
            var writable = false;
            try
            {
                if (whole)
                {
                    current = provider?.Loaded;
                    verified = current != null;
                    writable = visible && safe && same && provider is { Development: false } &&
                        (loaded || backup != null) &&
                        !(owner == "BossModReborn" && states.ContainsKey("BossMod"));
                }
                else if (loaded)
                {
                    var saved = states.TryGetValue(key, out var flag) ? flag : (bool?)null;
                    var live = owner is "LocalToolkit" or "Dredgen" or "Wayfinder" ? saved : access.Read(key);
                    current = live ?? saved;
                    if (live.HasValue) states[key] = live.Value;
                    // MTR may override a global default on a per-character basis.
                    verified = live.HasValue && (live == saved || owner == "MappingTheRealm");
                    if (live.HasValue && owner is ("AutoDuty" or "WrathCombo" or "MappingTheRealm"))
                    {
                        profile = access.Profile(key);
                        if (owner is "AutoDuty" or "WrathCombo") parts = access.Capture(key);
                    }
                    writable = visible && safe && same && verified && (backup != null || live == true) &&
                        (backup == null || backup.Profile == profile && access.Matches(backup, live!.Value)) &&
                        (backup != null && live == true || access.CanChange(key));
                    if (backup == null && (key == "WrathCombo.Interrupt" && data.Recovery.ContainsKey("WrathCombo.TankInterrupt")
                        || key == "WrathCombo.TankInterrupt" && data.Recovery.ContainsKey("WrathCombo.Interrupt")))
                        writable = false;
                    if (current == null && backup != null) unreadable.Add(OverlapRule.Label(owner) + " " + title);
                }
            }
            catch (Exception) { writable = verified = false; unreadable.Add(OverlapRule.Label(owner) + " " + title); }
            controls[key] = new(key, title, backup, current, writable, verified, profile, parts, "");
        }
        // Include the other side in the click snapshot. A user may have changed
        // either half between drawing the row and the asynchronous recheck.
        foreach (var key in controls.Keys.ToArray())
        {
            if (!visible || !controls[key].CanChange) continue;
            var peers = OverlapRules.All.Where(r => key == r.Target || key == r.Keep)
                .Select(r => r.Target == key ? r.Keep : r.Target);
            controls[key] = controls[key] with
            {
                Peers = string.Concat(peers.Select(p => states.TryGetValue(p, out var enabled) ? enabled ? '1' : '0' : '?')),
            };
        }
        var rows = new List<Pair>();
        foreach (var rule in OverlapRules.All)
        {
            if (!rule.Applies(states)) continue;
            Finding? Side(string key) => key == "LocalToolkit"
                ? new(key, "整个插件", null, true, false, true, null, null, "") : controls.GetValueOrDefault(key);
            if (Side(rule.Target) is not { } left || Side(rule.Keep) is not { } right) continue;
            var suspended = (left.Owner == "Questionable" || right.Owner == "Questionable") && questBlocked;
            rows.Add(new(rule, left, right, suspended, left.Verified && right.Verified));
        }
        return new(rows.ToArray(), controls, data.Providers, unreadable.Order().ToArray(), DateTime.Now, questBlocked);
    }

    // Bounded session history. Unknown / unreadable samples never manufacture
    // an off transition. A manual change never creates or rewrites a backup.
    private void Observe(Report report)
    {
        void Record(string key, string title, string detail)
        {
            if (key == ownKey) return;
            changes.Insert(0, new(report.CheckedAt, key, title, detail));
            if (changes.Count > 50) changes.RemoveAt(changes.Count - 1);
        }
        foreach (var key in OverlapLedger.Plugins)
        {
            var before = known.GetValueOrDefault(key);
            var after = report.Providers.GetValueOrDefault(key);
            if (initialized && before != after)
            {
                var detail = after == null ? "已移除或暂时不可用" : before == null ? "新检测到插件" :
                    before.Version != after.Version || before.Id != after.Id ? "版本或安装实例已更换" :
                    after.Loaded ? "已启用" : "已停用";
                Record(key, "整个插件", detail);
            }
            if (after == null) known.Remove(key);
            else known[key] = after;
        }
        foreach (var item in report.Controls.Values)
        {
            if (item.Whole || item.Current is not bool value || !item.Verified) continue;
            var current = (value, item.Parts, item.Profile);
            if (observed.TryGetValue(item.Key, out var old) && current != old)
            {
                var detail = old.Profile != item.Profile ? "配置档已切换" :
                    old.Value == value ? "所含子项已变化" : value ? "关闭 → 开启" : "开启 → 关闭";
                Record(item.Key, item.Title, detail);
            }
            observed[item.Key] = current;
        }
        ownKey = null;
        initialized = true;
    }

    internal void Tick(bool visible, bool loggingOut, Func<string?> block)
    {
        if (disposed) return;
        var now = Environment.TickCount64;
        if (visible != wasVisible) { wasVisible = visible; nextScan = 0; }
        try
        {
            if (checking != null) { Verify(now); return; }
            if (requested != null && (!visible || loggingOut)) { Finish("已取消尚未执行的操作。"); return; }
            if (loggingOut) { scan = null; return; }
            if (requested != null && !locked)
            {
                if (block() is { } why) { Finish(why); return; }
                if (!PluginCatalog.TryEnter()) { Finish("插件中心正在处理其他操作。"); return; }
                locked = true;
                scan = null;
                nextScan = 0;
            }
            if (scan == null)
            {
                if (now < nextScan || (!locked && PluginCatalog.Busy)) return;
                nextScan = now + (visible ? 3000 : 15000);
                if (!visible && block() != null) return;
                var providers = access.Providers();
                var selection = requested;
                scan = Task.Run(() => ReadDisk(providers, selection));
                return;
            }
            if (!scan.IsCompleted) return;
            var completed = scan;
            scan = null;
            var data = completed.GetAwaiter().GetResult();
            if (!SameProviders(data.Providers, access.Providers()))
            {
                Last = null;
                Finish("插件加载状态有变，请重新核对。");
                return;
            }
            var snapshot = Evaluate(data, visible);
            Observe(snapshot);
            var previous = Last;
            Last = snapshot;
            if (requested is not { } action) return;
            if (block() is { } issue) { Finish(issue); return; }
            if (!data.Confirmed || previous == null || !SameProviders(previous.Providers, data.Providers) ||
                snapshot.Controls.GetValueOrDefault(action.Key) != action || !action.CanChange)
            {
                Finish("开关、版本或配置发生变化，已取消操作。");
                return;
            }
            Change(action, data, now);
        }
        catch (Exception ex)
        {
            var change = Busy;
            log.Warning("[重复检测] {Error}", DiagnosticPrivacy.Error(ex.GetBaseException()));
            Finish(change ? "未能确认操作结果，请核对原插件及恢复记录。" : "部分设置暂时无法读取，请稍后刷新。");
            if (!change) { Last = null; nextScan = now + 15000; }
        }
    }

    private void Change(Finding item, Disk data, long now)
    {
        var owner = data.Providers[item.Owner];
        var backup = item.Backup ?? new FeatureBackup(item.Key, owner.Id, owner.Version, true, DateTime.UtcNow, item.Profile)
            { OriginalParts = item.Parts };
        restoring = item.Backup != null;
        if (item.Whole)
        {
            if (PluginCatalog.OverlapState(item.Key, owner.Id, owner.Version, out _) != item.Current)
            {
                Finish("请核对卫月合集、安装状态或版本互斥。未更改插件。");
                return;
            }
        }
        else if (!access.Matches(backup, item.Current!.Value)) throw new InvalidOperationException();
        if (restoring)
        {
            if (ledger.Read(item.Key) != backup) throw new InvalidOperationException();
        }
        else ledger.Save(backup);
        // If the user already restored this item, just verify and retire the record.
        if (!restoring || item.Current != backup.Original)
        {
            ownKey = item.Key;
            if (item.Whole) switching = PluginCatalog.SetOverlapAsync(backup, restoring);
            else access.Apply(backup, restoring);
        }
        checking = backup;
        nextPoll = now + 300;
        timeout = now + (item.Whole ? 30000 : 10000);
    }

    private void Verify(long now)
    {
        var item = checking!;
        var action = requested!;
        if (now < nextPoll) return;
        if (switching is { IsCompleted: false })
        {
            if (now > timeout) Finish("卫月仍在切换插件，已保留恢复记录，请稍后核对。");
            return;
        }
        nextPoll = now + 350;
        if (switching != null)
        {
            var result = switching.GetAwaiter().GetResult();
            switching = null;
            if (PluginCatalog.OverlapState(item.Key, item.Installation, item.Version, out _) != restoring)
            {
                Finish(result + " 请核对启停结果，已保留恢复记录。");
                return;
            }
        }
        var provider = access.Providers().GetValueOrDefault(action.Owner);
        if (provider == null || !Compatible(item, provider) ||
            (!action.Whole && (!provider.Loaded || access.Profile(item.Key) != item.Profile)))
        {
            Finish("插件或配置已切换，保留恢复记录。");
            return;
        }
        if (now > timeout)
        {
            Finish("未能同时确认运行状态和已保存值，已保留恢复记录。请刷新核对。");
            return;
        }
        if (verify is { IsCompleted: false }) return;
        if (action.Whole)
        {
            if (provider.Loaded != restoring ||
                PluginCatalog.OverlapState(item.Key, item.Installation, item.Version, out _) != restoring) return;
        }
        else
        {
            var matches = access.Matches(item, restoring);
            var persisted = verify?.GetAwaiter().GetResult();
            verify = null;
            if (!matches) return;
            if (persisted != restoring)
            {
                verify = Task.Run(() => OverlapAccess.ReadSaved(configDirectory, item));
                return;
            }
        }
        if (restoring) ledger.Complete(item, true, true);
        // Establish our verified new baseline immediately. A user may
        // change it again before the next periodic scan.
        if (action.Whole) known[item.Key] = provider;
        else observed[item.Key] = (restoring, access.Capture(item.Key), item.Profile);
        ownKey = null;
        Finish($"{OverlapRule.Label(action.Owner)} · {action.Title} 已" +
            (restoring ? "恢复原值。" : "关闭，可在「恢复记录」中还原。"));
    }

    private void Finish(string? message)
    {
        if (locked)
        {
            if (switching is { IsCompleted: false } job)
                _ = job.ContinueWith(_ => PluginCatalog.Exit(), TaskScheduler.Default);
            else PluginCatalog.Exit();
        }
        locked = false;
        requested = null;
        checking = null;
        verify = null;
        switching = null;
        scan = null;
        Message = message;
        nextScan = 0;
    }

    public void Dispose()
    {
        disposed = true;
        Finish(null);
    }
}
