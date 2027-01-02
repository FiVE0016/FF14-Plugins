using System.Reflection;

namespace LocalToolkit;

internal sealed unsafe partial class BossTargetPriorityAdapter
{
    private static bool suppressInPvp;
    private TargetHarmonyPatch? autoTarget;
    private long nextPvpCheck;

    internal string? PvpStatus { get; private set; }

    // The PvP guard survives a refresh of the BossMod target adapter.
    internal void SetPvpSuppression(bool value) => Volatile.Write(ref suppressInPvp, value);

    internal void UpdatePvp(bool active)
    {
        if (!active)
        {
            if (suppressInPvp)
            {
                SetPvpSuppression(false);
                nextPvpCheck = 0;
                PvpStatus = null;
                log.Information("[BossMod 联动] 已解除 PvP 选敌保护。");
            }
            return;
        }
        var now = Environment.TickCount64;
        if (now < nextPvpCheck) return;
        nextPvpCheck = now + 2_000;
        SetPvpSuppression(true);
        var issue = Refresh();
        if (patchInstalled && patch is { } bound && autoTarget == null)
        {
            try
            {
                var boss = bound.Setter.Module.Assembly;
                var rotations = boss.GetName().Name == "BossModReborn" ? boss : AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => a.GetName().Name == "BossMod.Autorotation" &&
                        a.GetType("BossMod.Autorotation.MiscAI.AutoTarget")?.BaseType?.Assembly == boss);
                if (rotations != null && FindAutoTarget(boss, rotations) is { } method)
                {
                    var prefix = typeof(BossTargetPriorityAdapter).GetMethod(nameof(AllowAutoTarget),
                        BindingFlags.NonPublic | BindingFlags.Static)!;
                    var hook = new TargetHarmonyPatch(method, prefix, "local.dredgen.boss-pvp-target");
                    hook.Install();
                    autoTarget = hook;
                }
            }
            catch (Exception error)
            {
                if (now >= nextWarning)
                {
                    nextWarning = now + 30_000;
                    log.Warning(error, "[BossMod 联动] 无法暂停自动选敌模块，保留主目标保护。");
                }
            }
        }

        var state = !Ready ? issue ?? "PvP 中，等待 BossMod 的主目标接口。" :
            autoTarget == null ? "PvP 中，已拦截主目标修改，自动选敌模块未接入。" :
            "PvP 中，已暂停 BossMod 自动选敌并保护主目标。";
        if (PvpStatus != state) log.Information("[BossMod 联动] {State}", state);
        PvpStatus = state;
    }

    internal static MethodInfo? FindAutoTarget(Assembly boss, Assembly rotations)
    {
        var type = rotations.GetType("BossMod.Autorotation.MiscAI.AutoTarget");
        if (type?.BaseType?.Assembly != boss) return null;
        var method = type.GetMethod("Execute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
        return method != null && PluginCompatibility.MatchesMethods(rotations, method) ? method : null;
    }

    private static bool AllowAutoTarget() => !Volatile.Read(ref suppressInPvp);

    partial void RemoveAutoTarget()
    {
        if (autoTarget != null)
        {
            try { autoTarget.Remove(); }
            catch (Exception error) { log.Warning(error, "未能卸载 BossMod 自动选敌回调。"); }
            autoTarget = null;
        }
    }
}
