using System.Reflection;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// Reborn can be loaded after the native input hook. In that order, Push consumes
// the request before UseAction reaches us. Intercept only a NEW PvE raise at
// that boundary. Never pop, clear or re-order existing entries.
internal sealed class RaiseManualQueue(IDalamudPluginInterface pi, IPluginLog log, RaiseExecution guard) : IDisposable
{
    private static RaiseManualQueue? current;
    private readonly RaiseExecution execution = guard;
    private FieldInfo? raw;
    private TargetHarmonyPatch? patch;
    private long next;

    internal void Refresh(long now)
    {
        if (now < next) return;
        next = now + 5000;
        if (patch != null && BossProvider.IsLoaded(pi, patch.Assembly)) return;
        Dispose();
        try
        {
            var a = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x =>
                BossModRotationBuild.IsReborn(x) && BossProvider.IsLoaded(pi, x));
            if (a == null) return;
            patch = CreatePatch(a);
            raw = a.GetType("BossMod.ActionID", true)!.GetField("Raw")!;
            patch.Install();
            Volatile.Write(ref current, this);
            log.Information("[复活管理] 已接入 BMR 复活键入队前检查，保留已有队列。");
        }
        catch (Exception error)
        {
            Dispose();
            next = now + 60000;
            log.Warning("[复活管理] BMR 入队前检查不可用，保留技能入口检查。{Error}", DiagnosticPrivacy.Error(error));
        }
    }

    // Inspect at intent and before a delayed follow-up. Do not let the final
    // action compete with a manual request that arrived between the two steps.
    internal bool Pending()
    {
        const BindingFlags hidden = BindingFlags.NonPublic;
        if (patch is not { Installed: true } active || !BossProvider.IsLoaded(pi, active.Assembly)) return false;
        var type = active.Assembly.GetType("BossMod.ActionManagerEx");
        if (type?.GetField("Instance", hidden | BindingFlags.Static)?.GetValue(null) is not { } manager ||
            type.GetField("_manualQueue", hidden | BindingFlags.Instance)?.GetValue(manager) is not { } manual)
            return false;
        return manual.GetType().GetField("_queue", hidden | BindingFlags.Instance)?.GetValue(manual)
            is System.Collections.ICollection { Count: > 0 };
    }

    private static TargetHarmonyPatch CreatePatch(Assembly a)
    {
        var action = a.GetType("BossMod.ActionID");
        if (!BossModRotationBuild.IsReborn(a) ||
            action?.GetField("Raw") is not { IsStatic: false, IsInitOnly: true } packed || packed.FieldType != typeof(uint) ||
            a.GetType("BossMod.ManualActionQueueTweak")?.GetMethod("Push", [
                action, typeof(ulong), typeof(float), typeof(bool),
                typeof(Func<(ulong, System.Numerics.Vector3?)>), typeof(Func<ulong>)]) is not { IsStatic: false } method ||
            method.ReturnType != typeof(bool))
            throw new NotSupportedException("未核对的 BMR 手动动作入口。");
        return new(method, typeof(RaiseManualQueue).GetMethod(nameof(BeforePush), BindingFlags.NonPublic | BindingFlags.Static)!,
            "local.localtoolkit.bmr-raise-input");
    }

    private static bool BeforePush(object __0, ulong __1, ref bool __result)
    {
        var owner = Volatile.Read(ref current);
        if (owner == null) return true;
        try
        {
            if (owner.raw?.GetValue(__0) is not uint packed || packed >> 24 != 1) return true;
            var spell = packed & 0xFFFFFF;
            if (!RaiseTargets.IsRaise(spell))
            {
                if (owner.execution.ManualPriority?.QueueDecision(spell, __1, owner) is not { } decision)
                    return true;
                __result = decision;
                return false;
            }
            if (!owner.execution.HandleQueuedInput(spell, __1)) return true;
            // Push's return value means "consumed", including invalid or duplicate
            // presses. Returning false here would send the same request downstream.
            __result = true;
            return false;
        }
        catch (Exception) { return true; }
    }

    public void Dispose()
    {
        Interlocked.CompareExchange(ref current, null, this);
        var old = patch;
        patch = null;
        raw = null;
        old?.Remove();
    }
}
