using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Binding = LocalToolkit.BossRotationTargetAdapter.Bindings;

namespace LocalToolkit;

// Run only between AIHintsBuilder.Update and the live rotation tick. Do not register a preset:
// even the "transient" strategy IPC would replace AutoDuty's strategy on the same track.
internal sealed partial class BossPositionalGoal
{
    private readonly Binding binding;
    private readonly FieldInfo goals, movement, interact, special, recommended, gaze, jump, knockbacks;
    private readonly FieldInfo forbidMovement;
    private readonly FieldInfo? modules, presetName, saved, temporary;
    private readonly FieldInfo? ai, enabled, presets, clearTarget;
    private readonly PropertyInfo omnidirectional, dummy;
    private readonly PropertyInfo? moduleType;
    private readonly PropertyInfo? disabled;
    private readonly RebornMovement? reborn;
    private readonly MethodInfo single, add;
    private readonly object rear, flank;

    internal BossPositionalGoal(Binding b)
    {
        binding = b;
        var assembly = b.Assembly;
        Type Type(string name) => assembly.GetType("BossMod." + name, true)!;
        var hints = Type("AIHints");
        var actor = Type("Actor");
        var side = Type("Positional");
        var manager = b.Update.DeclaringType!;
        var goal = b.Reborn ? typeof(Func<,>).MakeGenericType(Type("WPos"), typeof(float)) : assembly.GetType("BossMod.GoalFn") ??
            typeof(Func<,>).MakeGenericType(Type("WVec"), typeof(System.Numerics.Vector<float>));
        var config = Type("AI.AIConfig");
        FieldInfo Field(Type type, string name) => type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance) ?? throw new MissingFieldException(type.Name, name);
        goals = Field(hints, "GoalZones");
        single = hints.GetMethod("GoalSingleTarget", [actor, side, actor, Type("ActorState"), typeof(float), typeof(float)])!;
        var geometry = hints.GetMethod("GoalSingleTarget", [Type("WPos"), Type("Angle"), side, typeof(float), typeof(float)])!;
        add = goals.FieldType.GetMethod("Add", [goal])!;
        if (!BossProvider.IsBoss(assembly) || single.ReturnType != goal || add.ReturnType != typeof(void) ||
            !PluginCompatibility.MatchesMethods(assembly, b.Update, single, geometry, hints.GetMethod("Clear", System.Type.EmptyTypes)!) ||
            (b.Reborn ? goals.FieldType != typeof(List<>).MakeGenericType(goal) : !PluginCompatibility.MatchesMethods(assembly, add)))
            throw new NotSupportedException("BossMod 站位接口变化");
        rear = Enum.Parse(side, "Rear");
        flank = Enum.Parse(side, "Flank");
        movement = Field(hints, b.Reborn ? "_forcedMovement" : "ForcedMovement");
        interact = Field(hints, "InteractWithTarget");
        special = Field(hints, "ImminentSpecialMode");
        recommended = Field(hints, "RecommendedPositional");
        gaze = Field(hints, "ForbiddenDirections");
        jump = Field(hints, "WantJump");
        knockbacks = Field(actor, "PendingKnockbacks");
        omnidirectional = actor.GetProperty("Omnidirectional")!;
        dummy = actor.GetProperty("IsStrikingDummy")!;
        forbidMovement = Field(config, "ForbidMovement");
        if (b.Reborn)
        {
            reborn = new(assembly);
            meleeCircle = (Func<object, float, Delegate>)typeof(BossPositionalGoal)
                .GetMethod(nameof(CreateMeleeCircle), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(actor, Type("WPos"), Type("Angle"), side)
                .Invoke(null, [geometry, actor.GetProperty("Position")!.GetMethod!])!;
        }
        else
        {
            clearTarget = Field(hints, "WantClearTarget");
            disabled = manager.GetProperty("IsForceDisabled")!;
            ai = Field(manager, "_aiConfig");
            enabled = Field(config, "Enabled");
            presets = Field(manager, "Presets");
        }
        if (reborn?.UsesModules == true) return;
        var preset = Type("Autorotation.Preset");
        var settings = Type("Autorotation.Preset+ModuleSettings");
        modules = Field(preset, "Modules");
        presetName = Field(preset, "Name");
        moduleType = settings.GetProperty("Type")!;
        saved = Field(settings, "SerializedSettings");
        temporary = Field(settings, "TransientSettings");
    }

