using System.Runtime.CompilerServices;

namespace LocalToolkit;

public sealed partial class Plugin
{
    private void ReadMemoryCaches(MemoryCounters c)
    {
        PvpTerrain.ReadMemoryCaches(c);
        // Dalamud owns the GPU textures. The only plugin cache here holds
        // retry deadlines, not the textures or an estimate of their size.
        c.Add("纹理重试表", PvpWorldMap.TextureRetryCount);
        c.Add("音频原生缓冲", RadarWaveOutput.BufferCount, RadarWaveOutput.BufferBytes);
        c.Add("音频回收失败", RadarWaveOutput.DriverRetained);
        combat?.ReadMemoryCaches(c);
    }
}

internal sealed partial class PvpTerrain
{
    internal static void ReadMemoryCaches(MemoryCounters c)
    {
        // Bounded by the known map sheets and their ten windows. A completed
        // task publishes immutable vector data. Never inspect a UI-owned list.
        var index = Volatile.Read(ref Pending);
        int loaded = 0, buffered = 0;
        long vectors = 0, drawing = 0;
        foreach (var item in index)
        {
            if (!item.Value.IsCompletedSuccessfully || item.Value.Result is not { } terrain) continue;
            ++loaded;
            vectors += terrain.vectorBytes;
            long bytes = Volatile.Read(ref terrain.projected)?.BufferBytes ?? 0;
            foreach (var window in terrain.windows)
                bytes += (long)window.BufferSlots * Unsafe.SizeOf<Strip>();
            if (bytes > 0) ++buffered;
            drawing += bytes;
        }
        c.Add("矢量地形图", loaded, vectors);
        c.Add("地形绘制缓冲图", buffered, drawing);
    }
}

internal sealed unsafe partial class PvpCombatModule
{
    internal void ReadMemoryCaches(MemoryCounters c)
    {
        // Access the existing audio bus without opening a store or a device.
        var audio = soundBus?.CachedAudio() ?? default;
        c.Add("雷达音频缓存", audio.Clips, audio.Bytes);
        var players = (mapFrame?.Players.Length ?? 0) + (mapBack?.Length ?? 0);
        c.Add("地图角色双缓冲槽", players, (long)players * Unsafe.SizeOf<PvpAwareness.Contact>());
        var markers = (published?.Markers.Length ?? 0) + (miniPublished?.Markers.Length ?? 0);
        c.Add("原图标记快照", markers, (long)markers * Unsafe.SizeOf<PvpFieldMarker>());
        c.Add("地图轨迹", mapDots.TrackCount);
        c.Add("战场角色历史", Awareness.HistoryCount);
        c.Add("移动视线历史", sight.TrackCount);
        c.Add("防御窗口", guardWatch.WindowCount);
        c.Add("斩杀目标历史", finisherHistory.Count);
        c.Add("统计技能", stats.Rows.Count);
        c.Add("待结算记录", impactTiming.PendingCount);
        // The network callback shares these queues. Skip a busy sample
        // rather than compete with the receiver or report a false zero.
        if (Monitor.TryEnter(replies))
        {
            int pending;
            try { pending = replies.Count + confirmations.Count; }
            finally { Monitor.Exit(replies); }
            c.Add("回执队列", pending);
        }
        if (Monitor.TryEnter(tacticalQueue))
        {
            int pending;
            try { pending = tacticalQueue.Count + pressureQueue.Count + arrivals.Count + incomingLimits.Count; }
            finally { Monitor.Exit(tacticalQueue); }
            c.Add("战术事件队列", pending);
        }
    }
}
