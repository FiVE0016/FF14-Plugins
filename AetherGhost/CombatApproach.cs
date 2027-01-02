using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace LocalToolkit;

internal sealed unsafe class CombatApproach : IDisposable
{
    private const uint NoLineOfSight = 562;
    private const float MaximumStepDistance = 10;
    private const float TargetRelocationSquared = 4;
    private const float PlayerRelocationSquared = 9;
    private const int RequestLifetime = 250;
    private const int FindTimeout = 1_500;
    private const int MoveTimeout = 2_500;
    private const int RetryDelay = 5_000;
    internal const int RetryWindow = 20_000;

    private static readonly InputId[] ManualMovementBindings =
    [
        InputId.MOVE_FORE, InputId.MOVE_BACK, InputId.MOVE_LEFT, InputId.MOVE_RIGHT,
        InputId.MOVE_STRIFE_L, InputId.MOVE_STRIFE_R, InputId.MOVE_AND_STEER,
        InputId.AUTORUN_KEY, InputId.AUTORUN_PAD,
    ];

    private readonly record struct Intent(uint Action, ulong Target, long At);

    internal readonly record struct RetryLimit(uint Territory, ulong Player, ulong Target, Vector3 PlayerPosition,
        Vector3 Destination, long Expires, int Attempts)
    {
        internal int CountFor(uint territory, ulong player, ulong target, Vector3 start, Vector3 destination, long now) =>
            now < Expires && Territory == territory && Player == player && Target == target &&
            Vector3.DistanceSquared(PlayerPosition, start) <= PlayerRelocationSquared &&
            Vector3.DistanceSquared(Destination, destination) <= TargetRelocationSquared ? Attempts : 0;
    }

    private sealed class Attempt(Intent intent, NavigationBinding binding, NavigationMode mode, uint territory, IPlayerCharacter player,
        Vector3 destination, CancellationTokenSource cancellation, Task<IReadOnlyList<Vector3>> pathfind, long deadline)
    {
        internal readonly Intent Intent = intent;
        internal NavigationBinding Binding = binding;
        internal readonly NavigationMode Mode = mode;
        internal readonly ulong PlayerId = player.GameObjectId;
        internal readonly uint Territory = territory;
        internal readonly Vector3 Start = player.Position;
        internal readonly Vector3 Destination = destination;
        internal readonly CancellationTokenSource Cancellation = cancellation;
        internal Task<IReadOnlyList<Vector3>> Pathfind = pathfind;
        internal Task? Movement;
        internal long Deadline = deadline;
        internal ulong HardTarget = player.TargetObjectId;
        internal List<Vector3>? Route;
    }

    private readonly NavigationManager navigation;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly IPluginLog log;
    private readonly Func<bool> enabled;
    private readonly Func<bool> canApproach;
    private readonly Func<IBattleChara, bool>? isInvulnerable;
    private readonly Func<IGameObject, bool>? isSightBlocked;
    private Intent? request;
    private ulong preferredReachable;
    private Attempt? attempt;
    private RetryLimit? retry;
    private long nextAttempt;
    private long nextWarning;
    private volatile bool disposed;

    internal CombatApproach(NavigationManager navigation, IFramework framework, IClientState client, ICondition condition,
        IObjectTable objects, IPluginLog log, Func<bool> enabled, Func<bool> canApproach,
        Func<IBattleChara, bool>? isInvulnerable = null, Func<IGameObject, bool>? isSightBlocked = null)
    {
        this.navigation = navigation;
        this.framework = framework;
        this.client = client;
        this.condition = condition;
        this.objects = objects;
        this.log = log;
        this.enabled = enabled;
        this.canApproach = canApproach;
        this.isInvulnerable = isInvulnerable;
        this.isSightBlocked = isSightBlocked;
        framework.Update += Update;
    }

