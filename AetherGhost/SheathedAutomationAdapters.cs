using System.Collections;
using System.Reflection;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

internal sealed class SheathedAutomationAdapters(IDalamudPluginInterface pi, IPluginLog log, Func<bool> paused) : IDisposable
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string HarmonyOwner = "local.localtoolkit.sheathed-automation";
    private static readonly string[] Supported = ["BossMod", "BossModReborn", "WrathCombo"];
    private static SheathedAutomationAdapters? current;
    private readonly Func<bool> isPaused = paused;
    internal DutyCountdownMonitor? Countdown { get; init; }
    internal Func<bool>? PauseMovement { get; init; }
    internal Func<bool>? RaiseProtection { get; init; }
    internal Func<bool>? GuardedWrath { get; init; }
    internal ManualActionPriority? Manual { get; init; }
    private readonly Dictionary<string, List<TargetHarmonyPatch>> patches = new(StringComparer.Ordinal);
    private DutyActivity? duty;
    private BossBinding? boss;
    private (FieldInfo Instance, FieldInfo Behaviour)? rebornAi;
    private bool dutyKnown;
    private long nextCheck;
    private long nextWarning;
    private string? issue;

    internal IFramework? DutyFramework { get; init; }

    // BMR has no AI.IsEnabled IPC. Its navigation target may be empty while AI is following.
    internal static (FieldInfo Instance, FieldInfo Behaviour)? RebornFields(Assembly? assembly)
    {
        if (assembly?.GetType("BossMod.AI.AIManager") is not { } type ||
            type.GetField("Instance") is not { IsStatic: true } instance || instance.FieldType != type ||
            type.GetField("Beh") is not { IsStatic: false } behaviour ||
            behaviour.FieldType != assembly.GetType("BossMod.AI.AIBehaviour")) return null;
        return (instance, behaviour);
    }

    internal bool RebornControlsMovement() =>
        rebornAi is not { } fields || fields.Instance.GetValue(null) is not { } manager ||
        fields.Behaviour.GetValue(manager) != null;

    internal bool TryReadDutyActivity(out bool routeRunning, out bool navigationRunning)
    {
        routeRunning = false;
        navigationRunning = false;
        if (!dutyKnown) return false;
        if (duty == null) return true;
        try
        {
            var activity = duty.Read(DutyFramework?.LastUpdateUTC ?? default);
            routeRunning = activity == DutyActivity.State.Route;
            navigationRunning = activity == DutyActivity.State.Navigation;
            return activity != DutyActivity.State.Unknown;
        }
        catch (Exception error)
        {
            Warn(error, "暂时无法检查 AutoDuty 的运行阶段。");
            return false;
        }
    }

    internal string? Refresh()
    {
        var now = Environment.TickCount64;
        if (now < nextCheck) return issue;
        nextCheck = now + 2_000;
        Volatile.Write(ref current, this);

        var loaded = AppDomain.CurrentDomain.GetAssemblies().Where(assembly =>
        {
            var name = assembly.GetName().Name;
            return BossProvider.IsBoss(assembly) ? BossProvider.IsLoaded(pi, assembly) :
                name is "AutoDuty" or "WrathCombo" && pi.GetPlugin(assembly) is { IsLoaded: true };
        }).ToArray();
        var autoDuty = loaded.FirstOrDefault(assembly => assembly.GetName().Name == "AutoDuty");
        rebornAi = RebornFields(loaded.FirstOrDefault(a => a.GetName().Name == BossProvider.Reborn));
        RefreshDuty(autoDuty);

        var problems = new List<string>();
        var conflict = loaded.Count(BossProvider.IsBoss) > 1;
        if (conflict) problems.Add("多个 BossMod 实例已加载，暂停收刀联动。");
        if (autoDuty != null && (!dutyKnown || duty is { Complete: false }))
            problems.Add("AutoDuty 状态接口不完整，无法判断时暂不暂停或接管移动。");
        foreach (var name in Supported)
        {
            var assembly = conflict && name != "WrathCombo" ? null :
                loaded.FirstOrDefault(candidate => candidate.GetName().Name == name);
            if (patches.TryGetValue(name, out var existing))
            {
                if (assembly == existing[0].Assembly)
                {
                    if (existing.Any(p => !p.Owned)) problems.Add(name + " 收刀暂停回调归属异常，请检查内存诊断。");
                    continue;
                }
                if (boss?.Movement.Module.Assembly == existing[0].Assembly) boss = null;
                Remove(existing);
                patches.Remove(name);
            }
            if (assembly == null) continue;
            var installing = new List<TargetHarmonyPatch>();
            try
            {
                Bind(name, assembly, installing);
                foreach (var patch in installing) patch.Install();
                patches.Add(name, installing);
                log.Information("{Plugin} 的收刀暂停接口已就绪。", name);
            }
            catch (Exception error)
            {
                Remove(installing);
                if (boss?.Movement.Module.Assembly == assembly) boss = null;
                problems.Add(name + " 收刀暂停接口不匹配，其他插件独立运行。");
                Warn(error, "无法启用 " + name + " 的收刀暂停接口。");
            }
        }
        return issue = problems.Count == 0 ? null : string.Join(" ", problems);
    }

    private void RefreshDuty(Assembly? assembly)
    {
        if (assembly == null)
        {
            duty = null;
            dutyKnown = true;
            return;
        }
        if (duty?.Assembly == assembly) return;
        duty = null;
        dutyKnown = false;
        try
        {
            duty = new DutyActivity(assembly, pi, Warn);
            dutyKnown = true;
            log.Information("AutoDuty {Version} 收刀例外使用公开状态接口，暂停与移动补充检测完整 {Complete}。",
                assembly.GetName().Version?.ToString() ?? "未知", duty.Complete);
        }
        catch (Exception error) { Warn(error, "暂时无法连接 AutoDuty 状态接口。"); }
    }

    private void Bind(string name, Assembly assembly, List<TargetHarmonyPatch> list)
    {
        Type ResolveType(string qualifiedName) => assembly.GetType(qualifiedName, throwOnError: true)!;
        void Add(MethodInfo? target, string callback)
        {
            if (target == null) throw new MissingMethodException(name, callback);
            list.Add(new(target, typeof(SheathedAutomationAdapters).GetMethod(callback,
                BindingFlags.Static | BindingFlags.NonPublic)!, HarmonyOwner));
        }

        switch (name)
        {
            case "BossMod":
            case "BossModReborn":
                var reborn = name == "BossModReborn";
                var hints = ResolveType(BossTargetPriorityAdapter.ExecutorName(assembly));
                var move = ResolveType("BossMod.MovementOverride");
                var action = ResolveType("BossMod.ActionManagerEx");
                var queue = ResolveType("BossMod.ActionQueue");
                var entry = ResolveType("BossMod.ActionQueue+Entry");
                var angle = ResolveType("BossMod.Angle");
                var executeHints = hints.GetMethod("Execute", Type.EmptyTypes);
                var best = queue.GetMethod("FindBest");
                var executeAction = action.GetMethod("ExecuteAction", PrivateInstance);
                var binding = new BossBinding(Field(hints, reborn ? "_movementOverride" : "<movementOverride>P"),
                    new(move, "DesiredDirection", reborn), new(move, "DesiredSpinDirection", reborn),
                    new(move, "MisdirectionThreshold", reborn), Activator.CreateInstance(angle, [MathF.PI])!,
                    new(action, "AutoQueue", reborn), new(entry, "Manual", reborn),
                    new(entry, "Action", reborn), new(ResolveType("BossMod.ActionID"), "Raw", reborn),
                    queue.GetField("Entries") ?? throw new MissingFieldException(queue.FullName, "Entries"));
                if (binding.EntryAction.ValueType != ResolveType("BossMod.ActionID") || binding.Raw.ValueType != typeof(uint) ||
                    executeAction?.GetParameters().FirstOrDefault()?.ParameterType != binding.EntryAction.ValueType)
                    throw new InvalidOperationException("BossMod 执行技能接口发生变化。");
                if (!BossTargetPriorityAdapter.KnownModule(assembly) &&
                    (!PluginCompatibility.MatchesMethods(assembly, executeHints!, best!, executeAction!) ||
                     (!reborn && !PluginCompatibility.MatchesMethods(assembly,
                         binding.Direction.Setter!, binding.Spin.Setter!, binding.Misdirection.Setter!,
                         binding.Queue.Getter!, binding.Manual.Getter!)) ||
                     (reborn && (!PluginCompatibility.MatchesMethods(assembly, action.GetMethod("FinishActionGather")!) ||
                         binding.Direction.ValueType != typeof(System.Numerics.Vector3?) ||
                         Nullable.GetUnderlyingType(binding.Spin.ValueType) != angle || binding.Misdirection.ValueType != angle)) ||
                     binding.Queue.ValueType != entry || binding.Manual.ValueType != typeof(bool) ||
                     binding.Entries.FieldType != typeof(List<>).MakeGenericType(entry) ||
                     !binding.Movement.FieldType.IsAssignableFrom(move)))
                    throw new InvalidOperationException("BossMod 的移动或技能队列接口发生变化。");
                boss = binding;
                Add(executeHints, nameof(PauseBossHints));
                Add(best, nameof(PauseBossQueue));
                Add(executeAction, nameof(PauseBossExecution));
                // The auto-attack toggle is separate from the action queue.
                var toggle = assembly.GetType("BossMod.AutoAutosTweak")?.GetMethod("GetDesiredState",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, [typeof(bool), typeof(ulong)]);
                if (toggle?.ReturnType == typeof(bool)) Add(toggle, nameof(GuardAutoAttack));
                else log.Warning("{Plugin} 的自动普攻切换接口未识别。", name);
                break;
            case "WrathCombo":
                var run = ResolveType("WrathCombo.AutoRotation.AutoRotationController").GetMethod("Run",
                    BindingFlags.Static | BindingFlags.NonPublic, Type.EmptyTypes);
                if (!WrathActionTargetAdapter.KnownModule(assembly) &&
                    !PluginCompatibility.MatchesMethods(assembly, run!))
                    throw new InvalidOperationException("WrathCombo 的自动循环入口发生变化。");
                Add(run, nameof(AllowAutomation));
                break;
        }
    }

    private static FieldInfo Field(Type type, string name) => type.GetField(name, PrivateInstance) ??
        throw new MissingFieldException(type.FullName, name);

    private static bool AllowAutomation()
    {
        var adapter = Volatile.Read(ref current);
        if (adapter?.Manual?.Yield() == true) return false;
        if (adapter == null || !adapter.isPaused()) return true;
        // Wrath's scheduler has no action ID yet. Only let it propose actions
        // if both action-level filters are available on this client.
        return adapter.Countdown?.Preparing == true && adapter.GuardedWrath?.Invoke() == true;
    }

    internal static bool ShouldSuppressAutoAttack(bool currentState, bool waiting) => !currentState && waiting;

    private static bool GuardAutoAttack(bool __0, ref bool __result)
    {
        var adapter = Volatile.Read(ref current);
        if (!ShouldSuppressAutoAttack(__0, adapter?.Countdown?.Blocked == true || adapter?.RaiseProtection?.Invoke() == true)) return true;
        __result = false;
        return false;
    }

    internal static bool CanKeepEntry(bool manual, uint raw, Func<uint, bool> allows)
    {
        var id = raw & 0xFFFFFF;
        return manual || (raw >> 24 == 1 && id != 0 && allows(id));
    }

    private bool AllowsPreparation(uint id) => Countdown?.AllowsSpell(id) == true;

    private static void PauseBossQueue(object __instance)
    {
        var adapter = Volatile.Read(ref current);
        if (adapter?.boss is not { } binding) return;
        var manual = adapter.Manual?.Holding == true;
        if (!manual && !adapter.isPaused()) return;
        try
        {
            if (binding.Entries.GetValue(__instance) is not IList entries) return;
            var preparing = !manual && adapter.Countdown?.Preparing == true;
            for (var index = entries.Count - 1; index >= 0; --index)
            {
                var entry = entries[index];
                if (binding.Manual.GetValue(entry) is true) continue;
                if (preparing && binding.Raw.GetValue(binding.EntryAction.GetValue(entry)) is uint raw &&
                    CanKeepEntry(false, raw, adapter.AllowsPreparation)) continue;
                entries.RemoveAt(index);
            }
        }
        catch (Exception error) { adapter.Warn(error, "无法清理 BossMod 的自动技能建议。"); }
    }

    private static bool PauseBossExecution(object __instance, object __0)
    {
        var adapter = Volatile.Read(ref current);
        if (adapter?.boss is not { } binding) return true;
        var manual = adapter.Manual?.Holding == true;
        if (!manual && !adapter.isPaused()) return true;
        try
        {
            if (binding.Manual.GetValue(binding.Queue.GetValue(__instance)) is true) return true;
            if (manual) return false;
            // __0 is normalized by BossMod just before execution. It may no
            // longer be the same action that was present in the queue.
            return binding.Raw.GetValue(__0) is uint raw && CanKeepEntry(false, raw, adapter.AllowsPreparation);
        }
        catch (Exception error)
        {
            adapter.Warn(error, "无法确认 BossMod 技能队列来源。");
            return adapter.Countdown?.Blocked != true;
        }
    }

    internal static bool HoldMovement(bool pauseMovement, bool countdown, bool preparing) =>
        !preparing && (countdown || pauseMovement);

    private static bool PauseBossHints(object __instance)
    {
        var adapter = Volatile.Read(ref current);
        if (adapter?.boss is not { } binding || !adapter.isPaused()) return true;
        if (!HoldMovement(adapter.PauseMovement?.Invoke() == true, adapter.Countdown?.Blocked == true,
                adapter.Countdown?.Preparing == true)) return true;
        try
        {
            var movement = binding.Movement.GetValue(__instance);
            binding.Direction.SetValue(movement, null);
            binding.Spin.SetValue(movement, null);
            binding.Misdirection.SetValue(movement, binding.NoMisdirection);
            return false;
        }
        catch (Exception error) { adapter.Warn(error, "无法暂停 BossMod 自动移动。"); return true; }
    }

    private void Remove(IEnumerable<TargetHarmonyPatch> installed)
    {
        foreach (var patch in installed)
            try { patch.Remove(); }
            catch (Exception error) { Warn(error, "无法移除收刀暂停的插件回调。"); }
    }

    private void Warn(Exception error, string message)
    {
        var now = Environment.TickCount64;
        if (now < nextWarning) return;
        nextWarning = now + 10_000;
        log.Warning(error, message);
    }

    public void Dispose()
    {
        Interlocked.CompareExchange(ref current, null, this);
        rebornAi = null;
        duty = null;
        boss = null;
        dutyKnown = false;
        foreach (var list in patches.Values) Remove(list);
        patches.Clear();
    }

    private sealed record BossBinding(FieldInfo Movement, BossMember Direction, BossMember Spin, BossMember Misdirection,
        object NoMisdirection, BossMember Queue, BossMember Manual, BossMember EntryAction, BossMember Raw, FieldInfo Entries);
}
