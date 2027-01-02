using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skill = Lumina.Excel.Sheets.Action;
using Full = LocalToolkit.PvpFullRotation;
using AttackPass = LocalToolkit.PvpTargetPolicy.AttackPass;
using War = LocalToolkit.PvpWarriorPolicy;
using Mch = LocalToolkit.PvpMachinistPolicy;
using Smn = LocalToolkit.PvpSummonerPolicy;
using Ast = LocalToolkit.PvpAstrologianPolicy;
using Blm = LocalToolkit.PvpBlackMagePolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private bool AllSkills => Driving && !completed && (InPvpFight ||
        client.TerritoryType == PvpTargetPolicy.Den && Preferences.Current.PvpPractice && !scene.Duel.BlocksPractice);
    private uint fullJob;
    private long nextMove, nextSupport, fullReadyAt, lastBasicInput, lastReserve;
    private readonly Dictionary<uint, long> retryFull = new();

    private void ResetFullRotation()
    {
        retryFull.Clear();
        blackMageSubmitted.Clear();
        ResetBlackMageTactics();
        meleeRetreat.Reset();
        monkResumed = default;
        fourthUntil = nextViperLog = nextRetreatLog = 0;
        dancerLimitAt = 0;
        fullJob = 0;
        nextMove = nextSupport = fullReadyAt = lastBasicInput = lastReserve = 0;
    }

    private bool InPvpSight(IBattleChara target)
    {
        if (objects.LocalPlayer is not { Address: not 0 } player || target.Address == 0) return false;
        var basic = PvpTargetPolicy.BasicAttack(player.ClassJob.RowId);
        if (basic == 0) return false;
        var native = ActionManager.GetActionInRangeOrLoS(basic, (GameObject*)player.Address, (GameObject*)target.Address);
        if (native is 0 or 562) return native == 0;
        // A ranged skill may be available outside a melee opener's reach.
        // Ground placement still requires an actual floor and clear ray.
        return BGCollisionModule.MemberFunctionPointers.RaycastMaterialFilter == null ||
            GroundLineClear(player.Position, target.Position);
    }

    private static float Edge(IBattleChara a, IBattleChara b) =>
        Math.Max(0, Vector3.Distance(a.Position, b.Position) - a.HitboxRadius - b.HitboxRadius);

    // An enemy visible only in the expanded search band must not suppress a
    // valid execution or travel action unless the opener can actually reach it.
    private bool InBasicReach(IPlayerCharacter player, IPlayerCharacter enemy, Skill basic, float edge)
    {
        if (AutomaticOffense)
            return DirectedEdge(player, enemy) <= ProbeRange(basic.Range) &&
                CheckDirected(player, enemy, basic).Result == PvpAttackRange.Result.Reachable;
        return edge <= RotationRange(basic.Range) && (edge <= basic.Range ||
            ActionManager.GetActionInRangeOrLoS(basic.RowId, (GameObject*)player.Address, (GameObject*)enemy.Address) == 0);
    }

    private static int Health(IBattleChara a) => a.CurrentHp == 0 || a.MaxHp == 0 ? 0 :
        (int)Math.Clamp(a.CurrentHp * 100UL / a.MaxHp, 1UL, 100UL);

    private readonly record struct Field(IPlayerCharacter Player, ulong Visible, long Now, bool Combat,
        uint Job, uint ZoneUse, uint Role, float Gcd, int Hp, IPlayerCharacter? Nearest, float Distance,
        int Enemies, int Hurt, bool FullGauge, uint LowHp, IPlayerCharacter? OpenTarget, Ast.Group Group,
        IPlayerCharacter? SelectedEnemy, IPlayerCharacter? SelectedAlly, bool Focused,
        IPlayerCharacter? ElixirEnemy = null, IPlayerCharacter? SearchTarget = null, float SearchDistance = float.PositiveInfinity,
        IPlayerCharacter? SearchOpen = null, IPlayerCharacter? Pursuit = null)
    {
        internal IPlayerCharacter? AttackTarget => SearchTarget ?? Nearest;
        internal IPlayerCharacter? AttackOpenTarget => SearchOpen ?? OpenTarget;
        internal float AttackDistance => SearchTarget != null ? SearchDistance : Distance;
    }

    private Field ScanField(ActionManager* manager, IPlayerCharacter player, ulong visible, long now, bool combat, bool pursue = false)
    {
        var job = player.ClassJob.RowId;
        var basic = PvpTargetPolicy.BasicAttack(job);
        var use = data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()
            .GetRowOrDefault(client.TerritoryType)?.TerritoryIntendedUse.RowId ?? 0;
        var role = !InDuel && use is 18 or 39 && Preferences.Current.PvpAutoRole
            ? manager->GetAdjustedActionId(PvpAbilityPolicy.RoleSlot) : 0;
        var count = 0;
        var enemies20 = 0;
        var lowHp = uint.MaxValue;
        float closest = float.PositiveInfinity;
        // A guarding opponent still counts for danger, support, Guard breaks and movement.
        // Keep a second contact for offensive circles and ground placement.
        var avoidGuarded = Preferences.Current.PvpAvoidGuarded;
        var openDistance = float.PositiveInfinity;
        IPlayerCharacter? nearest = null, openTarget = null, selectedEnemy = null;
        var prefer = Preferences.Current.PvpPreferSelected;
        var prioritizeElixir = Preferences.Current.PvpPrioritizeElixir;
        IPlayerCharacter? elixirEnemy = null;
        var elixirDistance = float.PositiveInfinity;
        IPlayerCharacter? pursuit = null;
        var pursuitClear = false;
        var pursuitDistance = float.PositiveInfinity;
        // Keep the full defensive picture even with a negative preference.
        var scanRange = Math.Max(50, RotationRange(50));
        var executeRange = ProbeRange(40);
        var gcd = GcdRemaining(manager);
        var directed = AutomaticOffense;
        var searchDistance = float.PositiveInfinity;
        var searchOpenDistance = float.PositiveInfinity;
        IPlayerCharacter? searchTarget = null, searchOpen = null;
        var scanMage = job == Blm.Job && gcd == 0 && BeginBlackMageScan(player, now);
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { IsDead: false, IsTargetable: true, CurrentHp: > 0, Address: not 0 } enemy ||
                enemy.GameObjectId is 0 or 0xE0000000 || enemy.GameObjectId == player.GameObjectId ||
                !IsDuelOpponent(enemy.EntityId)) continue;
            var edge = Edge(player, enemy);
            var search = directed ? PvpAttackRange.SearchEdge(enemy.Position - player.Position,
                player.HitboxRadius + enemy.HitboxRadius, true) : edge;
            if (!(search <= scanRange) || !float.IsFinite(edge) ||
                !ActionManager.CanUseActionOnTarget(basic, (GameObject*)enemy.Address)) continue;
            // A melee opener cannot establish sight or range for a different
            // ranged attack. Keep a coarse contact for actual-skill selection.
            if (directed && search < searchDistance) (searchTarget, searchDistance) = (enemy, search);
            if (scanMage && search <= 30) BlackMageContact(player, enemy, search, now);
            if (edge <= 15) ++count;
            if (job == Ast.Job && Vector3.Distance(player.Position, enemy.Position) <= 20 + enemy.HitboxRadius)
                ++enemies20;
            if (search <= executeRange) lowHp = Math.Min(lowHp, enemy.CurrentHp);
            var selected = PvpTargetPolicy.Preferred(prefer, visible, enemy.GameObjectId);
            var drinking = prioritizeElixir && search <= executeRange && (pursue || search < elixirDistance) && DrinkingElixir(enemy);
            if (!selected && !drinking && edge >= openDistance && (!directed || search >= searchOpenDistance)) continue;
            var guarded = avoidGuarded && HasActiveGuard(enemy);
            if (!selected && guarded && edge >= closest) continue;
            var clear = InPvpSight(enemy);
            if (pursue && drinking && !guarded &&
                PvpTargetPolicy.PreferDrinker(enemy.GameObjectId, edge, clear, prefer ? visible : 0, pursuitId,
                    pursuit?.GameObjectId ?? 0, pursuitDistance, pursuitClear) && PursuitVulnerable(enemy))
                (pursuit, pursuitDistance, pursuitClear) = (enemy, edge, clear);
            if (!clear) continue;
            if (directed && !guarded && search < searchOpenDistance) (searchOpen, searchOpenDistance) = (enemy, search);
            if (drinking && !guarded && search < elixirDistance) (elixirEnemy, elixirDistance) = (enemy, search);
            if (selected) selectedEnemy = enemy;
            if (edge > scanRange) continue;
            if (edge < closest) (nearest, closest) = (enemy, edge);
            if (!guarded && edge < openDistance) (openTarget, openDistance) = (enemy, edge);
        }
        var gauge = !Preferences.Current.PvpAutoLimit || LimitBreakController.Addresses.Instance.Value == 0
            ? null : LimitBreakController.Instance();
        var group = job == Ast.Job ? AstGroup(player, enemies20) : default;
        return new(player, visible, now, combat, job, use, role, gcd, Health(player),
            nearest, closest, count, job == Ast.Job ? group.Hurt15 : HurtParty(player, 25),
            gauge != null && gauge->BarUnits > 0 && gauge->CurrentUnits == gauge->BarUnits, lowHp, openTarget, group,
            selectedEnemy, selectedEnemy == null ? SelectedAlly(player, visible) : null,
            PvpRecoveryPolicy.Assess(combat && Preferences.Current.PvpSmartRecovery, now, Awareness,
                burst.Threatened) == PvpPressure.Focused, elixirEnemy, searchTarget, searchDistance, searchOpen, pursuit);
    }

    // Independent of the virtual button and of which Wrath presets are enabled.
    // Try actual actions on this job only. One use consumes the entire tick.
    private void FullRotation(ActionManager* manager, IPlayerCharacter player, ulong visible, long now, bool combat, Field? observed = null)
    {
        var job = player.ClassJob.RowId;
        if (Full.Buttons(job).IsEmpty || PvpTargetPolicy.BasicAttack(job) == 0)
        {
            state = "等待切换到有对战技能的职业。";
            return;
        }
        if (fullJob != job)
        {
            ResetFullRotation();
            fullJob = job;
        }
        var f = observed ?? ScanField(manager, player, visible, now, combat);
        if (f.Distance <= 25) fullReadyAt = now;
        Span<uint> storage = stackalloc uint[64];
        var self = storage[..CopyStatuses(player, storage)];
        if (job == PvpViperPolicy.Job && !self.Contains(4094u) && !previewing) fourthUntil = 0;
        if (PvpAbilityPolicy.Incapacitated(self)) { state = "受控中，等待恢复行动。"; return; }
        var cfg = Preferences.Current;
        if (combat && job == Smn.Job && TrySummonerGround(manager, player, visible, now)) return;
        if (combat && f.FullGauge && job == War.Job &&
            TryWarriorLimit(manager, player, visible, now, out var scream) && SendFull(manager, f, scream)) return;
        if (job == Mch.Job && cfg.PvpMachinistAllAttacks && f.FullGauge &&
            TryMachinistLimit(manager, player, visible, now, out var spite) && SendFull(manager, f, spite)) return;
        if (waitingForTurn) return;
        var support = PvpHealerSupport.Actions(job);
        var aid = job == Ast.Job ? SelectSupport(manager, f, self, support) : default;
        if (aid.Action != 0 && Ast.BeforeLimit(aid.Priority) && SendSupport(manager, f, aid)) return;
        if (job == Blm.Job)
        {
            PrepareBlackMage(manager, f, self);
            if (combat && BlackMageBeforeLimit(manager, f, self)) return;
        }
        if ((combat || job == Ast.Job && self.Contains(4332u) || ViperEnabled(job) && self.Contains(4094u) ||
             cfg.PvpSmartLimit && f.FullGauge && HasBurstTarget(f, true)) &&
            TryLimits(manager, f, self)) return;
        if (job == 34 && AutomaticOffense && TrySamuraiResponse(manager, f, self)) return;
        // Preserve defensive limits, transformations and expiring finishers.
        if (f.Focused && f.Gcd == 0 && f.Nearest != null)
        {
            var button = PvpRecoveryPolicy.RecoveryButton(job, f.Hp, self);
            if (button != 0)
            {
                var id = AdjustJobAction(manager, job, button);
                if (PvpRecoveryPolicy.RecoveryAction(button, id) &&
                    (TryOffensiveButton(manager, f, self, id) || waitingForTurn)) return;
            }
        }
        if (job == Ast.Job)
        {
            if (aid.Action != 0 && !Ast.BeforeLimit(aid.Priority) && SendSupport(manager, f, aid)) return;
        }
        else
        {
            // Keep each other job's original order. A failed final check on one
            // button must still let the next support action compete this tick.
            for (var i = 0; i < support.Length; ++i)
            {
                aid = SelectSupport(manager, f, self, support.Slice(i, 1));
                if (aid.Action != 0 && SendSupport(manager, f, aid)) return;
            }
        }
        if (f.AttackTarget != null)
        {
            Span<uint> buttons = stackalloc uint[17];
            var actions = buttons[..JobActions(manager, f, self, buttons)];
            if (job == 20 && AutomaticOffense && TryMonkFollow(manager, f, self, actions)) return;
            // ScanField stores a selection only when preference is enabled.
            // If no eligible action reaches it, continue to drinkers this tick.
            foreach (var pass in PvpTargetPolicy.DirectPasses(f.SelectedEnemy != null, f.ElixirEnemy != null))
            {
                if (TryJobButtons(manager, f, self, actions, pass)) return;
                if (f.Role is 43251 or 43257 &&
                    (TryOffensiveButton(manager, f, self, f.Role, pass: pass) || waitingForTurn)) return;
            }
            if (cfg.PvpExecute && TryExecute(manager, f, self, buttons, actions.Length)) return;
            if (waitingForTurn) return;
            if (job == Mch.Job && cfg.PvpMachinistAllAttacks && combat &&
                (TryDetonate(manager, player, now) || TryWildfireFollow(manager, f, self, actions) ||
                 TryUnplannedTurret(manager, player, visible, now))) return;
            if (job == Mch.Job && cfg.PvpMachinistAllAttacks && combat && TryToolAdvance(manager, f, self)) return;
            if (TryRole(manager, f, self)) return;
            if (TryJobButtons(manager, f, self, actions)) return;
            if (!waitingForTurn && TryOpeningStrike(manager, f, self)) return;
            if (waitingForTurn)
            {
                diagnostics.Wait(RotationCheck.Turn);
                state = "正在转向并复查范围。";
                return;
            }
        }
        var basic = data.GetExcelSheet<Skill>().GetRow(PvpTargetPolicy.BasicAttack(job));
        var attackRange = RotationRange(basic.Range);
        var close = f.Nearest != null && InBasicReach(player, f.Nearest, basic, f.Distance);
        // A guard or an unavailable opener can still leave room to run.
        // Only fall through here if no earlier action consumed this tick.
        var monkGap = job == 20 && AutomaticOffense && close && f.OpenTarget != null &&
            f.OpenTarget.GameObjectId != f.Nearest?.GameObjectId && !InBasicReach(player, f.OpenTarget, basic, Edge(player, f.OpenTarget));
        if ((!close || job is 25 or 40 || monkGap) && TryApproach(manager, f, basic, self)) return;
        if (!close && TryNeutralResource(manager, f, self)) return;
        if (RotationEnabled && !close && TryPvpMount(manager, player, now)) return;
        if (RotationEnabled && !close && combat && TrySpeedStar(manager, player, false, now)) return;
        if (TrySprint(manager, player, now, f.Nearest)) return;
        if (close && f.OpenTarget == null && cfg.PvpAvoidGuarded)
        {
            diagnostics.Wait(RotationCheck.Immune);
            state = "敌人正在防御，等待破防、可斩杀技能或其他目标。";
            return;
        }
        diagnostics.Wait(close ? f.Gcd > 0 ? RotationCheck.Gcd : RotationCheck.Skill :
            f.Nearest == null ? f.Enemies > 0 ? RotationCheck.Obstructed : RotationCheck.NoEnemy : RotationCheck.Distant);
        state = close ? f.Gcd > 0 ? "全职业循环中，等待公共冷却或可用能力技。" : "全职业循环中，复查技能和目标状态。" :
            f.Nearest == null ? "等待射程及视线内的敌人。" :
            f.Distance <= attackRange ? $"最近敌人约 {f.Distance:F1} 米，已进入搜索范围，基础攻击尚不可用。" :
            $"最近敌人约 {f.Distance:F1} 米，等待可用的接敌技能。";
    }

    private bool SendFull(ActionManager* manager, Field f, Plan plan)
    {
        if (f.Now < retryFull.GetValueOrDefault(plan.Action) ||
            plan.Action == rejectedAction && f.Now < retryRejected ||
            !ReadyToSubmit(manager, plan) || !CanSendFull(manager, f)) return false;
        if (HoldOffensiveLimit(f.Player, plan.Action, f.Now, plan.Enemy != 0 && !plan.SupportOnly)) return false;
        if (plan.Action == 29537 && AutomaticOffense && !SamuraiLimitStillValid(f, plan.Target)) return false;
        // A local veto should leave other targets/skills available this tick.
        if (data.GetExcelSheet<Skill>().GetRowOrDefault(plan.Action) is not { IsPvP: true } real ||
            !PrepareAttack(real, plan.Enemy == plan.Target ? plan.Enemy : 0, f.Now, out var aim)) return false;
        if (plan.Action == 29516 && HoldNinjaChain(f.Player, plan.Action)) return false;
        if (plan.Enemy != 0)
        {
            fullReadyAt = f.Now;
            diagnostics.Recommend(f.Now, plan.Action, plan.Enemy);
        }
        blockedAction = blockedCode = 0;
        return SubmitPlan(manager, plan, f.Visible, f.Now, aim);
    }

    private bool CanSendFull(ActionManager* manager, Field f) => AllSkills && InPvp() &&
        !f.Player.IsDead && f.Player.CurrentHp > 0 && !f.Player.IsCasting && f.Player.ClassJob.RowId == f.Job &&
        !hasSoftTarget() && visibleTarget() == f.Visible && f.Now >= holdUntil &&
        manager->AnimationLock <= 0 && !manager->ActionQueued && manager->AreaTargetingActionId == 0;

    private bool CanTry(ActionManager* manager, Field f, Skill row)
    {
        if (!row.IsPvP || row.RowId is 0 or >= PvpTargetPolicy.SingleTarget ||
            f.Job == PvpSagePolicy.Job && !SageAllowed(row.RowId) ||
            !AllowsOffensiveDash(row.RowId) ||
            row.ActionCategory.RowId is not (2 or 3 or 4 or 15) ||
            (row.IsRoleAction ? row.RowId != f.Role || !MatchesRole(row.ClassJobCategory.Value, f.Job) :
                row.ClassJob.RowId != f.Job) ||
            f.Now < retryFull.GetValueOrDefault(row.RowId) ||
            (row.RowId == rejectedAction && f.Now < retryRejected) ||
            (row.AffectsPosition || Full.Retreat(row.RowId)) && f.Now < nextMove ||
            (row.CooldownGroup == 58 || row.AdditionalCooldownGroup == 58) && f.Gcd > 0 ||
            PvpAllLimits.IsLimit(row.RowId) && !f.FullGauge) return false;
        if (row.RowId == PvpWhiteMagePolicy.Miracle && !Preferences.Current.PvpWhiteMageMiracle) return false;
        if (row.Cast100ms > 0 && UseCastSafety && OffensiveCast(row)) return CastReady(row, f.Now);
        if (PvpWhiteMagePolicy.HardCast(row.RowId)) return WhiteMageCastReady(row.RowId, f.Now);
        if (row.Cast100ms <= 0 || row.RowId is Mch.Basic or 29391 ||
            (f.Job == PvpSagePolicy.Job && row.RowId is PvpSagePolicy.Dosis or PvpSagePolicy.Pneuma
                ? SageStationary(f.Now) : SummonerStationary())) return true;
        var instant = ActionManager.MemberFunctionPointers.GetAdjustedCastTime != null &&
            ActionManager.GetAdjustedCastTime(ActionType.Action, row.RowId, true) == 0;
        if (!instant && f.Job == PvpSagePolicy.Job && row.RowId is 29256 or 29260)
            diagnostics.SageMoving(f.Now);
        return instant;
    }

    private bool TryRole(ActionManager* manager, Field f, ReadOnlySpan<uint> self)
    {
        if (f.Role == 0 || f.Role == PvpAbilityPolicy.RoleSlot || f.Role is 43250 or 43255 or 43256) return false;
        if (f.Role == PvpAbilityPolicy.SpeedStar)
            return f.Combat && (f.Distance <= 25 || !AutoMount) && TrySpeedStar(manager, f.Player, true, f.Now);
        if (f.Role == 43246 && (!f.Combat || f.OpenTarget == null ||
            !PvpAbilityPolicy.RoleSelf(f.Role, f.Player.CurrentHp, f.Player.MaxHp))) return false;
        if (f.Role == Smn.Comet && (f.Job == Smn.Job || f.Distance <= 12 || !f.Combat ||
            summonerStand.ElapsedMs < 1000 || f.Hp < 65 || burst.Threatened)) return false;
        // Directed role actions use their own range in TryOffensiveButton.
        // Preserve the existing proximity trigger for untargeted role buffs.
        if (f.Distance > 25 && f.Role is 43243 or 43244 or 43246 or 43247) return false;
        return TryOffensiveButton(manager, f, self, f.Role);
    }

    private int JobActions(ActionManager* manager, Field f, ReadOnlySpan<uint> self, Span<uint> actions)
    {
        if (NinjaEnabled(f.Job)) return NinjaActions(manager, f, self, actions);
        if (f.Job == PvpSagePolicy.Job) return SageActions(manager, f, self, actions);
        var cfg = Preferences.Current;
        if (f.Job == Blm.Job)
        {
            var contact = f.SelectedEnemy ?? f.AttackOpenTarget ?? f.AttackTarget;
            var pressure = BlackMagePressure(f);
            var close = BlackMageClose(f, pressure);
            var focus = contact != null && (Health(contact) <= 40 ||
                cfg.PvpSmartBurst && HasBurstTarget(f, false));
            return BlackMageActions(manager, f.Player, self, actions, f.Gcd, close, pressure, focus);
        }

        var chain = Full.Step(f.Job, manager->Combo.Action, manager->Combo.Timer);
        if (f.Job == War.Job) chain = WarriorAttack(manager, f.Player);
        if (f.Job == PvpPaladinPolicy.Job)
            chain = PvpPaladinPolicy.Step(manager->Combo.Action, manager->Combo.Timer, self);
        var buttons = Full.Buttons(f.Job);

        var n = 0;
        foreach (var button in buttons)
        {
            var id = f.Job == Ast.Job && button is Ast.Draw or Ast.DoubleCast or Ast.Macrocosmos
                ? AstButton(manager, button) : AdjustJobAction(manager, f.Job, button);
            if (f.Job == Ast.Job && Ast.Card(id) && (button != Ast.Draw || !Ast.CardReady(id, id, self))) continue;
            if (id >= PvpTargetPolicy.SingleTarget)
            {
                ++diagnostics.VirtualReturns;
                continue;
            }
            if (id == 0 || Full.Placeholder(id) || Full.UtilityMovement(id) ||
                id == Mch.Turret || id == Mch.Detonate || PvpAllLimits.IsLimit(id)) continue;
            // Chiten has its own incoming-pressure pass. Its replacement Zanshin is an attack.
            if (id == 29533 && AutomaticOffense) continue;
            if (f.Job == Mch.Job && !cfg.PvpMachinistAllAttacks && button != Mch.Basic) continue;
            if (id != 29234 && PvpHealerSupport.Actions(f.Job).Contains(id)) continue;
            actions[n++] = id;
        }
        if (chain != 0)
        {
            var step = AdjustJobAction(manager, f.Job, chain);
            if (step is > 0 and < PvpTargetPolicy.SingleTarget) actions[n++] = step;
            else if (step >= PvpTargetPolicy.SingleTarget) ++diagnostics.VirtualReturns;
        }
        return n;
    }

    private bool TryJobButtons(ActionManager* manager, Field f, ReadOnlySpan<uint> self, Span<uint> actions,
        AttackPass pass = AttackPass.Normal)
    {
        if (NinjaEnabled(f.Job)) return TryNinjaButtons(manager, f, self, actions, pass);
        if (f.Job == PvpSagePolicy.Job)
        {
            // SageActions already ordered real transforms, casts and weaves.
            foreach (var id in actions)
                if (TryOffensiveButton(manager, f, self, id, pass: pass) || waitingForTurn) return true;
            return false;
        }
        if (f.Job == Blm.Job)
        {
            // A direct selected/elixir pass normally runs before the general
            // execute pass. Keep that priority, but recheck a lethal drain first.
            var saveDrain = blackMagePlan.Drain == PvpBlackMageTactics.Drain.Hold ||
                blackMagePlan.Drain == PvpBlackMageTactics.Drain.Normal &&
                Blm.SaveLastDrain(f.Focused, f.Hp, f.Player.CurrentMp, BlackMageCharges(manager));
            if (blackMagePlan.Drain == PvpBlackMageTactics.Drain.Hold && Preferences.Current.PvpExecute &&
                pass != AttackPass.Normal && actions.Contains(Blm.Xenoglossy) &&
                (pass == AttackPass.Selected ? f.SelectedEnemy : f.ElixirEnemy) is { CurrentHp: <= 18000 } victim &&
                (TryOffensiveButton(manager, f, self, Blm.Xenoglossy, executeOn: victim.GameObjectId, pass: pass) ||
                 waitingForTurn)) return true;
            foreach (var id in actions)
            {
                if (saveDrain && id == Blm.Xenoglossy) continue;
                if (TryOffensiveButton(manager, f, self, id, pass: pass) || waitingForTurn) return true;
            }
            return false;
        }
        var cfg = Preferences.Current;
        var basic = PvpTargetPolicy.BasicAttack(f.Job);
        var sheet = data.GetExcelSheet<Skill>();
        // Keep the selected/elixir pass and normal final target checks. If
        // the tool has become invalid, other buttons can still fire now.
        var boosted = f.Job == Mch.Job && f.Gcd == 0 ? Mch.BoostedTool(self, actions) : 0;
        if (boosted != 0 && (TryOffensiveButton(manager, f, self, boosted, pass: pass) || waitingForTurn))
            return true;
        var burstNow = cfg.PvpSmartBurst && HasBurstTarget(f, false);
        if (burstNow)
            PvpTacticalPolicy.OrderBurst(actions, self, client.TerritoryType,
                cfg.PvpImpactPrediction ? impactTiming : null);
        var automatic = AutomaticOffense;
        // Geirskogul grants both buttons. Nastrond ends Life of the Dragon,
        // erasing an unused Starcross. Probe the real skill, never wait on a
        // failed probe once the GCD is ready.
        var starcross = automatic && f.Job == 22 && self.Contains(3177u) && self.Contains(4302u) &&
            actions.Contains(29492u) && PvpJobTiming.SaveDragon(RemainingEffect(f.Player, 4302),
                f.Gcd, f.Hp, f.Focused || ShouldAvoidEngage, actions.Contains(41450u));
        if (starcross && f.Gcd == 0 && (TryOffensiveButton(manager, f, self, 41450, pass: pass) ||
            waitingForTurn)) return true;
        // Spend transformed actions before their short-lived status disappears.
        // Alternate a GCD pass and a weave pass. A rejected candidate never
        // prevents a different ready button or an in-range basic attack.
        for (var phase = 0; phase < 4; ++phase)
        {
            foreach (var id in actions)
            {
                if (id == boosted || starcross && (f.Gcd > 0 ? id == 29492 : id == 41450)) continue;
                if (automatic && id == Smn.Necrotize && !PvpJobTiming.SpendNecrotize(
                    self.Contains(Smn.FurtherRuin), actions.Contains(Smn.RuinIV), burstNow,
                    pass == AttackPass.Elixir || pass == AttackPass.Selected && f.SelectedEnemy != null &&
                        DrinkingElixir(f.SelectedEnemy), pass == AttackPass.Selected && cfg.PvpExecute &&
                        f.SelectedEnemy is { } target && PvpExecution.Lethal(id, target.CurrentHp, self, client.TerritoryType))) continue;
                if (sheet.GetRowOrDefault(id) is not { } row || !CanTry(manager, f, row)) continue;
                var weaponskill = row.CooldownGroup == 58 || row.AdditionalCooldownGroup == 58;
                var regular = id == basic || Full.Chain(f.Job).Contains(id) || id == 29653 ||
                    automatic && f.Job == 28 && id == 41500;
                var urgent = Full.Urgent(id, row.IsPlayerAction, regular, self);
                var stage = urgent ? 0 : regular ? 3 : weaponskill ? 1 : 2;
                if (stage != phase || !weaponskill && !cfg.PvpAutoAbilities && !PvpDisplacementCatalog.Get(id).IsMovement ||
                    f.Gcd > 0 && !PvpAbilityPolicy.Weave(f.Gcd) && !urgent && !row.AffectsPosition) continue;
                // TryExecute has already had the first chance to spend a lethal copy.
                if (f.Job == Ast.Job && KeepAstCharge(manager, id, f.Group.NeedsHealing)) continue;
                if (id == Mch.Scatter)
                {
                    if (TryScatter(manager, f.Player, f.Visible, f.Now, self.Contains(2018u), out var plan, pass) &&
                        SendFull(manager, f, plan)) return true;
                }
                else if (TryOffensiveButton(manager, f, self, id, pass: pass)) return true;
                if (waitingForTurn) return true;
            }
        }
        return false;
    }
}