    // The caller supplies the action and enemy already chosen by manual input or an active rotation.
    internal void Request(uint actionId, ulong targetId)
    {
        if (disposed || !framework.IsInFrameworkUpdateThread || !enabled() || actionId == 0 || targetId == 0)
            return;
        var now = Environment.TickCount64;
        if (attempt != null || now >= nextAttempt)
            request = new(actionId, targetId, now);
    }

    internal void PreferReachableTarget(ulong targetId)
    {
        if (!disposed && framework.IsInFrameworkUpdateThread && enabled() && targetId != 0)
            preferredReachable = targetId;
    }

    private void Update(IFramework _)
    {
        if (disposed)
            return;
        var now = Environment.TickCount64;
        var latest = request;
        var reachable = preferredReachable;
        request = null;
        preferredReachable = 0;
        try
        {
            if (latest is { } pending && ShouldYieldToReachable(pending.Target, reachable))
                latest = null;
            if (reachable != 0 && retry is { } last && last.Target == reachable)
                retry = null;
            if (!enabled())
            {
                retry = null;
                nextAttempt = 0;
                End("设置已关闭");
            }
            else if (attempt is { } running)
            {
                if (ShouldYieldToReachable(running.Intent.Target, reachable))
                {
                    End("已找到可直接攻击的其他目标");
                    return;
                }
                Continue(running, latest, now);
            }
            else if (latest is { } intent && now - intent.At <= RequestLifetime && now >= nextAttempt)
                Start(intent, now);
        }
        catch (NavigationDeclined decline)
        {
            End(decline.Message);
        }
        catch (Exception error)
        {
            Warn(error);
            End("导航接口暂时无法验证");
        }
    }

    private void Start(Intent intent, long now)
    {
        nextAttempt = now + 500;
        if (!TryGetPlayer(out var player) || UserMoving() || AlreadyMoving() ||
            !TryReadAction(intent, player, out var target, out var result))
            return;

        var territory = client.TerritoryType;
        if (result == 0 && retry is { } clear && clear.Territory == territory &&
            clear.Player == player.GameObjectId && clear.Target == intent.Target)
            retry = null;
        if (!ConfirmsSightBlock(result, target))
            return;

        var delta = target.Position - player.Position;
        var horizontal = new Vector2(delta.X, delta.Z).Length() - target.HitboxRadius - player.HitboxRadius;
        if (!Finite(delta) || MathF.Abs(delta.Y) > 4 || horizontal > 16)
            return;

        var retries = retry?.CountFor(territory, player.GameObjectId, intent.Target, player.Position, target.Position, now) ?? 0;
        if (retries >= 2)
            return;

        if (navigation.Flag?.Busy == true || navigation.WorldVisit?.Active == true ||
            navigation.Acquire() is not { } binding) return;

        var cancellation = new CancellationTokenSource();
        try
        {
            var start = player.Position;
            var destination = target.Position;
            var query = Calculate(ref binding, start, destination, cancellation.Token);
            attempt = new(intent, binding, navigation.Mode, territory, player, destination, cancellation, query, now + FindTimeout);
            retry = new(territory, player.GameObjectId, intent.Target, start, destination, now + RetryWindow, retries + 1);
            nextAttempt = now + RetryDelay;
            navigation.Report($"{binding.Name} 正在计算短距离路径。");
            log.Information("[视线靠近] 技能 {Action} 视线受阻，使用 {Provider} 计算短距离路径。", intent.Action, binding.Name);
        }
        catch
        {
            cancellation.Dispose();
            throw;
        }
    }

    private NavigationBinding? Next(NavigationEngine engine) =>
        navigation.Mode != NavigationMode.PreferRealm || engine == NavigationEngine.Realm ? null :
        navigation.Acquire(excludeNavex: engine != NavigationEngine.Sparrow,
            excludeVnav: engine == NavigationEngine.Vnav, excludeSparrow: true);

    private Task<IReadOnlyList<Vector3>> Calculate(ref NavigationBinding binding, Vector3 start, Vector3 destination,
        CancellationToken token)
    {
        while (true)
        {
            try { return binding.Driver.Calculate(binding.Provider, start, destination, token); }
            catch (NavigationDeclined)
            {
                if (Next(binding.Engine) is not { } fallback) throw;
                binding = fallback;
            }
        }
    }

