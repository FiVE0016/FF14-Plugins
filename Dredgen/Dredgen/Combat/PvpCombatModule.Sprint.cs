using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Skill = Lumina.Excel.Sheets.Action;
using static LocalToolkit.PvpAbilityPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpSprintWindow sprintWindow = new();
    private SprintChoice sprintChoice;
    private bool sprintMoving;
    private bool SprintEnabled => RotationEnabled && Mode == PvpControlMode.Automatic &&
        !pressed && !previewing && Preferences.Current.PvpAutoSprint &&
        !completed && InPvpFight && client.IsPvPExcludingDen && client.TerritoryType != PvpTargetPolicy.Den;

    // Once per normal decision tick, even if the animation lock is still up.
    // Never poll the object table while waiting for an action reply.
    private void ObserveSprint(IPlayerCharacter player, long now)
    {
        if (!SprintEnabled)
        {
            sprintMoving = false;
            sprintWindow.Clear();
            return;
        }
        var map = AgentMap.Instance();
        sprintMoving = map != null && map->IsPlayerMoving;
        sprintWindow.Sample(now, player.ClassJob.RowId, player.Position, sprintMoving);
        ReportSprint(now, false);
    }

    // Only reached after survival, support and all applicable combat choices.
    // A target in range is not sufficient evidence of an available attack.
    private bool TrySprint(ActionManager* manager, IPlayerCharacter player, long now, IPlayerCharacter? nearest = null)
    {
        if (!SprintEnabled || !sprintMoving || waitingForTurn) return false;
        if (sprintWindow.ManualCancel) return SprintWait(SprintBlock.Manual);
        if (AutoMount && diagnostics.Mount.ProtectOpening(now)) return SprintWait(SprintBlock.Mount);
        Span<uint> storage = stackalloc uint[64];
        var self = storage[..CopyStatuses(player, storage)];
        if (!CanSprint(true, self) || Incapacitated(self) || self.Contains(1345u))
        {
            sprintWindow.Reset();
            return SprintWait(SprintBlock.Status);
        }
        if (now < nextSupplement.GetValueOrDefault(Sprint)) return SprintWait(SprintBlock.Cooldown);
        var job = player.ClassJob.RowId;
        if (data.GetExcelSheet<Skill>().GetRowOrDefault(PvpTargetPolicy.BasicAttack(job)) is not
            { IsPvP: true } basic) return false;
        var target = Choose(player, basic, visibleTarget(), false, probe: true);
        var blocked = probeObstructed;
        var threat = nearest ?? target as IPlayerCharacter;
        var retreat = Preferences.Current.PvpRetreatSprint && threat != null && sprintWindow.AwayFrom(threat.Position);
        var gcd = GcdRemaining(manager);
        var reachable = target != null && !PvpMitigation.IsInvulnerable(storage[..CopyEnemyStatuses(target, storage)]);
        // Leave the opener free when running into its range. A stationary
        // opponent outside reach must never pin a player moving away.
        var edge = nearest == null ? float.PositiveInfinity : Edge(player, nearest);
        var nearReach = target == null && !blocked && nearest != null &&
            edge > basic.Range && edge <= basic.Range + 5 &&
            sprintWindow.Approaching(nearest.Position) && !HasActiveGuard(nearest) &&
            !PvpMitigation.IsInvulnerable(storage[..CopyEnemyStatuses(nearest, storage)]);
        var ready = reachable && gcd == 0 && SprintAttackReady(manager, job, basic, target!);
        sprintChoice = sprintWindow.Decide(now, blocked, reachable, nearReach, ready, gcd, retreat);
        if (sprintChoice == SprintChoice.Cooldown) return SprintWait(SprintBlock.Cooldown);
        if (sprintChoice == SprintChoice.Obstructed) return SprintWait(SprintBlock.Obstructed);
        if (sprintChoice is SprintChoice.AttackSoon or SprintChoice.BriefGap) return SprintWait(SprintBlock.Attack);
        return TrySupplement(manager, player, Sprint, now);
    }

    private bool SprintAttackReady(ActionManager* manager, uint job, Skill basic, IBattleChara target)
    {
        var id = AdjustJobAction(manager, job, basic.RowId);
        if (id == 0 || data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not { CanTargetHostile: true } row)
            return false;
        if (row.Cast100ms > 0 && ActionManager.MemberFunctionPointers.GetAdjustedCastTime != null &&
            ActionManager.GetAdjustedCastTime(ActionType.Action, id, true) > 0) return false;
        return manager->GetActionStatus(ActionType.Action, id, target.GameObjectId) is 0 or 565;
    }

    // Final check before the common native/BMR queue and ride gate.
    private bool SprintSafe(ActionManager* manager, IPlayerCharacter player)
    {
        var map = AgentMap.Instance();
        Span<uint> scratch = stackalloc uint[64];
        var statuses = scratch[..CopyStatuses(player, scratch)];
        return SprintEnabled && !sprintWindow.ManualCancel && !waitingForTurn &&
            map != null && CanSprint(map->IsPlayerMoving, statuses) &&
            !Incapacitated(statuses) && !statuses.Contains(1345u) &&
            !player.IsDead && player.CurrentHp > 0 && !player.IsCasting && !condition[ConditionFlag.Casting] &&
            ReadRide(manager, RiddenMount) == default && GcdRemaining(manager) == 0 &&
            !hasSoftTarget() && Environment.TickCount64 >= holdUntil &&
            !manager->ActionQueued && manager->AnimationLock <= 0 && manager->AreaTargetingActionId == 0;
    }
}
