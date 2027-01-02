using System.Collections;
using System.Numerics;
using System.Reflection;

namespace LocalToolkit;

internal sealed partial class BossPositionalGoal
{
    private AreaMethods? area;

    // Bind separately so a change to area scoring cannot disable single-target positionals.
    private sealed class AreaMethods
    {
        internal readonly MethodInfo Single, Circle, Cone, Line, Combine;
        internal readonly FieldInfo Highest, Position, Radius;
        internal readonly Type Angle;
        internal readonly Delegate? Neutral;
        private static float Zero<T>(T point) => 0;

        internal AreaMethods(Assembly assembly)
        {
            Type B(string name) => assembly.GetType("BossMod." + name, true)!;
            var hints = B("AIHints");
            var actor = B("Actor");
            Angle = B("Angle");
            Highest = hints.GetField("HighestPotentialTargetPriority")!;
            Position = actor.GetField("PosRot")!;
            Radius = actor.GetField("HitboxRadius")!;
            Single = hints.GetMethod("GoalSingleTarget", [actor, actor, B("ActorState"), typeof(float), typeof(float)])!;
            Circle = hints.GetMethod("GoalAOECircle", [typeof(float)])!;
            Cone = hints.GetMethod("GoalAOECone", [actor, typeof(float), Angle])!;
            Line = hints.GetMethod("GoalAOERect", [actor, typeof(float), typeof(float), typeof(float)])!;
            Combine = hints.GetMethod("GoalCombined", [Single.ReturnType, Single.ReturnType, typeof(int)])!;
            // Reborn accepts a Func<WPos,float>. The original plugin uses a
            // GoalFn value type and keeps its existing, nonzero fallback.
            if (typeof(Delegate).IsAssignableFrom(Single.ReturnType))
                Neutral = typeof(AreaMethods).GetMethod(nameof(Zero), BindingFlags.Static | BindingFlags.NonPublic)!
                    .MakeGenericMethod(B("WPos")).CreateDelegate(Single.ReturnType);
            if (Highest?.FieldType != typeof(int) || Position?.FieldType != typeof(Vector4) || Radius?.FieldType != typeof(float) ||
                !PluginCompatibility.MatchesMethods(assembly, Single, Circle, Cone, Line, Combine))
                throw new NotSupportedException("BossMod 群攻评分接口变化");
        }

        internal bool TryBounds(object actor, out Vector2 center, out float radius)
        {
            var pos = (Vector4)Position.GetValue(actor)!;
            center = new(pos.X, pos.Z);
            radius = (float)Radius.GetValue(actor)!;
            return float.IsFinite(pos.X) && float.IsFinite(pos.Z) && float.IsFinite(radius) && radius >= 0;
        }
    }

    // Use the verified static overload with Any, never the actor-follow score.
    // BMR may read this callback on a worker after the actor has moved. Capture
    // the circle, not the live actor, and reuse it while its geometry is unchanged.
    private readonly Func<object, float, Delegate>? meleeCircle;
    private Delegate? lastCircle;
    private (Vector2 Center, float Radius) lastBounds;

    private static Func<object, float, Delegate> CreateMeleeCircle<TActor, TPoint, TAngle, TSide>(
        MethodInfo method, MethodInfo position) where TAngle : struct where TSide : struct, Enum
    {
        var any = Enum.Parse<TSide>("Any");
        var circle = method.CreateDelegate<Func<TPoint, TAngle, TSide, float, float, Func<TPoint, float>>>();
        var get = position.CreateDelegate<Func<TActor, TPoint>>();
        return (actor, radius) =>
        {
            var inside = circle(get((TActor)actor), default, any, radius, 0f);
            // Lower than BMR's 0.125 hazard cushion. The planner still controls
            // reachability, deadlines, forbidden cells and the entire route.
            return (Func<TPoint, float>)(p => .0625f * inside(p));
        };
    }

    internal string ApplyMeleeRange(object manager, ulong playerId, ulong targetId, bool duty, float distance,
        ulong selectedAlly) => Range(manager, playerId, targetId, duty, distance, true, selectedAlly);

    internal string ApplyRange(object manager, ulong playerId, ulong targetId, bool duty, float distance) =>
        Range(manager, playerId, targetId, duty, distance, false, 0);

