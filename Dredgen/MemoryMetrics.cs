using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace LocalToolkit;

// All figures are process/CLR totals. Neither a private commit nor a working
// set can be assigned to an individual plugin. HeapSizeBytes is last-GC data.
internal readonly record struct MemoryPoint(long At, long Private, long Working, long Free, long CommitLeft,
    long Managed, long Heap, long GcCommit, long Fragmented, long Allocated, long Pause,
    int G0, int G1, int G2, int Assemblies, uint Handles)
{
    internal const long MiB = 1L << 20;
    internal static string Size(long bytes) => bytes < 0 ? "未知" : $"{bytes / (double)MiB:F1}";
    internal static string Diff(long current, long previous) => current < 0 || previous < 0
        ? "未知" : $"{(current - previous) / (double)MiB:+0.0;-0.0;0.0}";

    internal static MemoryPoint Capture(long now)
    {
        var process = new ProcessCounters { Size = (uint)Unsafe.SizeOf<ProcessCounters>() };
        var machine = new SystemCounters { Size = (uint)Unsafe.SizeOf<SystemCounters>() };
        var valid = ProcessMemory(-1, ref process, process.Size);
        var system = SystemMemory(ref machine, machine.Size) && machine.PageSize > 0;
        ProcessHandles(-1, out var handles);
        var gc = GC.GetGCMemoryInfo();
        var allocated = GC.GetTotalAllocatedBytes(precise: false);
        return new(now, valid ? (long)process.Private : -1, valid ? (long)process.Working : -1,
            system ? (long)(machine.Available * machine.PageSize) : -1,
            system ? Math.Max(0, (long)machine.Limit - (long)machine.Commit) * (long)machine.PageSize : -1,
            GC.GetTotalMemory(forceFullCollection: false), gc.HeapSizeBytes, gc.TotalCommittedBytes, gc.FragmentedBytes,
            allocated, GC.GetTotalPauseDuration().Ticks / TimeSpan.TicksPerMillisecond,
            GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
            AppDomain.CurrentDomain.GetAssemblies().Length, handles);
    }

    public override string ToString() =>
        $"进程共享（MiB） 私有提交 {Size(Private)}，工作集 {Size(Working)}，系统可用 {Size(Free)}，系统提交余量 {Size(CommitLeft)}\n" +
        $"托管估计 {Size(Managed)}，上次 GC 堆 {Size(Heap)}，堆提交 {Size(GcCommit)}，碎片 {Size(Fragmented)}\n" +
        $"GC 累计 0/1/2 代 {G0}/{G1}/{G2}，累计暂停 {Pause} ms，程序集 {Assemblies}，进程句柄 {Handles}";

    // K32 queries access the current process and system summary directly,
    // without enumerating processes, reading virtual memory or creating handles.
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessCounters
    {
        internal uint Size, Faults;
        internal nuint Peak, Working, QuotaPeakPaged, QuotaPaged, QuotaPeakNonPaged, QuotaNonPaged,
            PageFile, PeakPageFile, Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemCounters
    {
        internal uint Size;
        internal nuint Commit, Limit, Peak, Physical, Available, Cache, Kernel, Paged, NonPaged, PageSize;
        internal uint Handles, Processes, Threads;
    }

    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo", ExactSpelling = true)]
    private static extern bool ProcessMemory(nint process, ref ProcessCounters info, uint size);
    [DllImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo", ExactSpelling = true)]
    private static extern bool SystemMemory(ref SystemCounters info, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetProcessHandleCount", ExactSpelling = true)]
    private static extern bool ProcessHandles(nint process, out uint count);
}

// Fixed space; cache names are compile-time labels, never keys or user data.
// Unavailable samples (e.g. a busy callback queue) break a growth streak.
internal sealed class MemoryCounters
{
    private struct Row
    {
        internal string? Name;
        internal int Count, Peak, Delta, Streak, Seen;
        internal long Bytes;
    }

    private readonly Row[] rows = new Row[24];
    private int sample, used;
#if !DREDGEN
    internal BmrDrawingQueue DrawingQueue { get; private set; } = new();
#endif
    internal void Reset()
    {
        Array.Clear(rows);
        sample = used = 0;
#if !DREDGEN
        DrawingQueue = new();
#endif
    }
    internal void Begin() => ++sample;

    internal void Add(string label, int count, long bytes = -1)
    {
        if (sample == 0 || string.IsNullOrEmpty(label) || count < 0) return;
        var i = 0;
        while (i < used && rows[i].Name != label) ++i;
        if (i == rows.Length) return;
        if (i == used) ++used;
        ref var row = ref rows[i];
        if (row.Seen == sample) return;
        var continuous = row.Name != null && row.Seen == sample - 1;
        row.Name = label;
        row.Delta = continuous ? count - row.Count : 0;
        row.Streak = continuous && (row.Delta > 0 || row.Bytes >= 0 && bytes > row.Bytes) ? row.Streak + 1 : 0;
        row.Count = count;
        row.Peak = Math.Max(row.Peak, count);
        row.Bytes = bytes;
        row.Seen = sample;
    }

    internal string Describe()
    {
        var text = new StringBuilder(384);
        for (var i = 0; i < used; ++i)
        {
            ref var row = ref rows[i];
            if (row.Seen != sample) continue;
            if (text.Length > 0) text.Append('；');
            text.Append(row.Name).Append(' ').Append(row.Count);
            if (row.Delta != 0) text.Append(row.Delta > 0 ? " (+" : " (").Append(row.Delta).Append(')');
            if (row.Peak > row.Count) text.Append(" 峰").Append(row.Peak);
            if (row.Bytes >= MemoryPoint.MiB) text.Append(' ').Append(MemoryPoint.Size(row.Bytes)).Append(" MiB");
            else if (row.Bytes > 0) text.Append(' ').Append(row.Bytes).Append(" B");
            if (row.Streak >= 3) text.Append(" ↑连续").Append(row.Streak).Append("次");
        }
#if !DREDGEN
        if (DrawingQueue.Summary is { } queue)
        {
            if (text.Length > 0) text.Append('；');
            text.Append(queue);
        }
#endif
        return text.Length == 0 ? "暂无可读取的缓存计数" : text.ToString();
    }
}