    private void Continue(Attempt running, Intent? latest, long now)
    {
        if (!TryGetPlayer(out var player) || UserMoving() || client.TerritoryType != running.Territory ||
            player.GameObjectId != running.PlayerId || (latest is { } newer && newer.Target != running.Intent.Target))
        {
            End("玩家已接管或场景、目标已变化");
            return;
        }
        var hardTarget = player.TargetObjectId;
        if (hardTarget != running.HardTarget && hardTarget != running.Intent.Target)
        {
            End("当前选中的目标已变化");
            return;
        }
        running.HardTarget = hardTarget;
        var binding = running.Binding;
        if (now >= running.Deadline || running.Mode != navigation.Mode || !navigation.IsCurrent(binding))
        {
            End("已超时、设置变化或原导航实例已退出");
            return;
        }
        if (!TryReadAction(running.Intent, player, out var target, out var result) ||
            Vector3.DistanceSquared(target.Position, running.Destination) > TargetRelocationSquared ||
            !Finite(target.Position))
        {
            End("敌人已移动或当前技能无法指定它");
            return;
        }
        if (result == 0)
        {
            retry = null;
            End("当前技能已打得到目标");
            return;
        }

        // A verified LoS-blocked approach may still need the rest of its short route after the view clears.
        if (result != NoLineOfSight && !IsRangeFailure(result))
        {
            End("当前技能因其他原因无法打到目标");
            return;
        }
        var state = navigation.Poll(force: true);
        if (running.Route is { } route)
        {
            if (running.Movement is { IsFaulted: true } or { IsCanceled: true })
                End("移动已取消或执行失败");
            else if (!binding.Driver.Owns(binding.Provider, route))
                End("路径已结束或由其他寻路接管", stopPath: false);
            else if (!state.CanContinue(binding.Engine, calculating: false, ownsRoute: true))
                End("其他导航接管或移动许可变化");
            return;
        }

        if (!ConfirmsSightBlock(result, target))
        {
            End("启动移动前视线已恢复");
            return;
        }
        if (!state.CanContinue(binding.Engine, calculating: true, ownsRoute: false) || AlreadyMoving() ||
            Vector3.DistanceSquared(player.Position, running.Start) > 0.5f)
        {
            End("算路期间已开始移动或有其他导航");
            return;
        }
        if (!running.Pathfind.IsCompleted)
            return;
        if (running.Pathfind.IsCanceled || state.Get(binding.Engine).State != NavigationState.Idle)
        {
            End("算路已取消或其他算路已开始");
            return;
        }

        var resultPath = running.Pathfind.IsFaulted && binding.Engine == NavigationEngine.Sparrow ?
            Array.Empty<Vector3>() : running.Pathfind.GetAwaiter().GetResult();
        _ = running.Pathfind.Exception;
        var waypoints = BoundRoute(player.Position, resultPath);
        // Navex executes a plan ID, not an edited list. A bounded prefix must
        // never be mistaken for permission to execute the entire original path.
        if (waypoints.Count == 0 || binding.Engine == NavigationEngine.Navex && !waypoints.SequenceEqual(resultPath))
        {
            if (binding.Driver is NavexNavigation driver) driver.Abandon(binding.Provider);
            if (Next(binding.Engine) is { } fallback)
            {
                running.Pathfind = Calculate(ref fallback, player.Position, running.Destination, running.Cancellation.Token);
                running.Binding = fallback;
                running.Deadline = now + FindTimeout;
                navigation.Report($"{binding.Name} 无可用短途路径，改由 {fallback.Name} 算路。");
                return;
            }
            End("未找到可用的短距离路径");
            return;
        }
        // Validate the original provider and every other movement owner again before dispatch.
        if (!navigation.IsCurrent(binding) || !navigation.Poll(force: true).CanSubmit(binding.Engine))
        {
            End("提交前其他导航已开始或接口变化");
            return;
        }
        running.Route = waypoints;
        running.Deadline = now + MoveTimeout;
        running.Movement = binding.Driver.Move(binding.Provider, waypoints);
        if (!binding.Driver.Owns(binding.Provider, waypoints))
        {
            End("导航未接收短距离路径", stopPath: false);
            return;
        }
        navigation.Report($"{binding.Name} 正在执行工具箱的短距离接近。");
        log.Information("[视线靠近] {Provider} 已沿已验证路径短距离移动。", binding.Name);
    }

