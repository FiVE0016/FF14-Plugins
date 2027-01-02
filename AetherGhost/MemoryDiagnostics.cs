using System.Diagnostics;
using System.Runtime.Loader;
using static LocalToolkit.MemoryPoint;
using Entry = (int Number, string Version, System.WeakReference Instance, System.WeakReference Assembly,
    System.WeakReference? Context, long[] Exit);

namespace LocalToolkit;

// The process-wide value may outlive every plugin. Its entire object graph
// must consist of BCL types. Never put plugin DTOs, types, callbacks, tasks,
// Assembly objects or load contexts directly in the AppDomain data slot.
internal sealed class MemoryReloadHistory
{
    private const int Capacity = 32;
    private readonly List<Entry> entries;
    private readonly Entry current;
    private readonly string gate;
    internal int Number => current.Number;

    internal MemoryReloadHistory(object owner, string name, string version)
    {
        var key = "LocalToolkit.Memory.WeakHistory.v1." + name;
        gate = string.Intern(key + ".sync");
        var assembly = owner.GetType().Assembly;
        var context = AssemblyLoadContext.GetLoadContext(assembly);
        lock (gate)
        {
            if (AppDomain.CurrentDomain.GetData(key) is not List<Entry> existing)
            {
                existing = new(Capacity);
                AppDomain.CurrentDomain.SetData(key, existing);
            }
            entries = existing;
            current = (entries.Count == 0 ? 1 : entries[^1].Number + 1, version,
                new(owner), new(assembly), context is { IsCollectible: true } ? new(context) : null, new long[6]);
            if (entries.Count == Capacity) entries.RemoveAt(0);
            entries.Add(current);
        }
    }

    internal void Closing(MemoryPoint p)
    {
        lock (gate)
        {
            var v = current.Exit;
            v[0] = p.At;
            v[1] = p.Private;
            v[2] = p.Managed;
            v[3] = p.G2;
            v[4] = p.Assemblies;
            v[5] = p.GcCommit;
        }
    }

    internal string Describe(MemoryPoint p)
    {
        var total = 0;
        var owners = 0;
        var contexts = 0;
        var collectible = 0;
        var assemblies = 0;
        var afterGc = 0;
        var last = "没有可对照的旧版卸载样本";
        var suspects = "";
        lock (gate)
        {
            foreach (var entry in entries)
            {
                if (entry.Number >= Number) continue;
                ++total;
                var instance = entry.Instance.IsAlive;
                var assembly = entry.Assembly.IsAlive;
                var context = entry.Context?.IsAlive == true;
                if (instance) ++owners;
                if (assembly) ++assemblies;
                if (context) ++contexts;
                if (entry.Context != null) ++collectible;
                var v = entry.Exit;
                if (v[0] == 0) continue;
                var age = Math.Max(0, p.At - v[0]) / 1000;
                var g2 = p.G2 - v[3];
                if (age >= 60 && g2 >= 2 && (instance || context || assembly && entry.Context != null))
                {
                    if (++afterGc <= 5) suspects += $" #{entry.Number}";
                }
                if (entry.Number == Number - 1)
                    last = $"对比 #{entry.Number} v{entry.Version} 卸载前（{age}s，期间 2 代 GC {g2} 次）" +
                        $" 私有 {Diff(p.Private, v[1])}，托管 {Diff(p.Managed, v[2])}，堆提交 {Diff(p.GcCommit, v[5])} MiB，程序集 {p.Assemblies - v[4]:+0;-0;0}";
            }
        }
        return $"同进程第 {Number} 次加载记录，最近 {total} 次加载中旧实例仍可见 {owners}，程序集 {assemblies}，可回收加载上下文 {contexts}/{collectible}\n" +
            last + (afterGc == 0 ? "" : $"\n卸载超过 60 秒且经历至少两次 2 代 GC 后仍可见 {afterGc} 组{suspects}，需复查");
    }
}

