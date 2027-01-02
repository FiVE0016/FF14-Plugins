using System.Reflection;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// BMR's generic NPC cast classifier sees the shield emitter as a hostile helper.
// Filter that specific cast at registration, before its circle loses the action ID.
internal sealed class PvpBlessingGuard : IDisposable
{
    private const uint WorqorChirteh = 1313, Blessing = 46744;
    private const string Standby = "等待进入沃刻其特。";
    private readonly Func<Assembly?> find;
    private readonly Action<string> report;
    private readonly Lock gate = new();
    private Assembly? bound;
    private HashSet<uint>? ignored;
    private bool added, disposed;
    private long nextProbe;

    internal string Status { get; private set; } = Standby;

    internal PvpBlessingGuard(IDalamudPluginInterface pi, IPluginLog log)
        : this(() => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a =>
            !a.IsDynamic && a.GetName().Name == BossProvider.Reborn && BossProvider.IsLoaded(pi, a)),
            state => log.Information("[雪精的祝福] {State}", state)) { }

    private PvpBlessingGuard(Func<Assembly?> find, Action<string> report)
    {
        this.find = find;
        this.report = report;
    }

    private static FieldInfo? Bind(Assembly a)
    {
        if (a.IsDynamic || a.GetName() is not
            { Name: BossProvider.Reborn, Version: { Major: 7, Minor: 5, Build: 8, Revision: 39 } })
            return null;
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var builder = a.GetType("BossMod.AIHintsBuilder");
        if (builder?.GetField("ignore", BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
                is not { IsPrivate: true, IsInitOnly: true } field || field.FieldType != typeof(HashSet<uint>) ||
            builder.GetMethod("OnCastStarted", instance) is not { } cast ||
            builder.GetMethod("CalculateAutoHints", instance) is not { } hints ||
            PluginCompatibility.Fingerprint(cast) != "1667E44FAC7A0A9FE9B662E99BC1066CAC8B3FDBFCE0EFC4B50F43F19E80127C" ||
            PluginCompatibility.Fingerprint(hints) != "C0331D74A9E226ACD49B60E1B3E17DCF293175DC3470FED048EDFAD4C0F153AB")
            return null;
        return field;
    }

    // Framework thread only. No patches, action queue edits, config writes or
    // removal of active hazards. Already registered casts expire normally.
    internal void Update(bool enabled, bool inPvp, uint territory)
    {
        lock (gate)
        {
            if (disposed) return;
            if (!enabled || !inPvp || territory != WorqorChirteh)
            {
                var wasActive = ignored != null;
                Release();
                SetStatus(enabled ? Standby : "已关闭。", wasActive);
                return;
            }

            var now = Environment.TickCount64;
            if (now < nextProbe) return;
            try
            {
                var live = find();
                if (!ReferenceEquals(live, bound))
                {
                    Release();
                    if (live != null)
                    {
                        ignored = Bind(live)?.GetValue(null) as HashSet<uint>;
                        bound = live;
                    }
                }
                if (ignored == null)
                    SetStatus(live == null ? "等待加载 BossMod Reborn。" : "BMR 版本或躲避接口不匹配，未改动禁区。");
                else
                {
                    // Repeated probes must not relinquish ownership of our own entry.
                    if (ignored.Add(Blessing)) added = true;
                    SetStatus(added ? "已排除 BMR 对雪精的祝福（46744）的自动躲避。" : "BMR 已排除雪精的祝福，沿用原设置。");
                }
            }
            catch (Exception error)
            {
                Release();
                SetStatus($"无法核实 BMR 躲避接口，已暂停。{DiagnosticPrivacy.Error(error)}");
            }
            nextProbe = now + 1000;
        }
    }

    private void SetStatus(string value, bool announce = true)
    {
        if (Status == value) return;
        Status = value;
        if (announce) report(value);
    }

    private void Release()
    {
        if (added) ignored?.Remove(Blessing);
        ignored = null;
        bound = null;
        added = false;
        nextProbe = 0;
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Release();
        }
    }
}
