namespace LocalToolkit
{
    public sealed partial class Plugin
    {
        private void ReadMemoryCaches(MemoryCounters c)
        {
            windowManager?.ReadMemoryCaches(c);
            translations?.ReadMemoryCaches(c);
            wrathTankTarget?.ReadMemoryCaches(c);
            if (autoPotion != null) c.Add("物品药效分类", autoPotion.ClassifiedItemCount);
            if (marketPrices != null) c.Add("物价缓存", marketPrices.CachedResults);
        }
    }

    internal sealed partial class WrathTankTargetAdapter
    {
        internal void ReadMemoryCaches(MemoryCounters c)
        {
            c.Add("锁血观测", floor.ObservationCount);
            c.Add("队伍集火记录", partyPressure.Count);
        }
    }

    internal sealed partial class PluginTranslationManager
    {
        internal void ReadMemoryCaches(MemoryCounters c)
        {
            // Fixed adapter slots only. Do not inspect assemblies or enumerate patches.
            var providers = 0;
            var patches = 0;
            foreach (var entry in entries)
            {
                if (entry.Provider != null) ++providers;
                patches += entry.Translation?.ScreenPatchCount ?? 0;
            }
            c.Add("汉化程序集引用", providers);
            c.Add("汉化界面补丁", patches);
        }
    }
}

namespace LocalToolkit.WinMan
{
    internal sealed partial class WindowManagerModule
    {
        internal void ReadMemoryCaches(MemoryCounters c)
        {
            // Read immutable snapshot lengths and published render counters only.
            // Do not open the installer or create fallback UI objects for a sample.
            var index = Volatile.Read(ref center);
            var icons = Volatile.Read(ref launcherIcons);
            var ids = manager?.DiagnosticIds ?? Volatile.Read(ref fallbackIds);
            c.Add("插件中心本地", index?.Local.Length ?? 0);
            c.Add("插件中心商店", index?.Store.Length ?? 0);
            c.Add("速启条目", Volatile.Read(ref launcherEntries).Length);
            c.Add("速启图标索引", icons?.IndexedEntries ?? 0);
            c.Add("速启本地纹理", icons?.LocalWraps ?? 0);
            c.Add("窗口诊断编号", ids?.CachedIdCount ?? 0);
            ReadBmrDrawingQueue(c.DrawingQueue);
        }

        private void ReadBmrDrawingQueue(BmrDrawingQueue queue)
        {
            try
            {
                // An old assembly may survive a hot reload. Only use the one
                // Dalamud currently reports as loaded, never a name match alone.
                var live = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a =>
                    !a.IsDynamic && a.FullName?.StartsWith(BossProvider.Reborn + ",", StringComparison.Ordinal) == true &&
                    BossProvider.IsLoaded(pi, a));
                if (live == null)
                {
                    var plugin = pi.InstalledPlugins.FirstOrDefault(p => p.InternalName == BossProvider.Reborn);
                    queue.Unavailable(plugin == null ? "未安装" : plugin.IsLoaded ? "无法定位运行实例" : "未加载");
                    return;
                }
                if (queue.Sample(live) && queue.Summary is { } warning)
                    log.Warning("[内存诊断] {DrawingQueue}", warning);
            }
            catch (Exception) { queue.Unavailable("插件状态不可读取"); }
        }
    }
}