internal sealed class MemoryDiagnostics
{
    private readonly object owner;
    private readonly string name, version;
    private readonly Action<MemoryCounters> read;
    private readonly Action<string> log;
    private MemoryReloadHistory? history;
    private readonly MemoryCounters counters = new();
    private MemoryPoint? previous, first;
    private long next, manualAfter;
    private int requested;
    private bool active, settled;
    private volatile bool closed;
    private int growing;
    private volatile string summary = "等待首个样本", reload = "", caches = "", trend = "";
    internal string Summary => summary;
    internal string Reload => reload;
    internal string Caches => caches;
    internal string Trend => trend;

    internal MemoryDiagnostics(object owner, Action<MemoryCounters> read, Action<string> log)
    {
        this.owner = owner;
        this.read = read;
        this.log = log;
        var id = owner.GetType().Assembly.GetName();
        name = id.Name ?? "Unknown";
        version = id.Version?.ToString() ?? "?";
    }

    internal bool RequestSample()
    {
        var now = Environment.TickCount64;
        var after = Volatile.Read(ref manualAfter);
        if (closed || now < after || Interlocked.CompareExchange(ref manualAfter, now + 5000, after) != after)
            return false;
        Interlocked.Exchange(ref requested, 1);
        return true;
    }

    // The ordinary frame path does not read the OS or allocate. Do not catch
    // up missed intervals in a loop if the game was suspended or stalled.
    internal void Tick(bool enabled, long now)
    {
        if (closed) return;
        if (!enabled)
        {
            if (active)
            {
                active = settled = false;
                previous = first = null;
                growing = 0;
                counters.Reset();
                Interlocked.Exchange(ref requested, 0);
            }
            return;
        }
        if (active && now < next && Volatile.Read(ref requested) == 0) return;
        var manual = Interlocked.Exchange(ref requested, 0) != 0;
        var opening = !active;
        active = true;
        var settling = !opening && !settled && now >= next;
        if (opening) next = now + (name == "Dredgen" ? 35000 : 15000);
        else if (now >= next) { settled = true; next = now + 60000; }
        Sample(now, opening ? history == null ? "加载后" : "开启" :
            settling ? "加载后复查" : manual ? "手动" : "定时", false, true);
    }

    internal void Close(bool enabled, long now, bool onFramework)
    {
        if (closed) return;
        closed = true;
        if (enabled && active) Sample(now, "卸载前", true, onFramework);
    }

    private void Sample(long now, string phase, bool closing, bool readLive)
    {
        var start = Stopwatch.GetTimestamp();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        history ??= new(owner, name, version);
        var p = Capture(now);
        if (closing) history.Closing(p);
        first ??= p;
        var changes = "首个样本，等待对照";
        if (previous is { } prior)
        {
            growing = p.Private > prior.Private && prior.Private >= 0 ? growing + 1 : 0;
            changes = $"距上次 {Math.Max(0, now - prior.At) / 1000}s，私有 {Diff(p.Private, prior.Private)}，托管 {Diff(p.Managed, prior.Managed)}，" +
                $"累计新分配 {Diff(p.Allocated, prior.Allocated)} MiB，GC 暂停增加 {p.Pause - prior.Pause} ms，2 代 GC {p.G2 - prior.G2} 次\n" +
                $"本次启用以来 私有 {Diff(p.Private, first.Value.Private)}，托管 {Diff(p.Managed, first.Value.Managed)} MiB" +
                (growing >= 3 ? $"，私有提交连续增长 {growing} 次" : "");
        }
        previous = p;
        summary = $"{DateTime.Now:HH:mm:ss}  {phase}  PID {Environment.ProcessId}  v{version}\n{p}";
        reload = history.Describe(p);
        if (readLive)
        {
            counters.Begin();
            try { read(counters); caches = counters.Describe() + " " + ReloadBridge.Describe(); }
            catch (Exception ex) { caches = $"本次缓存读取失败（{ex.GetType().Name}）"; }
        }
        else caches = "沿用上次框架线程样本  " + caches;
        var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        trend = changes + $"\n本次采集 {elapsed:F2} ms，当前线程分配 {bytes / 1024d:F1} KiB（不含日志）";
        log($"[内存诊断] {name} #{history.Number} {summary}。{trend}".Replace('\n', ' '));
        log($"[内存诊断] {name} #{history.Number} {phase} {reload}".Replace('\n', ' '));
        log($"[内存诊断] {name} #{history.Number} {phase} 缓存  {caches}");
    }
}
