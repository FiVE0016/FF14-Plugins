using System.Collections;
using System.Reflection;

namespace LocalToolkit;

// Only sampled on the framework thread. A drawing packet may own very different
// buffers from the last one, so never infer bytes from the number of packets.
internal sealed class BmrDrawingQueue
{
    private const int Threshold = 128;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private WeakReference<object>? previous;
    private int pending, high;
    private long submitted;
    internal string? Summary { get; private set; }

    internal void Unavailable(string reason)
    {
        previous = null;
        high = 0;
        Summary = $"BMR 绘图队列 · {reason}";
    }

    // A true result requests one log warning for the current sustained backlog.
    internal bool Sample(Assembly assembly)
    {
        try
        {
            var renderer = assembly.GetType("BossMod.Dx11ArenaRenderer");
            var serial = renderer?.GetField("_nextPacketId", Static);
            var field = renderer?.GetField("PendingPackets", Static);
            if (serial?.FieldType != typeof(long) || field?.FieldType is not { IsGenericType: true } type ||
                type.GetGenericTypeDefinition() != typeof(Dictionary<,>) ||
                type.GetGenericArguments()[0] != typeof(nint) || field.GetValue(null) is not IDictionary table)
            {
                Unavailable("当前版本不可读取");
                return false;
            }

            // BMR protects both the id and table with lock(PendingPackets).
            // Never wait for the renderer, walk packets or log inside this lock.
            if (!Monitor.TryEnter(table))
            {
                Unavailable("队列忙，本次跳过");
                return false;
            }
            int count;
            long id;
            try
            {
                count = table.Count;
                id = (long)serial.GetValue(null)!;
            }
            finally { Monitor.Exit(table); }

            var same = previous != null && previous.TryGetTarget(out var prior) &&
                       ReferenceEquals(prior, table) && id >= submitted;
            var change = same ? $"，净变化 {count - pending:+0;-0;0}，期间提交 {id - submitted}，移出 {id - submitted + pending - count}" : "";
            if (!same)
            {
                previous = new(table);
                high = 0;
            }
            pending = count;
            submitted = id;
            high = count >= Threshold ? high + 1 : 0;
            Summary = $"BMR 绘图队列 · 待处理 {count} 包，提交序号 {id}{change}" +
                (high >= 2 ? $"，积压警告（连续 {high} 次达到 {Threshold} 包）" : "");
            return high == 2;
        }
        catch (Exception)
        {
            Unavailable("本次读取失败");
            return false;
        }
    }
}