    private bool HasOtherPositional(object manager, bool duty)
    {
        if (reborn != null)
            return reborn.PlannedPosition(manager) || (reborn.Preset is { } current && HasPosition(current));
        foreach (var preset in (IEnumerable)presets!.GetValue(manager)!)
            if (HasPosition(preset)) return true;
        return false;

        bool HasPosition(object preset)
        {
            foreach (var m in (IEnumerable)modules!.GetValue(preset)!)
            {
                var name = (moduleType!.GetValue(m) as Type)?.FullName;
                if (name != "BossMod.Autorotation.MiscAI.GoToPositional" &&
                    (reborn == null || name != "BossMod.Autorotation.MiscAI.StayCloseToTarget")) continue;
                // BMR's shipped Movement Only preset uses both empty tracks. The default
                // positional is Any and the default distance is a low-weight range preference.
                if ((reborn == null && (!duty || presetName!.GetValue(preset) is not "AutoDuty Passive")) ||
                    saved!.GetValue(m) is not ICollection { Count: 0 } || temporary!.GetValue(m) is not ICollection { Count: 0 })
                    return true;
            }
            return false;
        }
    }

    internal string SoloStatus { get; private set; } = "";

    // Only use a virtual target for positioning. Reject ambiguous or conflicting AI hints,
    // including a pending target-clear request. This does not change the game's target.
    internal ulong SoloCandidate(object manager)
    {
        var hints = binding.Hints.GetValue(manager);
        var player = binding.Player.GetValue(manager);
        SoloStatus = "BossMod 正在同步或要求清空目标。";
        if (hints == null || player == null || clearTarget?.GetValue(hints) is true) return 0;
        ulong sole = 0;
        foreach (var id in binding.PotentialTargetIds(hints, alternativesOnly: true))
        {
            if (sole != 0)
            {
                SoloStatus = "BossMod 有多个可攻击候选，暂停单敌跟随。";
                return 0;
            }
            sole = id;
        }
        SoloStatus = sole == 0 ? "BossMod 暂无可攻击候选。" : "等待 BossMod 与唯一敌人的目标一致。";
        if (sole == 0 || !TargetAgrees(hints, player, sole, true)) return 0;
        SoloStatus = "等待唯一敌人稳定。";
        return sole;
    }

    private bool TargetAgrees(object hints, object player, ulong expected, bool allowUnselected, ulong selectedAlly = 0)
    {
        if (binding.ForcedTarget.GetValue(hints) is { } forced)
            return Equals(binding.InstanceId.GetValue(forced), expected);
        return binding.TargetId.GetValue(player) is ulong id &&
            (id == expected || (selectedAlly != 0 && id == selectedAlly) || (allowUnselected && id is 0 or 0xE0000000));
    }

    private string? MovementBlock(object manager, ulong playerId, bool duty, out object hints, out object player,
        out object destination, bool meleePreference = false)
    {
        hints = player = destination = null!;
        hints = binding.Hints.GetValue(manager)!;
        player = binding.Player.GetValue(manager)!;
        if (hints == null || player == null || !Equals(binding.InstanceId.GetValue(player), playerId) || binding.InCombat.GetValue(player) is not true)
            return "等待 BossMod 同步战斗状态。";
        if (reborn != null)
        {
            if (reborn.Block(hints, player, forbidMovement, meleePreference) is { } reason) return reason;
        }
        else
        {
            var config = ai!.GetValue(manager);
            if (disabled!.GetValue(manager) is not false || forbidMovement.GetValue(config) is not false ||
                (!duty && enabled!.GetValue(config) is not true))
                return "BossMod 自动移动未开启或已暂停。";
        }
        if (goals.GetValue(hints) is not ICollection current || (!meleePreference && current.Count != 0) ||
            movement.GetValue(hints) != null || interact.GetValue(hints) != null ||
            jump.GetValue(hints) is not false || clearTarget?.GetValue(hints) is true ||
            gaze.GetValue(hints) is not ICollection { Count: 0 } || knockbacks.GetValue(player) is not ICollection { Count: 0 } ||
            special.GetValue(hints) is not ITuple mode || Convert.ToInt32(mode[0]) != 0 ||
            recommended.GetValue(hints) is not ITuple prior || prior[0] != null)
            return "让出 BossMod 已有的移动或机制安排。";
        destination = current;
        return null;
    }

