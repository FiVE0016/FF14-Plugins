using System.Reflection;

namespace LocalToolkit;

internal sealed partial class BossPositionalGoal
{
    // Reborn runs an independent AI after PlanManager.Update. A preset is optional and
    // there is no Rotation.GetActiveModules IPC. Validate its actual live movement host.
    private sealed class RebornMovement
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        private readonly FieldInfo instance, config, behaviour, activeHints, destination, goalsEnabled, rsr, desired,
            planner, plan, followTarget, masterSlot;
        private readonly PropertyInfo preset, mode, suspended;
        private readonly object only, any, full;
        private readonly Func<object, object, bool> danger;
        private readonly MethodInfo find;
        private readonly Type positional, close;

        internal RebornMovement(Assembly assembly)
        {
            Type B(string name) => assembly.GetType("BossMod." + name, true)!;
            var ai = B("AI.AIManager");
            var settings = B("AI.AIConfig");
            var hints = B("AIHints");
            var navigation = B("AI.AIBehaviour");
            var manager = B("Autorotation.PlanManager");
            var execution = B("Autorotation.PlanExecution");
            find = execution.GetMethod("FindModule", [typeof(Type)])!;
            if (!PluginCompatibility.MatchesMethods(assembly, ai.GetMethod("Update")!, find,
                navigation.GetMethod("PlanNavigation", Private)!, navigation.GetMethod("PlanPositional", Private)!,
                navigation.GetMethod("WantedPositional", Private)!))
                throw new NotSupportedException("BMR 移动规划接口变化");
            instance = ai.GetField("Instance")!;
            config = ai.GetField("_config", BindingFlags.NonPublic | BindingFlags.Static)!;
            behaviour = ai.GetField("Beh")!;
            masterSlot = ai.GetField("MasterSlot")!;
            followTarget = settings.GetField("FollowTarget")!;
            activeHints = ai.GetField("_hints", Private)!;
            preset = ai.GetProperty("Preset")!;
            mode = settings.GetProperty("EffectiveMovementMode")!;
            only = Enum.Parse(mode.PropertyType, "PositionalOnly");
            full = Enum.Parse(mode.PropertyType, "Full");
            var shape = B("ShapeDistance");
            var point = B("WPos");
            var actor = B("Actor");
            danger = (Func<object, object, bool>)typeof(RebornMovement).GetMethod(nameof(MakeDangerCheck),
                BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(shape, point, actor)
                .Invoke(null, [hints.GetField("ForbiddenZones")!,
                    shape.GetMethod("WithinDistance", [point.MakeByRefType(), typeof(float)])!,
                    actor.GetProperty("Position")!.GetMethod!])!;
            desired = settings.GetField("DesiredPositional")!;
            any = Enum.Parse(desired.FieldType, "Any");
            rsr = hints.GetField("RSRDesiredPositional")!;
            destination = hints.GetField("_forcedDestination", Private)!;
            goalsEnabled = hints.GetField("GoalZonesEnabled")!;
            suspended = manager.GetProperty("PlanSuspended")!;
            planner = manager.GetField("Planner")!;
            plan = execution.GetField("Plan")!;
            positional = B("Autorotation.MiscAI.GoToPositional");
            close = B("Autorotation.MiscAI.StayCloseToTarget");
        }

        private delegate bool Within<TShape, TPoint>(TShape shape, in TPoint p, float distance);

        // Check only the local footprint. A distant hazard or permanent arena
        // boundary must not disable planning for the rest of the encounter.
        private static Func<object, object, bool> MakeDangerCheck<TShape, TPoint, TActor>(
            FieldInfo zones, MethodInfo within, MethodInfo position)
        {
            var contains = within.CreateDelegate<Within<TShape, TPoint>>();
            var getPosition = position.CreateDelegate<Func<TActor, TPoint>>();
            return (hints, actor) =>
            {
                if (zones.GetValue(hints) is not List<(TShape Shape, DateTime, ulong)> list) return true;
                if (list.Count == 0) return false;
                var point = getPosition((TActor)actor);
                foreach (var row in list)
                    if (row.Shape == null || contains(row.Shape, in point, .71f)) return true;
                return false;
            };
        }

        internal string? Block(object hints, object player, FieldInfo forbidMovement, bool meleePreference)
        {
            if (instance.GetValue(null) is not { } ai || behaviour.GetValue(ai) == null ||
                !ReferenceEquals(activeHints.GetValue(ai), hints) || config.GetValue(null) is not { } settings ||
                forbidMovement.GetValue(settings) is not false)
                return "BMR 自动移动未开启或已暂停。";
            if (goalsEnabled.GetValue(hints) is not true || destination.GetValue(hints) != null ||
                !Equals(rsr.GetValue(hints), any) || !Equals(desired.GetValue(settings), any))
                return "让出 BMR 已有的移动或身位安排。";
            if (!meleePreference && danger(hints, player)) return "已让出危险区附近的移动，优先由 BMR 避险。";
            return null;
        }

        internal bool FollowingSelf => instance.GetValue(null) is { } ai && masterSlot.GetValue(ai) is 0 &&
            followTarget.GetValue(config.GetValue(null)) is false && Equals(mode.GetValue(config.GetValue(null)), full);
        internal bool PositionalOnly => Equals(mode.GetValue(config.GetValue(null)), only);
        internal object? Preset => preset.GetValue(instance.GetValue(null));
        internal bool PlannedPosition(object manager) =>
            suspended.GetValue(manager) is false && planner.GetValue(manager) is { } active && plan.GetValue(active) != null &&
            (find.Invoke(active, [positional]) is int and >= 0 || find.Invoke(active, [close]) is int and >= 0);
    }
}