    private bool TryGetPlayer(out IPlayerCharacter player)
    {
        player = null!;
        if (!client.IsLoggedIn || client.IsPvP || condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.OccupiedInCutSceneEvent] ||
            condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78] ||
            condition[ConditionFlag.OccupiedInEvent] || condition[ConditionFlag.OccupiedInQuestEvent] ||
            condition[ConditionFlag.Mounted] || condition[ConditionFlag.RidingPillion] || condition[ConditionFlag.Jumping] ||
            condition[ConditionFlag.Jumping61] || condition[ConditionFlag.Casting] || condition[ConditionFlag.Casting87] ||
            objects.LocalPlayer is not { IsDead: false, Address: not 0 } local || local.IsCasting || !canApproach())
            return false;
        player = local;
        return true;
    }

    private bool ConfirmsSightBlock(uint result, IGameObject target) =>
        ConfirmsSightBlock(result, IsRangeFailure(result) && isSightBlocked?.Invoke(target) == true);

    internal static bool ConfirmsSightBlock(uint result, bool rayBlocked) =>
        result == NoLineOfSight || (IsRangeFailure(result) && rayBlocked);

    private static bool IsRangeFailure(uint result) => result is 565 or 566;

    internal static bool ShouldYieldToReachable(ulong current, ulong reachable) => reachable != 0 && reachable != current;

    private bool TryReadAction(Intent intent, IPlayerCharacter player, out IBattleChara target, out uint result)
    {
        target = null!;
        result = 0;
        if (objects.SearchById(intent.Target) is not IBattleChara
            { Address: not 0, IsTargetable: true, IsDead: false, CurrentHp: > 0 } enemy ||
            (enemy.StatusFlags & StatusFlags.Hostile) == 0 || isInvulnerable?.Invoke(enemy) == true ||
            !ActionManager.CanUseActionOnTarget(intent.Action, (GameObject*)enemy.Address))
            return false;
        target = enemy;
        result = ActionManager.GetActionInRangeOrLoS(intent.Action, (GameObject*)player.Address, (GameObject*)enemy.Address);
        return true;
    }

    private static bool AlreadyMoving()
    {
        var map = AgentMap.Instance();
        return map == null || map->IsPlayerMoving;
    }

    internal bool Busy => attempt != null || request.HasValue;
    internal string? ActiveProvider => attempt?.Binding.Name;

    internal void CancelByUser()
    {
        if (disposed) return;
        var expected = attempt;
        _ = framework.RunOnFrameworkThread(() =>
        {
            if (disposed || !ReferenceEquals(expected, attempt)) return;
            request = null;
            nextAttempt = Environment.TickCount64 + RetryDelay;
            End("已手动停止本次接近");
        });
    }

    private static bool UserMoving() => ManualMovement() ||
        FFXIVClientStructs.FFXIV.Client.Game.Control.InputManager.IsAutoRunning();

    internal static bool ManualMovement(bool includeInterrupts = true)
    {
        var input = UIInputData.Instance();
        if (input == null)
            return true;
        if (includeInterrupts && (input->IsInputIdDownIgnoreGamepadModifier(InputId.JUMP) ||
            input->IsInputIdDownIgnoreGamepadModifier(InputId.ESC) ||
            input->IsInputIdDownIgnoreGamepadModifier(InputId.PAD_CANCEL))) return true;
        foreach (var binding in ManualMovementBindings)
            if (input->IsInputIdDownIgnoreGamepadModifier(binding))
                return true;
        const MouseButtonFlags moveWithMouse = MouseButtonFlags.LBUTTON | MouseButtonFlags.RBUTTON;
        var gamepad = input->GamepadInputs;
        return (input->CursorInputs.MouseButtonHeldFlags & moveWithMouse) == moveWithMouse ||
            gamepad.LeftStickLeft > 0.15f || gamepad.LeftStickRight > 0.15f ||
            gamepad.LeftStickDown > 0.15f || gamepad.LeftStickUp > 0.15f;
    }

    // A new provider may represent paths differently. Never stop a path we cannot match.
    internal static bool MatchesSuffix(IReadOnlyList<Vector3> submitted, IReadOnlyList<Vector3> remaining)
    {
        if (remaining.Count == 0 || remaining.Count > submitted.Count)
            return false;
        var consumed = submitted.Count - remaining.Count;
        for (var index = 0; index < remaining.Count; ++index)
            if (submitted[consumed + index] != remaining[index])
                return false;
        return true;
    }

    internal static List<Vector3> BoundRoute(Vector3 start, IReadOnlyList<Vector3> waypoints)
    {
        if (!Finite(start))
            return [];
        List<Vector3> route = [];
        var previous = start;
        var total = 0f;
        foreach (var point in waypoints)
        {
            if (!Finite(point) || MathF.Abs(point.Y - start.Y) > 3 || MathF.Abs(point.Y - previous.Y) > 1.5f)
                break;
            var length = Vector3.Distance(previous, point);
            if (!float.IsFinite(length))
                break;
            if (length < 0.05f)
                continue;
            var remaining = MaximumStepDistance - total;
            if (length > remaining)
            {
                if (remaining >= 0.25f)
                {
                    route.Add(Vector3.Lerp(previous, point, remaining / length));
                    total += remaining;
                }
                break;
            }
            route.Add(point);
            previous = point;
            total += length;
        }
        return total >= 0.6f ? route : [];
    }

    private static bool Finite(Vector3 point) => float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z);

    private void End(string reason, bool stopPath = true)
    {
        var current = attempt;
        attempt = null;
        if (current == null)
            return;
        try
        {
            if (!current.Pathfind.IsCompleted)
                current.Cancellation.Cancel();
            _ = current.Pathfind.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            var binding = current.Binding;
            if (binding.Driver is NavexNavigation navex)
                navex.Abandon(navigation.IsCurrent(binding) ? binding.Provider : null);
            else if (stopPath && current.Route is { } route && navigation.IsCurrent(binding) &&
                binding.Driver.Owns(binding.Provider, route))
                binding.Driver.Stop(binding.Provider, route);
            // Keep voluntary relocation separate from movement on the route this attempt just ran.
            if (current.Route != null && retry is { } last && client.TerritoryType == current.Territory &&
                objects.LocalPlayer is { } player && player.GameObjectId == current.PlayerId && Finite(player.Position))
                retry = last with { PlayerPosition = player.Position };
            navigation.Report($"{binding.Name} 已结束本次接近。{reason}。");
            log.Information("[视线靠近] {Provider} 已结束短距离尝试，{Reason}。", binding.Name, reason);
        }
        catch (Exception error) { Warn(error); }
        finally { current.Cancellation.Dispose(); }
    }

    private void Warn(Exception error)
    {
        var now = Environment.TickCount64;
        if (now < nextWarning)
            return;
        nextWarning = now + 10_000;
        log.Warning(error, "[视线靠近] 暂时无法协调导航。");
    }

    public void Dispose()
    {
        disposed = true;
        framework.Update -= Update;
        if (framework.IsInFrameworkUpdateThread || framework.IsFrameworkUnloading)
            End("工具箱已卸载");
        else
            _ = framework.RunOnFrameworkThread(() => End("工具箱已卸载"));
    }
}