    internal string Apply(object manager, ulong playerId, ulong targetId, MeleeSide side, float cushion, bool duty,
        bool allowUnselected) =>
        ApplyDirectional(manager, playerId, targetId, side, cushion, duty, allowUnselected, 3f, false);

    // Probe the same frame before the planner fills its goal list. This must
    // never add a goal or replace the native positional recommendation.
    internal bool CanPrepareDirectional(object manager, ulong playerId, ulong targetId, bool duty,
        bool allowUnselected, bool confirmedTarget) =>
        DirectionalBlock(manager, playerId, targetId, duty, allowUnselected, confirmedTarget,
            out _, out _, out _, out _) == null &&
        (reborn == null || reborn.PositionalOnly || reborn.FollowingSelf);

    private string? DirectionalBlock(object manager, ulong playerId, ulong targetId, bool duty,
        bool allowUnselected, bool confirmedTarget, out object hints, out object player,
        out object destination, out object? target)
    {
        target = null;
        if (MovementBlock(manager, playerId, duty, out hints, out player, out destination) is { } reason)
            return reason;
        if (!TargetAgrees(hints, player, targetId, allowUnselected) || binding.PotentialTargets is not { } potential ||
            potential.List.GetValue(hints) is not IEnumerable enemies) return "等待 BossMod 和 WrathCombo 目标一致。";
        foreach (var enemy in enemies)
        {
            if (potential.Priority.GetValue(enemy) is not (int and >= 0) ||
                potential.Actor.GetValue(enemy) is not { } actor || !binding.IsValidEnemy(actor)) continue;
            if (!Equals(binding.InstanceId.GetValue(actor), targetId))
            {
                if (confirmedTarget && reborn != null) continue;
                return "存在其他可选敌人，等待单一目标。";
            }
            if (confirmedTarget && binding.InCombat.GetValue(actor) is not true) return "目标未在交战。";
            target = actor;
        }
        if (target == null || omnidirectional.GetValue(target) is not false)
            return "目标不可用或不需要身位。";
        if (Equals(binding.TargetId.GetValue(target), playerId) && dummy.GetValue(target) is not true)
            return "目标正在攻击你。";
        if (HasOtherPositional(manager, duty))
            return "其他预设已安排身位。";
        if (reborn?.PositionalOnly == true && !Equals(binding.TargetId.GetValue(player), targetId))
            return "BMR 仅身位模式需要选中敌人。";
        return null;
    }

    internal string ApplyDirectional(object manager, ulong playerId, ulong targetId, MeleeSide side, float cushion,
        bool duty, bool allowUnselected, float reach, bool confirmedTarget)
    {
        if (!(reach is > 0 and <= 30)) return "无法确认身位技能射程。";
        if (DirectionalBlock(manager, playerId, targetId, duty, allowUnselected, confirmedTarget,
                out var hints, out var player, out var destination, out var target) is { } reason)
            return reason;
        var positional = side == MeleeSide.Rear ? rear : flank;
        if (reborn?.PositionalOnly == true)
        {
            // In PositionalOnly the native planner ignores GoalZones and reads this per-frame hint.
            recommended.SetValue(hints, Activator.CreateInstance(recommended.FieldType, [target, positional, true, false]));
            return Submitted;
        }
        var actors = binding.Actors.GetValue(binding.World.GetValue(manager));
        // Avoid an impossible side/rear margin on a small hitbox.
        if (confirmedTarget && reborn != null)
            cushion = Math.Min(cushion, reach * .5f);
        var zone = single.Invoke(hints, [target, positional, player, actors, reach, cushion]);
        add.Invoke(destination, [zone]);
        return Submitted;
    }

    internal const string Submitted = "已向 BossMod 提交本帧的站位偏好。";
}
