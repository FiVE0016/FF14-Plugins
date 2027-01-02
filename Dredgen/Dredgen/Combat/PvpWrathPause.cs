using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// Optional only. The local rotation never calls this adapter to obtain a skill,
// a target, a recommendation or permission to run.
internal sealed class PvpWrathPause(IDalamudPluginInterface pi, IPluginLog log) : IDisposable
{
    private const string Prefix = "Dredgen.PvpPause";
    private const string Idle = "未接管 WrathCombo 自动循环。";
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly Guid WrathId = new("484f5386-49db-45ed-99d9-5f49b28999f9");
    private static readonly Guid ApiId = new("3c22064f-209b-4f83-bc40-b9b8a6fc44d3");
    private static readonly Guid CommonsId = new("6c58d978-eab1-439e-b7d2-4880d9bea76a");
    private long nextCheck, releaseRetry;
    private bool withdrawn, disposed;
    private Connection? current;
    internal string Status { get; private set; } = Idle;

    // One callback belongs to exactly one lease. Never reassert control after
    // the user revoked it or another controller deliberately took precedence.
    private sealed class Lease
    {
        private int cancelled = -1;
        private Guid id;
        internal Guid Id => id;
        internal bool Ended => Volatile.Read(ref cancelled) != -1;
        internal bool Revoked => Volatile.Read(ref cancelled) == 0; // WrathUserManuallyCancelled
        internal void Cancel(int reason, string _) => Volatile.Write(ref cancelled, reason);

        internal bool Acquire(Func<bool> safe, Func<Guid?> register, Func<Guid, bool> owns,
            Func<Guid, bool, int> set, Func<bool> enabled)
        {
            if (id != Guid.Empty || Ended || !safe() || register() is not { } token ||
                token == Guid.Empty || !owns(token)) return false;
            id = token;
            return !Ended && safe() && set(id, false) is 0 or 13 && !Ended && !enabled();
        }

        internal void Release(Action<Guid> release)
        {
            // ReleaseControl removes only our override. Never restore a stale
            // setting by calling SetAutoRotationState(true).
            if (id != Guid.Empty && !Ended) release(id);
            id = Guid.Empty;
        }
    }

    private sealed record Connection(Assembly Plugin, object Provider, Lease Lease,
        ICallGateProvider<int, string, object> Callback, ICallGateSubscriber<bool> Enabled,
        ICallGateSubscriber<Guid, object> Release);

    private static object? Field(object owner, string name) =>
        owner.GetType().GetField(name, Instance)?.GetValue(owner);
    private static object? Property(object owner, string name) =>
        owner.GetType().GetProperty(name, Instance)?.GetValue(owner);
    private static object? Provider(Assembly plugin) =>
        plugin.GetType("WrathCombo.WrathCombo")?.GetField("P", Static)?.GetValue(null) is { } instance
            ? Field(instance, "IPC") : null;

    private static bool Supported(Assembly plugin) =>
        plugin.GetName() is { Name: "WrathCombo", Version: { Major: 1, Minor: 0, Build: 4, Revision: 29 } } &&
        plugin.ManifestModule.ModuleVersionId == WrathId &&
        plugin.GetType("WrathCombo.Services.IPC.Provider")?.GetMethod("SetAutoRotationState",
            [typeof(Guid), typeof(bool)])?.ReturnType.Assembly.ManifestModule.ModuleVersionId == ApiId;

    private bool Loaded(Assembly plugin) =>
        pi.GetPlugin(plugin) is { InternalName: "WrathCombo", IsLoaded: true };
    private bool Same(Connection c) => Loaded(c.Plugin) && ReferenceEquals(c.Provider, Provider(c.Plugin));

    // Wrath 1.0.4.29 can return an existing registration for a matching display
    // name. Verify identity before touching a token, even on a failed attempt.
    private static bool Owns(object provider, Guid token) =>
        Field(provider, "Leasing") is { } leasing && Field(leasing, "Registrations") is IDictionary registrations &&
        registrations[token] is { } entry && Property(entry, "InternalPluginName") is "Dredgen" &&
        Property(entry, "IPCPrefixForCallback") is Prefix;

    // Register and Set may synchronously fetch IPC status. Never probe that
    // getter. Accept AG's matching installed cache, or a warm, unexpired Wrath
    // cache in the provider's own load context. No requests or cache writes.
    private bool SafeToWrite(Assembly plugin, object provider)
    {
        if (!Loaded(plugin) || !ReferenceEquals(Provider(plugin), provider) ||
            Field(provider, "Helper") is not { } helper) return false;
        foreach (var ag in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (ag.GetName().Name != "LocalToolkit" || pi.GetPlugin(ag) is not { IsLoaded: true } ||
                ag.GetType("LocalToolkit.WrathIpcStatus")?.GetField("patchedSession", Static)?.GetValue(null)
                    is not { } session || !ReferenceEquals(Property(session, "Helper"), helper)) continue;
            return Property(session, "Patch") is { } patch && Property(patch, "Installed") is true &&
                Property(session, "Cache") is { } cache && Property(cache, "Status")?.ToString() == "Enabled";
        }
        if (Field(helper, "_ipcEnabled") is not true) return false;
        var commons = AssemblyLoadContext.GetLoadContext(plugin)?.Assemblies.FirstOrDefault(a =>
            a.GetName().Name == "ECommons" && a.ManifestModule.ModuleVersionId == CommonsId);
        return commons?.GetType("ECommons.Throttlers.EzThrottler")?.GetMethod("GetRemainingTime",
            [typeof(string), typeof(bool)])?.Invoke(null, ["ipcLastStatusChecked", false]) is long ms && ms > 60_000;
    }