    private string Range(object manager, ulong playerId, ulong targetId, bool duty, float distance,
        bool melee, ulong selectedAlly)
    {
        if (reborn == null || !(distance is > 0 and <= 30) || targetId is 0 or 0xE0000000)
            return "没有有效的射程目标。";
        if (melee && (distance > 3 || meleeCircle == null)) return "没有有效的近战范围。";
        if (MovementBlock(manager, playerId, duty, out var hints, out var player, out var destination, melee) is { } reason)
            return reason;
        if (!reborn.FollowingSelf) return "等待 BMR 完整移动跟随自己，关闭跟随目标。";
        if (!TargetAgrees(hints, player, targetId, true, selectedAlly) || HasOtherPositional(manager, duty))
            return "让出 BMR 已有的选敌与站位。";
        foreach (var enemy in binding.PotentialEnemies(hints, alternativesOnly: true))
        {
            if (enemy.Id != targetId || binding.InCombat.GetValue(enemy.Actor) is not true) continue;
            var methods = area ??= new(binding.Assembly);
            if (!methods.TryBounds(enemy.Actor, out var center, out var radius)) break;
            if (melee)
            {
                var bounds = (center, radius + distance);
                if (destination is not IList list || !float.IsFinite(bounds.Item2)) break;
                if (lastCircle != null && list.Contains(lastCircle)) return "本帧已提交近战偏好。";
                if (lastCircle == null || lastBounds != bounds)
                {
                    lastCircle = meleeCircle!(enemy.Actor, bounds.Item2);
                    lastBounds = bounds;
                }
                list.Add(lastCircle);
                return Submitted;
            }
            var actors = binding.Actors.GetValue(binding.World.GetValue(manager));
            var zone = methods.Single.Invoke(hints, [enemy.Actor, player, actors, distance, .5f]);
            add.Invoke(destination, [zone]);
            return Submitted;
        }
        return "等待 BMR 确认允许攻击该敌人。";
    }

    internal string ApplyArea(object manager, ulong playerId, ulong targetId, bool duty, int minimum,
        float singleRange, int castType, float radius, float halfWidthOrDegrees, Func<ulong, bool> eligible)
    {
        if (MovementBlock(manager, playerId, duty, out var hints, out var player, out var destination) is { } reason)
            return reason;
        if (reborn?.PositionalOnly == true) return "BMR 仅身位模式不进行群攻站位。";
        if (targetId is 0 or 0xE0000000 || minimum is < 2 or >= 50 || !(radius is > 0 and <= 30) ||
            !(singleRange is >= 0 and <= 30) || castType is not (2 or 3 or 4) ||
            castType == 3 && !(halfWidthOrDegrees is > 0 and <= 90) ||
            castType == 4 && !(halfWidthOrDegrees is > 0 and <= 10))
            return "无法确认群攻范围。";
        if (binding.ForcedTarget.GetValue(hints) is { } forced && !Equals(binding.InstanceId.GetValue(forced), targetId))
            return "等候 BossMod 与 WrathCombo 的目标一致。";
        if (binding.PotentialTargets is not { } potential || potential.List.GetValue(hints) is not IList enemies ||
            enemies.Count < minimum) return "可攻击敌人不足。";

        var methods = area ??= new(binding.Assembly);
        var highest = (int)methods.Highest.GetValue(hints)!;
        if (highest < 0) return "没有可用的优先目标。";
        object? primary = null;
        var count = 0;
        var lastRank = highest;
        var reach = castType == 4 ? MathF.Sqrt(radius * radius + halfWidthOrDegrees * halfWidthOrDegrees) : radius;
        // Native GoalAOE* scores the leading block of equal-priority actors, including hitboxes.
        // It does not filter forbidden targets. Never change the shared list to adjust its score.
        foreach (var row in enemies)
        {
            var rank = (int)potential.Priority.GetValue(row)!;
            if (rank > lastRank) return "等待 BossMod 更新目标优先级。";
            lastRank = rank;
            var actor = potential.Actor.GetValue(row);
            if (rank == highest)
            {
                if (!binding.IsValidEnemy(actor) || binding.InCombat.GetValue(actor) is not true ||
                    binding.InstanceId.GetValue(actor) is not ulong id || !eligible(id) ||
                    !methods.TryBounds(actor!, out _, out _)) return "等待双方确认可攻击的交战目标。";
                if (id == targetId) primary = actor;
                ++count;
            }
            else if (rank <= -3 && actor != null)
            {
                if (!methods.TryBounds(actor, out var avoid, out var avoidRadius)) return "禁打目标位置未知。";
                // Two intersecting hitboxes can share an AoE only within its diameter.
                for (var i = 0; i < count; ++i)
                {
                    var other = potential.Actor.GetValue(enemies[i])!;
                    if (!methods.TryBounds(other, out var center, out var hitbox) ||
                        Vector2.Distance(center, avoid) <= 2 * reach + hitbox + avoidRadius)
                        return "群攻可能波及未交战或禁打目标。";
                }
            }
        }
        if (primary == null || count < minimum) return "等待群攻目标进入同一优先级。";
        if (HasOtherPositional(manager, duty)) return "其他预设已安排站位。";
        var actors = binding.Actors.GetValue(binding.World.GetValue(manager));
        // Do not invent a fixed single-target distance if the next action
        // is unknown and no safe point reaches the AoE threshold.
        var fallback = singleRange == 0 ? methods.Neutral :
            methods.Single.Invoke(hints, [primary, player, actors, singleRange, 1f]);
        if (fallback == null) return "等待可用的单体技能。";
        var multi = castType switch
        {
            2 => methods.Circle.Invoke(hints, [radius]),
            3 => methods.Cone.Invoke(hints, [primary, radius, Activator.CreateInstance(methods.Angle,
                [halfWidthOrDegrees * (MathF.PI / 180)])]),
            _ => methods.Line.Invoke(hints, [primary, radius, halfWidthOrDegrees, 0f]),
        };
        var zone = methods.Combine.Invoke(null, [fallback, multi, minimum]);
        add.Invoke(destination, [zone]);
        return Submitted;
    }
}
