namespace LocalToolkit;

// Each endpoint is one installed plugin in the default Dalamud profile.
// Keep the live state separate from the state saved for the next launch.
internal sealed record BossEndpoint(string Name, Func<string> State, Func<bool> Wanted,
    Func<bool, Task> Save, Func<Task> Unload, Func<Task> Load);

internal static class BossSwitchPlan
{
    internal static async Task<string> Switch(BossEndpoint from, BossEndpoint to, Func<bool> ipcRegistered,
        Action<Exception> report)
    {
        var original = from.State();
        var target = to.State();
        if (original is not ("Loaded" or "Unloaded") || target is not ("Loaded" or "Unloaded"))
            return "插件正在切换或加载异常，请先在卫月检查两个版本的状态。";

        var wasActive = original == "Loaded";
        var alreadyActive = target == "Loaded";
        var wasWanted = from.Wanted();
        var targetWanted = to.Wanted();
        var loading = false;
        try
        {
            if (wasActive) await from.Unload().ConfigureAwait(false);
            if (from.State() != "Unloaded" || to.State() != target)
                throw new InvalidOperationException("插件状态在切换中发生变化。");
            if (wasWanted) await from.Save(false).ConfigureAwait(false);
            if (from.Wanted()) throw new InvalidOperationException("旧版仍在启用列表中。");
            if (!targetWanted) await to.Save(true).ConfigureAwait(false);
            if (!to.Wanted()) throw new InvalidOperationException("目标版本未能保存。");

            if (alreadyActive && wasActive)
                return $"已关闭 {from.Name}，仅保留 {to.Name}。此前两版同时加载，请重启游戏重建共享接口。";
            if (!alreadyActive)
            {
                // QST uses this shared IPC. Never register another provider over a stale one.
                if (ipcRegistered())
                    return $"旧版接口仍在响应，已设为下次仅加载 {to.Name}。请重启游戏。";
                if (from.State() != "Unloaded" || to.State() != "Unloaded")
                    throw new InvalidOperationException("加载前插件状态发生变化。");
                loading = true;
                await to.Load().ConfigureAwait(false);
            }
            if (to.State() != "Loaded" || from.State() != "Unloaded" || from.Wanted() || !to.Wanted())
                throw new InvalidOperationException("加载结果与预期不符。");
            return ipcRegistered() ? $"已切换至 {to.Name}。" : $"{to.Name} 已加载，共享接口未就绪，请检查卫月日志或重启游戏。";
        }
        catch (Exception error)
        {
            report(error);
            try
            {
                if (loading && to.State() == "LoadError") await to.Unload().ConfigureAwait(false);
                if (to.State() != "Unloaded" || alreadyActive)
                    return "切换中断。请检查卫月中两个版本的状态，避免同时启用。";
                // A failed load must not leave the other version enabled on the next launch.
                if (to.Wanted() != (targetWanted && !wasActive && !wasWanted))
                    await to.Save(targetWanted && !wasActive && !wasWanted).ConfigureAwait(false);
                if (to.Wanted() && (wasActive || wasWanted)) throw new InvalidOperationException("目标仍启用。");
                if (from.Wanted() != (wasActive || wasWanted)) await from.Save(wasActive || wasWanted).ConfigureAwait(false);
                if (wasActive && from.State() == "Unloaded" && !ipcRegistered() && to.State() == "Unloaded")
                    await from.Load().ConfigureAwait(false);
                if (from.State() == original && from.Wanted() == (wasActive || wasWanted))
                    return wasActive ? $"切换失败，已保留或恢复 {from.Name}。" : "切换失败，未加载新版本。";
            }
            catch (Exception rollbackError) { report(rollbackError); }
            return "切换失败，未能确认原状态。请重启游戏并检查卫月插件列表。";
        }
    }
}