    internal void Update(long now, bool active)
    {
        if (disposed) return;
        if (releaseRetry != 0)
        {
            if (now < releaseRetry) return;
            Release();
            return;
        }
        if (!active) { Release(); return; }
        if (withdrawn || (now < nextCheck && current?.Lease.Ended != true)) return;
        nextCheck = now + 2500;
        try
        {
            if (current is { } c)
            {
                if (c.Lease.Ended || !Same(c) || !Owns(c.Provider, c.Lease.Id))
                {
                    withdrawn = c.Lease.Revoked;
                    Drop(false);
                    Report(withdrawn ? "已尊重手动撤销，本次不再申请。" : "WrathCombo 租约已结束，等待重新连接。");
                    return;
                }
                if (!c.Enabled.HasFunction || c.Enabled.InvokeFunc())
                {
                    withdrawn = true;
                    Drop(true);
                    Report("WrathCombo 暂停未保持，本次不争夺控制权。");
                    return;
                }
                nextCheck = now + 1000;
                return;
            }

            var plugin = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a =>
                a.GetName().Name == "WrathCombo" && Loaded(a));
            if (plugin == null) { Status = "未加载 WrathCombo，德瑞捷独立运行。"; return; }
            if (!Supported(plugin)) { Report("WrathCombo 版本未验证，跳过临时协调。"); return; }

            var ready = pi.GetIpcSubscriber<bool>("WrathCombo.IPCReady");
            var register = pi.GetIpcSubscriber<string, string, string, Guid?>("WrathCombo.RegisterForLeaseWithCallback");
            var set = pi.GetIpcSubscriber<Guid, bool, int>("WrathCombo.SetAutoRotationState");
            var enabled = pi.GetIpcSubscriber<bool>("WrathCombo.GetAutoRotationState");
            var release = pi.GetIpcSubscriber<Guid, object>("WrathCombo.ReleaseControl");
            if (!ready.HasFunction || !ready.InvokeFunc() || !register.HasFunction || !set.HasFunction ||
                !enabled.HasFunction || !release.HasAction || Provider(plugin) is not { } provider ||
                !SafeToWrite(plugin, provider))
            {
                Report("等待 WrathCombo 协调接口和后台状态就绪，德瑞捷继续独立运行。");
                return;
            }

            var callback = pi.GetIpcProvider<int, string, object>(Prefix + ".WrathComboCallback");
            var lease = new Lease();
            callback.RegisterAction(lease.Cancel);
            current = new(plugin, provider, lease, callback, enabled, release);
            if (!lease.Acquire(() => SafeToWrite(plugin, provider),
                    () => register.InvokeFunc("Dredgen", "DREDGEN PvP 临时暂停", Prefix),
                    token => Owns(provider, token), (token, value) => set.InvokeFunc(token, value),
                    () => enabled.InvokeFunc()))
            {
                withdrawn = lease.Revoked;
                Drop(true);
                nextCheck = now + 30_000;
                Report("WrathCombo 未授予有效暂停，德瑞捷继续独立运行。");
                return;
            }
            Report("已临时暂停 WrathCombo 自动循环，退出 PvP 或停用后释放。");
        }
        catch (Exception ex)
        {
            Drop(true);
            nextCheck = now + 30_000;
            Report($"临时协调不可用，德瑞捷继续独立运行。{DiagnosticPrivacy.Error(ex)}");
        }
    }

    private void Report(string text)
    {
        if (Status == text) return;
        Status = text;
        log.Information("[PvP 循环协调] {Message}", text);
    }

    private void Drop(bool notify)
    {
        if (current is not { } c) return;
        try
        {
            if (notify && Same(c))
                c.Lease.Release(id =>
                {
                    if (!Owns(c.Provider, id)) return;
                    if (!c.Release.HasAction) throw new InvalidOperationException();
                    c.Release.InvokeAction(id);
                    if (Owns(c.Provider, id)) throw new InvalidOperationException();
                });
        }
        catch (Exception ex)
        {
            if (releaseRetry == 0)
                log.Warning("[PvP 循环协调] 释放租约异常。{Error}", DiagnosticPrivacy.Error(ex));
            if (!disposed)
            {
                releaseRetry = Environment.TickCount64 + 1500;
                return;
            }
        }
        releaseRetry = 0;
        current = null;
        try { c.Callback.UnregisterAction(); }
        catch (Exception ex) { log.Warning("[PvP 循环协调] 注销回调异常。{Error}", DiagnosticPrivacy.Error(ex)); }
    }

    internal void Release()
    {
        var hadLease = current != null;
        Drop(true);
        if (current != null) { Status = "等待释放 WrathCombo 临时暂停。"; return; }
        if (hadLease) log.Information("[PvP 循环协调] 已结束德瑞捷临时协调。");
        withdrawn = false;
        nextCheck = 0;
        Status = Idle;
    }

    public void Dispose()
    {
        disposed = true;
        Release();
    }
}
