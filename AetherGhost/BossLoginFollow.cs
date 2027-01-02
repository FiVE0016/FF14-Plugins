using System.Reflection;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// BossMod persists AI.Enabled but creates its follow picker with no selection.
// Issue the same command as choosing #0, at most once per login. Never fight a later manual change.
internal sealed class BossLoginFollow(IDalamudPluginInterface pi, ICommandManager commands, IPluginLog log, bool alreadyLoggedIn)
{
    private const BindingFlags PrivateField = BindingFlags.NonPublic | BindingFlags.Instance;
    private bool freshLogin = !alreadyLoggedIn;
    private bool done;
    private bool verifying;
    private WeakReference<Assembly>? provider;
    private long nextCheck;
    private long deadline;

    internal string? Status { get; private set; }

    // On a toolkit hot reload do not re-enable AI that was deliberately turned off.
    internal static bool ShouldFollow(int slot, bool aiEnabled, bool freshLogin) =>
        slot == -1 && (freshLogin || aiEnabled);

    internal void Update(bool enabled, bool loggedIn, bool ready)
    {
        if (!loggedIn || !enabled)
        {
            freshLogin = true;
            done = verifying = false;
            nextCheck = deadline = 0;
            provider = null;
            Status = null;
            return;
        }
        if (!ready) return;
        var now = Environment.TickCount64;
        if (now < nextCheck) return;
        nextCheck = now + (done ? 2_000 : 500);
        try
        {
            Assembly? assembly = null;
            if (provider != null && (!provider.TryGetTarget(out assembly) || !BossProvider.IsLoaded(pi, assembly)))
            {
                // A switch creates a new AI manager. Never keep following a stale window or IPC provider.
                provider = null;
                assembly = null;
                freshLogin = true;
                done = verifying = false;
                deadline = 0;
            }
            if (done && assembly != null) return;
            if (assembly == null)
            {
                assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => BossProvider.IsLoaded(pi, a));
                if (assembly != null)
                {
                    provider = new(assembly);
                    done = false;
                    deadline = now + 90_000;
                }
            }
            if (done) return;
            if (deadline == 0) deadline = now + 90_000;
            if (now >= deadline)
            {
                Finish(verifying ? "未确认跟随自己，请检查 BossMod。" : "等待 BossMod 超时，本次登录已跳过。");
                return;
            }
            if (assembly?.GetName().Name == "BossModReborn")
            {
                UpdateReborn(assembly, now);
                return;
            }
            if (assembly == null || !commands.Commands.ContainsKey("/vbmai") || FindWindow(assembly) is not { } ai || !ai.DrawConditions())
            {
                Status = "等待 BossMod 识别角色。";
                return;
            }
            var type = ai.GetType();
            if (type.GetField("_masterSlot", PrivateField)?.GetValue(ai) is not int slot ||
                type.GetField("_config", PrivateField)?.GetValue(ai) is not { } config ||
                config.GetType().GetField("Enabled")?.GetValue(config) is not bool aiEnabled)
            {
                Finish("跟随接口不匹配，已保留 BossMod 当前设置。");
                return;
            }
            if (verifying)
            {
                if (slot == 0 && aiEnabled) Finish("已确认跟随自己（#0）。");
                else if (slot > 0) Finish("已选择队友，保留当前跟随。");
                return;
            }
            if (!ShouldFollow(slot, aiEnabled, freshLogin))
            {
                Finish(slot == 0 && aiEnabled ? "已在跟随自己（#0）。" :
                    slot > 0 ? "已选择队友，保留当前跟随。" : "本次重载保留 AI 停用状态。");
                return;
            }

            // /vbmai uses one-based slots. The follow picker uses zero-based slots.
            verifying = true;
            deadline = now + 5_000;
            Status = "正在确认跟随自己。";
            if (!commands.ProcessCommand("/vbmai follow slot1"))
                Finish("BossMod 未接受跟随命令。");
        }
        catch (Exception error)
        {
            Finish($"跟随自己未完成。{DiagnosticPrivacy.Error(error)}");
        }
    }

    private void UpdateReborn(Assembly assembly, long now)
    {
        var type = assembly.GetType("BossMod.AI.AIManager", true)!;
        if (!commands.Commands.ContainsKey("/bmrai") || type.GetField("Instance")?.GetValue(null) is not { } ai)
        {
            Status = "等待 BMR 自动移动就绪。";
            return;
        }
        // /bmrai on still reads the saved FollowSlot, even when an AI hotkey is held.
        if (!BossProvider.IsRebornBuild(assembly) ||
            !PluginCompatibility.MatchesMethods(assembly, type.GetMethod("SwitchToFollow", [typeof(int)])!) ||
            type.GetField("MasterSlot")?.GetValue(ai) is not int slot || type.GetField("Beh") is not { } behaviour ||
            type.GetField("_config", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) is not { } config ||
            config.GetType().GetField("FollowSlot")?.GetValue(config) is not int selected)
        {
            Finish("BMR 跟随接口不匹配，保留当前设置。");
            return;
        }
        if (behaviour.GetValue(ai) != null)
        {
            Finish(slot == 0 ? "BMR 已在跟随自己（#0）。" : "BMR 已选择队友，保留当前跟随。");
            return;
        }
        if (verifying) return;
        if (selected != 0 || slot != 0 || !freshLogin)
        {
            Finish(selected != 0 || slot != 0 ? "BMR 已选择队友，保留当前设置。" : "本次重载保留 BMR 停用状态。");
            return;
        }
        // ON uses the saved zero-based selection without editing FollowSlot or any preset.
        verifying = true;
        deadline = now + 5_000;
        Status = "正在确认 BMR 跟随自己。";
        if (!commands.ProcessCommand("/bmrai on")) Finish("BMR 未接受跟随命令。");
    }

    private static IWindow? FindWindow(Assembly assembly)
    {
        if (assembly.GetType("BossMod.Service")?.GetField("WindowSystem")?.GetValue(null) is not IWindowSystem windows)
            return null;
        var type = assembly.GetType("BossMod.AI.AIWindow");
        return windows.Windows.FirstOrDefault(w => w.GetType() == type);
    }

    private void Finish(string message)
    {
        done = true;
        Status = message;
        log.Information("[BossMod 联动] {Status}", message);
    }
}
