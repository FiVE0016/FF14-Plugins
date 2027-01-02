using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skill = Lumina.Excel.Sheets.Action;
using Dash = LocalToolkit.PvpDisplacementPolicy;
using Kind = LocalToolkit.PvpDisplacementKind;
using Full = LocalToolkit.PvpFullRotation;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private PvpEngagePressure engagePressure;
    private bool escapeRequested;
    private long nextDiveTrace, nextObjectiveDashLog;

    private bool ObjectiveBlocksDash(uint id, bool escape = false, Kind use = Kind.None, bool affectsPosition = false)
    {
        if ((!affectsPosition && !PvpDisplacementCatalog.Get(id).IsMovement) || !HoldObjectivePosition()) return false;
        var now = Environment.TickCount64;
        if (Dash.ObjectiveAllows(id, true, escape, use, affectsPosition)) return false;
        if (Preferences.Current.PvpOffenseDiagnostics && now >= nextObjectiveDashLog)
        {
            nextObjectiveDashLog = now + 3500;
            log.Information("[据点位移] 站在目标区域内，跳过非撤离自动位移候选 {Action}，用途 {Kind}。手动操作不受此限制。",
                id, use == Kind.None ? PvpDisplacementCatalog.Get(id).Kind : use);
        }
        return true;
    }

    private bool HoldRiskyDash(IPlayerCharacter player, Dalamud.Game.ClientState.Objects.Types.IBattleChara enemy,
        uint action, float edge, long now, Vector3? landing = null)
    {
        var cfg = Preferences.Current;
        if (!AutomaticOffense || !cfg.PvpAutoDash || !cfg.PvpRetreat || !cfg.PvpFocusDefense ||
            !engagePressure.Active(now) || tacticalSelf != player.EntityId || tacticalZone != client.TerritoryType)
            return false;
        var pos = player.Position;
        var dest = landing ?? enemy.Position;
        if (!engagePressure.Hold(now, action, edge, new Vector2(pos.X, pos.Z) - tacticalOrigin,
                new Vector2(dest.X, dest.Z) - tacticalOrigin, enemy.EntityId, Awareness.Contacts,
                out var here, out var there)) return false;
        if (cfg.PvpOffenseDiagnostics && now >= nextDiveTrace)
        {
            nextDiveTrace = now + 1500;
            log.Information("[反集火] 防御后暂缓自动进攻位移 {Action}，近期锁定 {Locks}、来袭 {Hits}，5 米内敌人 {From}→{To}，8 米内友方 {Before}→{After}。仅为落点估计。",
                action, engagePressure.Locks, engagePressure.Hits, here.Enemies, there.Enemies, here.Allies, there.Allies);
        }
        return true;
    }

    private bool AllowsOffensiveDash(uint id)
    {
        var cfg = Preferences.Current;
        return Dash.OffensivePass(id, cfg.PvpAutoDash, cfg.PvpDash, escapeRequested) && !ObjectiveBlocksDash(id);
    }

    private bool AutoDashMovement(uint id, float distance, int hp, int targetHp, bool bound, PvpDashSettings settings) =>
        Full.Movement(id, distance, hp, targetHp, bound, settings, DistanceFor(settings.NearMode, settings.NearRange));

    private bool DashReady(ActionManager* manager, IPlayerCharacter player, ulong visible, long now) =>
        Driving && Preferences.Current.PvpAutoDash && now >= nextMove && now >= holdUntil &&
        !completed && InPvp() && !player.IsDead && player.CurrentHp != 0 && !player.IsCasting &&
        !hasSoftTarget() && visibleTarget() == visible && !manager->ActionQueued &&
        manager->AnimationLock <= 0 && manager->AreaTargetingActionId == 0 &&
        ActionManager.MemberFunctionPointers.UseActionLocation != null;

    // Full-rotation job attacks and limits still go through their original
    // resource, mitigation, execution and anti-dive checks before this point.
    private bool? SendEnemyDash(ActionManager* manager, Plan plan, ulong visible)
    {
        if (!AllowsOffensiveDash(plan.Action) || objects.LocalPlayer is not { Address: not 0 } player ||
            !DashReady(manager, player, visible, Environment.TickCount64) ||
            !Dash.AllowsTarget(visible, plan.Target) || plan.Enemy != plan.Target ||
            !DashUnit(manager, player, plan.Action, plan.Target, out var enemy) ||
            !DuelTargetValid(plan.Target) || !GuardAllowsAction(plan.Action, plan.Target) ||
            manager->GetActionStatus(ActionType.Action, plan.Action, plan.Target) != 0) return null;
        if (plan.Action is 29515 or 29516 && AutomaticOffense && AllSkills && Preferences.Current.PvpNinjaExecution &&
            !PvpNinjaExecution.InExecuteRange(enemy.CurrentHp, enemy.MaxHp))
        {
            if (Preferences.Current.PvpOffenseDiagnostics)
                log.Information("[进攻判断] 星遁天诛 {Action} 提交前目标体力 {Hp}/{Max}，不再满足处决条件。未发出请求。",
                    plan.Action, enemy.CurrentHp, enemy.MaxHp);
            return null;
        }
        var pos = enemy.Position;
        if (HoldRiskyDash(player, enemy, plan.Action, Edge(player, enemy), Environment.TickCount64)) return null;
        if (!GuardianLinkFor(player, plan.Action, true).Allows(player.Position, pos,
                player.HitboxRadius + enemy.HitboxRadius)) return null;
        return SendRotationAction(manager, ActionType.Action, plan.Action, plan.Target, &pos);
    }

    private bool TryDefensiveDash(ActionManager* manager, IPlayerCharacter player, ulong visible, long now,
        bool escapeOnly = false)
    {
        if (previewing || !InPvpFight ||
            !DashReady(manager, player, visible, now)) return false;
        var job = player.ClassJob.RowId;
        var buttons = PvpDisplacementCatalog.ExtraButtons(job);
        if (buttons.IsEmpty) return false;
        Span<uint> storage = stackalloc uint[64];
        var self = storage[..CopyStatuses(player, storage)];
        if (PvpAbilityPolicy.Incapacitated(self)) return false;
        var bound = self.Contains(1345u);
        var hp = Health(player);
        var options = Preferences.Current.PvpDash;
        var retreat = ShouldAvoidEngage;
        var urgentEscape = FocusEscape(now);
        var focused = options.EscapeFocus && (urgentEscape ||
            PvpRecoveryPolicy.Assess(true, now, Awareness, burst.Threatened) == PvpPressure.Focused);
        Span<Vector3> positions = stackalloc Vector3[MaxDashContacts];
        Span<ulong> locks = job == PvpPaladinPolicy.Job && options.Ally ? stackalloc ulong[MaxDashContacts] : default;
        var threat = DistanceFor(options.ThreatMode, options.ThreatRange);
        var enemies = positions[..DashThreats(player, positions, out var nearest, threat, locks)];
        if (enemies.IsEmpty) return false;
        var enemyLocks = locks[..Math.Min(locks.Length, enemies.Length)];
        var escape = DistanceFor(options.EscapeMode, options.EscapeRange);
        var gain = DistanceFor(options.SafetyGainMode, options.SafetyGain);
        foreach (var button in buttons)
        {
            var id = AdjustJobAction(manager, job, button);
            var spec = PvpDisplacementCatalog.Get(id);
            if (!spec.IsMovement || spec.Kind == Kind.Enemy || bound && id != 29494 ||
                data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not { IsPvP: true } row ||
                row.ClassJob.RowId != job) continue;
            var escapeNow = Dash.Escape(id, hp, focused, bound, self.Contains(1344u), nearest, retreat, options,
                threat, escape);
            var use = Dash.DefensiveUse(id, escapeNow, retreat, options);
            if (use == Kind.None || escapeOnly && (!escapeNow || use == Kind.Protect)) continue;
            // A blocked landing or a cooldown cannot turn a retreat into an advance.
            var withdrawing = escapeNow && use != Kind.Protect;
            escapeRequested |= withdrawing;
            if (now < retryFull.GetValueOrDefault(id) || id == rejectedAction && now < retryRejected ||
                ObjectiveBlocksDash(id, withdrawing, use)) continue;
            var origin = player.Position;
            var target = player.GameObjectId;
            var landing = origin;
            if (use == Kind.Backstep)
            {
                if (!FindBackstep(manager, player, row, visible, enemies, gain, out target, out landing)) continue;
            }
            else if (spec.Kind is Kind.Ally or Kind.Protect)
            {
                var ally = DashAlly(player, id, spec, visible, enemies, true, use == Kind.Ally ? gain : null, enemyLocks);
                if (ally == null || (use == Kind.Protect ? !Dash.Rescue(hp, Health(ally), options) :
                        !Dash.Safer(origin, ally.Position, enemies, gain))) continue;
                target = ally.GameObjectId;
                landing = ally.Position;
            }
            else if (spec.Kind == Kind.Return)
            {
                // A successful request alone is not proof of an anchor. Require
                // the actual return transformation and an observed recent start.
                if (Dash.HasTarget(visible) && !IsDashEnemy(player, visible) ||
                    !departure.Allows(id, player.EntityId, client.TerritoryType, job, options, now) ||
                    !Dash.Safer(origin, departure.Position, enemies, gain) ||
                    !TryPvpGround(origin, departure.Position, spec.Range, out landing) ||
                    Vector3.DistanceSquared(landing, departure.Position) > 1) continue;
                target = NoDashTarget;
            }
            else
            {
                if (spec.Kind == Kind.Ground) target = NoDashTarget;
                // A self/ground escape must not aim at the hostile unit under the cursor.
                // Keep a selected ally as a direction, never swap a unit target.
                var pin = IsDashEnemy(player, visible) ? 0UL : visible;
                if (manager->GetActionStatus(ActionType.Action, id, target) != 0 ||
                    !TryDashPoint(player, spec, pin, enemies, true, out landing) ||
                    !Dash.Safer(origin, landing, enemies, gain)) continue;
            }
            PvpTargetRetry.Aim aim = default;
            if (urgentEscape && focusPlan.Marked && LiveKuzushi(player, true, landing)) continue;
            if (escapeNow && KeepMeleeContact(player, id, visible, now, self, options, retreat || urgentEscape)) continue;
            if (!DashReady(manager, player, visible, now) || !DuelTargetValid(use == Kind.Backstep ? target : 0) ||
                Preferences.Current.PvpDash != options ||
                AdjustJobAction(manager, job, button) != id ||
                manager->GetActionStatus(ActionType.Action, id, target) is not (0 or 565) ||
                spec.Kind is Kind.Ally or Kind.Protect && !DashUnit(manager, player, id, target, out _, use == Kind.Ally) ||
                use == Kind.Backstep && !CheckBackstep(manager, player, row, target, enemies, gain, now, out aim) ||
                manager->GetActionStatus(ActionType.Action, id, target) != 0) continue;
            if (ObjectiveBlocksDash(id, withdrawing, use)) continue;
            if (spec.Kind is Kind.Forward or Kind.Backward && !FaceDash(manager, player, spec.Kind, landing))
            {
                retryFull[id] = now + 500;
                continue;
            }
            return SubmitMove(manager, player, row, target, origin, landing, now, options,
                false, use == Kind.Protect ? "保护队友" : "撤离", focused, retreat, aim);
        }
        return false;
    }

    private bool IsDashEnemy(IPlayerCharacter player, ulong id) =>
        Dash.HasTarget(id) && ActionManager.MemberFunctionPointers.CanUseActionOnTarget != null &&
        objects.SearchById(id) is IPlayerCharacter { Address: not 0 } unit &&
        PvpTargetPolicy.BasicAttack(player.ClassJob.RowId) is > 0 and var basic &&
        ActionManager.CanUseActionOnTarget(basic, (GameObject*)unit.Address);

    // An enemy-anchored backstep travels away from the selected enemy. Prefer
    // the closest valid anchor whose actual reverse landing is safer.
    private bool FindBackstep(ActionManager* manager, IPlayerCharacter player, Skill row, ulong visible,
        ReadOnlySpan<Vector3> enemies, float gain, out ulong target, out Vector3 landing)
    {
        target = 0;
        landing = default;
        var range = Math.Min((float)row.Range, RotationRange(row.Range));
        var origin = player.Position;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { Address: not 0, IsDead: false, IsTargetable: true, CurrentHp: > 0 } enemy ||
                !Dash.AllowsTarget(visible, enemy.GameObjectId) || !IsDuelOpponent(enemy.EntityId) ||
                !(Edge(player, enemy) <= range) || !DashReach(player, row.RowId, enemy) ||
                manager->GetActionStatus(ActionType.Action, row.RowId, enemy.GameObjectId) is not (0 or 565) ||
                !SafeBackstep(player, row.RowId, enemy.Position, enemies, gain, out var point) ||
                !GuardAllowsAction(row.RowId, enemy.GameObjectId)) continue;
            target = enemy.GameObjectId;
            landing = point;
            range = Edge(player, enemy);
            if (Dash.HasTarget(visible)) break;
        }
        return target != 0;
    }

    private bool SafeBackstep(IPlayerCharacter player, uint id, Vector3 anchor, ReadOnlySpan<Vector3> enemies,
        float gain, out Vector3 landing)
    {
        var origin = player.Position;
        landing = default;
        return Dash.Backstep(id, origin, anchor, out var aim) &&
            TryPvpGround(origin, aim, PvpDisplacementCatalog.Get(id).Distance + .25f, out landing) &&
            Dash.Safer(origin, landing, enemies, gain);
    }

    private bool CheckBackstep(ActionManager* manager, IPlayerCharacter player, Skill row, ulong target,
        ReadOnlySpan<Vector3> enemies, float gain, long now, out PvpTargetRetry.Aim aim)
    {
        aim = default;
        return DashUnit(manager, player, row.RowId, target, out var enemy) &&
            SafeBackstep(player, row.RowId, enemy.Position, enemies, gain, out _) &&
            GuardAllowsAction(row.RowId, target) && PrepareAttack(row, target, now, out aim);
    }

    private bool SubmitMove(ActionManager* manager, IPlayerCharacter player, Skill row, ulong target,
        Vector3 origin, Vector3 landing, long now, PvpDashSettings options,
        bool advance, string purpose, bool focused, bool retreat, PvpTargetRetry.Aim aim = default, bool pursuing = false)
    {
        var id = row.RowId;
        var spec = PvpDisplacementCatalog.Get(id);
        if (!TravelAllowsSubmission(manager, id)) return true;
        if (pursuing && !pursuitControl.TakeDash()) return true;
        submitting = true;
        try
        {
            var before = manager->LastUsedActionSequence;
            var at = Environment.TickCount64;
            var owner = player.EntityId;
            var zone = client.TerritoryType;
            var job = player.ClassJob.RowId;
            if (spec.Kind == Kind.Return)
            {
                if (!departure.Allows(id, owner, zone, job, options, at)) return true;
                // Consume before calling out. A local failure or missing reply is not permission to retry.
                departure = default;
            }
            if (id is 29550 or 41506) departure = default;
            var position = spec.Kind is Kind.Forward or Kind.Backward ? origin :
                spec.Kind == Kind.Backstep && objects.SearchById(target) is { } anchor ? anchor.Position : landing;
            // Never supply the predicted origin as a player-selected destination.
            var accepted = spec.Kind == Kind.Return ? SendAutomatic(manager, id, NoDashTarget) :
                SendRotationAction(manager, ActionType.Action, id, target, &position);
            if (id is 29550 or 41506)
                departure = PvpDashOrigin.Request(id, owner, zone, job, origin, at,
                    AutomaticOffense && owner == statsOwner && zone == statsZone, accepted, before, manager->LastUsedActionSequence);
            if (Preferences.Current.PvpOffenseDiagnostics)
                log.Information("[进攻判断] 自动位移 {Action}，用途 {Purpose}，体力 {Hp}%，集火 {Focused}，撤离提示 {Retreat}，本地受理 {Accepted}，请求序号 {Before} → {After}。游戏确认另计。",
                    id, purpose, Health(player), focused, retreat, accepted, before, manager->LastUsedActionSequence);
            if (client.TerritoryType == 1313 && Preferences.Current.PvpSnowBlessing)
                log.Information("[PvP] [雪精的祝福] 自动位移 {Action}，用途 {Reason}，生命 {Hp}%，集火 {Focused}，撤离提示 {Retreat}，本地受理 {Accepted}，请求序号 {Before} → {After}。",
                    id, purpose, Health(player), focused, retreat, accepted, before, manager->LastUsedActionSequence);
            nextTick = now + 200;
            retryFull[id] = now + 1500;
            var victim = spec.EnemyTargeted ? target : 0;
#if JOURNAL
            JournalMove(id,origin,landing,advance,pursuing,focused,retreat,accepted);
#endif
            if (RecordAttempt(manager, id, now, before, accepted, victim, at, row.TargetArea, aim, movePurpose: purpose))
            {
                if (PvpManualGuardPolicy.Sent(accepted, before, manager->LastUsedActionSequence))
                    ObserveGuardianRequest(id, player, at);
                ++submitted;
                nextMove = now + (advance ? options.DamageIntervalMs : options.DefenseIntervalMs);
                retryFull[id] = Math.Min(retryFull[id], nextMove);
                lastCast = now;
                state = $"已提交{purpose}「{row.Name}」，等待游戏确认。";
            }
            else state = $"位移「{row.Name}」未被受理。";
            return true;
        }
        finally { submitting = false; }
    }
}
