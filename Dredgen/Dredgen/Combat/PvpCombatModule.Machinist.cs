using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Skill = Lumina.Excel.Sheets.Action;
using Mch = LocalToolkit.PvpMachinistPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long nextTurret, nextSpite;
    private int turrets, scatterShots, limitBreaks;

    private bool TryMachinistAnalysis(ActionManager* manager, Field f, ReadOnlySpan<uint> self)
    {
        if (f.Job != Mch.Job || f.Gcd < 1 || self.Contains(3158u) ||
            ActionManager.MemberFunctionPointers.GetCurrentCharges == null ||
            manager->GetActionStatus(ActionType.Action, Mch.Analysis, f.Player.GameObjectId) != 0) return false;
        var tool = AdjustJobAction(manager, f.Job, Mch.Drill);
        if (!Mch.AnalysisWindow(f.Gcd, tool, self) ||
            f.Now < retryFull.GetValueOrDefault(tool) || tool == rejectedAction && f.Now < retryRejected ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(tool) is not
                { IsPvP: true, CanTargetHostile: true, CooldownGroup: 2, AdditionalCooldownGroup: 58 } row ||
            f.AttackDistance > ProbeRange(row.Range)) return false;

        var advance = AutomaticOffense && Preferences.Current.PvpMachinistAdvance &&
            Preferences.Current.PvpMachinistAllAttacks;
        if (PvpToolAdvance.SaveAnalysis(tool, advance))
        {
            TraceAdvance(f.Now, "毒菌只有 12 米射程，快速推进时保留分析给后续工具");
            return false;
        }
        var charges = manager->GetCurrentCharges(Mch.Drill);
        var cd = charges == 0 && ActionManager.MemberFunctionPointers.GetRecastGroupDetail != null
            ? manager->GetRecastGroupDetail(row.CooldownGroup - 1) : null;
        if (!Mch.ToolReadyByGcd(charges, cd != null && cd->IsActive ? cd->Total : 0,
                cd != null ? cd->Elapsed : 0, f.Gcd)) return false;

        // Probe the actual transformed attack without turning, committing a
        // target or queueing a second action. The GCD is still running.
        var target = Choose(f.Player, row, f.Visible, true, probe: true, opening: true, fullAttack: true);
        if (target == null || !GuardAllowsAction(tool, target.GameObjectId)) return false;
        var edge = DirectedEdge(f.Player, target);
        if (!Mch.AnalysisTarget(edge, row.Range,
                manager->GetActionStatus(ActionType.Action, tool, target.GameObjectId, false, false))) return false;
        if (tool == Mch.Bio && !Mch.BioInReach(edge, RifleSpeed(f.Player, target, edge, f.Now), f.Gcd))
            return false;
        var before = submitted;
        if (!SendFull(manager, f, new(Mch.Analysis, f.Player.GameObjectId, 0, SupportOnly: true))) return false;
        if (!previewing && before != submitted)
            log.Information("[机工士] 已提交分析，预计下一段 {Tool}，工具剩余 {Charges} 层，公共冷却剩余 {Gcd:F2} 秒，目标距离 {Distance:F1} 米。实际出手时重新选敌。",
                row.Name.ExtractText(useSoftHyphen: false), charges, f.Gcd, edge);
        return true;
    }

    // The single-target opener has a 25y range. Check the actual 50y LB
    // independently, but still require a live Wrath preset for this enemy.
    private bool TryMachinistLimit(ActionManager* manager, IPlayerCharacter player, ulong visible,
        long now, out Plan plan)
    {
        plan = default;
        if (!Preferences.Current.PvpAutoLimit || now < nextSpite || LimitBreakController.Addresses.Instance.Value == 0)
            return false;
        var gauge = LimitBreakController.Instance();
        if (gauge == null || gauge->BarUnits == 0 || gauge->CurrentUnits < gauge->BarUnits ||
            manager->GetAdjustedActionId(Mch.Spite) != Mch.Spite) return false;
        var sheet = data.GetExcelSheet<Skill>();
        if (sheet.GetRowOrDefault(Mch.Spite) is not { } row || row.ActionCategory.RowId != 15 ||
            !IsHostile(row, Mch.Job, false) || row.AffectsPosition) return false;
        if (HoldOffensiveLimit(player, Mch.Spite, now)) return false;
        var enemy = Choose(player, row, visible, false, probe: true, finisher: true);
        if (enemy == null) return false;
        var readyEnemy = Choose(player, row, visible, true, finisher: true);
        if (readyEnemy == null || readyEnemy.GameObjectId != enemy.GameObjectId ||
            manager->GetActionStatus(ActionType.Action, Mch.Spite, enemy.GameObjectId) != 0) return false;
        plan = new(Mch.Spite, enemy.GameObjectId, enemy.GameObjectId);
        return true;
    }

    private double MachinistHp(IPlayerCharacter player, IBattleChara enemy, uint action)
    {
        Span<uint> self = stackalloc uint[64], other = stackalloc uint[64];
        var effects = other[..CopyEnemyStatuses(enemy, other)];
        if (ChitenDirect(effects)) return double.PositiveInfinity;
        var own = self[..CopyStatuses(player, self)];
        if (Preferences.Current.PvpBurstAfterGuard && InPvpFight && PvpGuardImpact.Reserve(action) &&
            !guardWatch.CanSpend(enemy.EntityId, Environment.TickCount64, GuardImpact(action), action, effects, own))
            return double.PositiveInfinity;
        if (PvpGuardPolicy.Skip(Preferences.Current.PvpAvoidGuarded, action, enemy.CurrentHp, enemy.MaxHp,
                enemy.ShieldPercentage, effects, own, client.TerritoryType))
            return double.PositiveInfinity;
        var taken = PvpMitigation.DamageTaken(action, effects, own);
        return PvpTargetPolicy.EffectiveHp(enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage, taken);
    }

    // Weave around the existing Wrath recommendation. A rejected ground action
    // cannot enter the manual ground cursor or continually block normal attacks.
    private bool TryMachinistWeave(ActionManager* manager, IPlayerCharacter player, Plan plan, ulong visible, long now)
    {
        if (!PvpAbilityPolicy.Weave(GcdRemaining(manager)) || plan.Action is Mch.Analysis or Mch.Wildfire ||
            objects.SearchById(plan.Enemy) is not IBattleChara { IsDead: false, IsTargetable: true } enemy)
            return false;
        if (player.StatusList.Any(x => x.StatusId == 3149) &&
            manager->GetAdjustedActionId(Mch.Wildfire) == Mch.Wildfire &&
            data.GetExcelSheet<Skill>().GetRowOrDefault(Mch.Wildfire) is { } wildfire &&
            IsHostile(wildfire, Mch.Job, true) &&
            Choose(player, wildfire, visible, true) is { } victim &&
            TrySupplement(manager, player, Mch.Wildfire, now, victim.GameObjectId)) return true;

        return TurretReady(manager, player, now) && TryPlaceTurret(manager, player, enemy, visible, now);
    }

    private bool TurretReady(ActionManager* manager, IPlayerCharacter player, long now)
    {
        if (now < nextTurret || now < nextTurretSearch || ActionManager.MemberFunctionPointers.UseActionLocation == null ||
            ActionManager.MemberFunctionPointers.GetExtraParamForSummonAction == null ||
            player.StatusList.Any(x => x.StatusId == 3155) ||
            manager->GetAdjustedActionId(Mch.Turret) != Mch.Turret ||
            manager->GetActionStatus(ActionType.Action, Mch.Turret) != 0 ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(Mch.Turret) is not { IsPvP: true, TargetArea: true,
                AffectsPosition: false, Range: 25, ClassJob.RowId: Mch.Job, ActionCategory.RowId: 4 }) return false;
        return true;
    }

    // The independent ground check only runs after a failed opening range
    // probe, never after an unresolved, paused or occupied Wrath button.
    private bool TryUnplannedTurret(ActionManager* manager, IPlayerCharacter player, ulong visible, long now)
    {
        if (!InPvpFight ||
            !Mch.TurretWindow(GcdRemaining(manager)) || !TurretReady(manager, player, now)) return false;
        nextTurretSearch = now + 300;
        var enemy = TurretCandidate(player, visible, now);
        if (enemy == null) return false;
        nextTurretSearch = now;
        return TryPlaceTurret(manager, player, enemy, visible, now);
    }

    private bool TryPlaceTurret(ActionManager* manager, IPlayerCharacter player, IBattleChara enemy, ulong visible, long now)
    {
        // TurretCandidate already ranked eligible actors. Require the winning
        // priority target to remain covered after ground projection.
        var requirePrimary = PvpTargetPolicy.Preferred(Preferences.Current.PvpPreferSelected, visible, enemy.GameObjectId) ||
            Preferences.Current.PvpPrioritizeElixir && DrinkingElixir(enemy);
        return TryTurretPoint(player, enemy, now, requirePrimary, out var point) &&
            SendTurret(manager, player, enemy, visible, now, point);
    }

    private bool SendTurret(ActionManager* manager, IPlayerCharacter player, IBattleChara enemy,
        ulong visible, long now, System.Numerics.Vector3 point)
    {
        if (!GuardAllowsAction(Mch.Turret, enemy.GameObjectId)) return false;
        if (!Driving || manager->ActionQueued || manager->AreaTargetingActionId != 0 ||
            visibleTarget() != visible || hasSoftTarget() || now < holdUntil) return true;
        if (ChitenGround(player, Mch.Turret, point, now)) return false;
        if (!TravelAllowsSubmission(manager, Mch.Turret)) return true;
        submitting = true;
        try
        {
            nextTick = now + 200;
            nextTurret = now + 3000;
            var extra = ActionManager.GetExtraParamForSummonAction(Mch.Turret);
            var before = manager->LastUsedActionSequence;
            if (!RecordAttempt(manager, Mch.Turret, now, before,
                SendRotationAction(manager, ActionType.Action, Mch.Turret, 0xE0000000UL, &point, extra),
                enemy.GameObjectId, ground: true))
            {
                state = "炮塔落点未被接受，继续普通循环。";
                return true;
            }
            lastCast = now;
            ++submitted;
            ++supplements;
            if (++turrets == 1) log.Information("[PvP] 首次自动提交象式浮空炮塔。");
            state = "自动循环中，已提交象式浮空炮塔。";
            return true;
        }
        finally { submitting = false; }
    }

    private bool TryMachinistWeapon(ActionManager* manager, IPlayerCharacter player, ulong visible,
        long now, Plan original, out Plan plan)
    {
        plan = default;
        if (GcdRemaining(manager) > 0 || original.Action is Mch.Analysis or Mch.Wildfire or Mch.FullMetal) return false;
        Span<uint> statuses = stackalloc uint[64];
        var self = statuses[..CopyStatuses(player, statuses)];
        var tool = Mch.Tool(self);
        var heat = self.Contains(3149u);
        if (TryScatter(manager, player, visible, now, self.Contains(2018u), out plan)) return true;
        if (waitingForTurn) return false;
        // A backup opener/tool must not displace a ready Wrath burst.
        var basic = original.Action is 0 or Mch.Basic or Mch.Blazing;
        if (!basic || heat) return false;
        Span<uint> ordered = stackalloc uint[] { Mch.FullMetal, tool };
        var sheet = data.GetExcelSheet<Skill>();
        foreach (var id in ordered)
        {
            if (id == 0 || id == original.Action || (id == rejectedAction && now < retryRejected) ||
                manager->GetAdjustedActionId(id) != id ||
                sheet.GetRowOrDefault(id) is not { } row || !IsHostile(row, Mch.Job, true)) continue;
            // Probe first: do not turn for an unavailable cooldown.
            var enemy = Choose(player, row, visible, false, probe: true);
            if (enemy == null || manager->GetActionStatus(ActionType.Action, id, enemy.GameObjectId) is not (0 or 565))
                continue;
            var chosen = Choose(player, row, visible, true);
            if (chosen == null || chosen.GameObjectId != enemy.GameObjectId ||
                manager->GetActionStatus(ActionType.Action, id, chosen.GameObjectId) != 0) continue;
            plan = new(id, chosen.GameObjectId, chosen.GameObjectId);
            return true;
        }
        return false;
    }

    private bool TryDetonate(ActionManager* manager, IPlayerCharacter player, long now)
    {
        if (manager->GetAdjustedActionId(Mch.Wildfire) != Mch.Detonate) return false;
        foreach (var status in player.StatusList)
            if (status.StatusId == 2018 && Mch.ShouldDetonate(status.RemainingTime))
            {
                var avoidGuarded = Preferences.Current.PvpAvoidGuarded || Preferences.Current.PvpBurstAfterGuard;
                var follow = AutomaticOffense && Preferences.Current.PvpMachinistFollow;
                var victim = avoidGuarded || follow ? MarkedVictim(player.EntityId, 1323) : 0;
                if (avoidGuarded && victim == 0) return false;
                if (follow)
                {
                    if (victim == 0 || objects.SearchById(victim) is not IBattleChara target ||
                        !OwnWildfire(player.EntityId, target, out var seconds, out var stacks)) return false;
                    if (!Mch.UsefulDetonation(stacks, seconds))
                    {
                        TraceWildfire(now, Mch.Detonate, "等待自然结算", seconds, stacks);
                        return false;
                    }
                    TraceWildfire(now, Mch.Detonate, "检查起爆条件", seconds, stacks);
                }
                return TrySupplement(manager, player, Mch.Detonate, now, contact: victim);
            }
        return false;
    }
}
