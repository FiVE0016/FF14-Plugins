using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Skill = Lumina.Excel.Sheets.Action;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private PvpGuardWatch guardWatch = new();
    private PvpGuardHits guardHits = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<(uint Id, long At, ulong Seq)> guardActions = new();
    private long nextGuardPrune, nextManualGuardScan, nextGuardDecisionLog, nextStarGuardLog;

    private void DrainGuardActions()
    {
        while (guardActions.TryDequeue(out var entry)) guardWatch.Used(entry.Id, entry.At, entry.Seq);
    }

    // Manual protection also works with the automatic rotation and its radar off.
    private void RefreshGuardWatch(long now)
    {
        if (statsOwner == 0) return;
        DrainGuardActions();
        if (now >= nextGuardPrune)
        {
            nextGuardPrune = now + 100;
            guardWatch.Prune(now);
        }
        if (RotationEnabled || !Preferences.Current.PvpManualGuard || now < nextManualGuardScan ||
            !InPvpFight || statsZone != client.TerritoryType ||
            !InPvp() || objects.LocalPlayer is not { IsDead: false } player) return;
        nextManualGuardScan = now + 100;
        var distances = Preferences.Current.PvpDistances;
        var radius = DistanceFor(distances.GuardMode, distances.Guard);
        foreach (var obj in objects.CharacterManagerObjects)
            if (obj is IPlayerCharacter { IsDead: false, CurrentHp: > 0, Address: not 0 } pc &&
                pc.EntityId != player.EntityId && IsDuelOpponent(pc.EntityId) &&
                System.Numerics.Vector3.DistanceSquared(pc.Position, player.Position) <= radius * radius)
                ObserveGuard(pc, now);
    }

    private void ObserveGuard(IPlayerCharacter pc, long now) =>
        guardWatch.Observe(pc.EntityId, pc.ClassJob.RowId, now, pc.StatusList.Any(s => s.StatusId is 3054 or 3673));

    private int CopyEnemyStatuses(IBattleChara enemy, Span<uint> buffer, bool manual = false)
    {
        var count = CopyStatuses(enemy, buffer);
        if (statsOwner == 0 || enemy is not IPlayerCharacter pc) return count;
        DrainGuardActions();
        var now = Environment.TickCount64;
        var guarded = PvpGuardPolicy.Guarded(buffer[..count]);
        guardWatch.Observe(pc.EntityId, pc.ClassJob.RowId, now, guarded);
        // The synthetic entry exists only in this evaluation's scratch buffer.
        if (!guarded && count < buffer.Length && (manual || Preferences.Current.PvpAvoidGuarded) &&
            guardWatch.Pending(pc.EntityId, now)) buffer[count++] = 3054;
        return count;
    }

    private bool HasActiveGuard(IBattleChara enemy)
    {
        Span<uint> buffer = stackalloc uint[64];
        return PvpGuardPolicy.Guarded(buffer[..CopyEnemyStatuses(enemy, buffer)]);
    }

    // Self-centred attacks and ground actions cannot simply inherit the nearest
    // target. Find the nearest valid contact, then apply the skill's own reach.
    private IPlayerCharacter? BurstContact(Field field, uint id, ReadOnlySpan<uint> self)
    {
        var impact = GuardImpact(id);
        var basic = PvpTargetPolicy.BasicAttack(field.Job);
        // A history-only prefilter would discard the entire candidate list
        // before the same rule used by targeted attacks could be applied.
        var flexible = AutomaticOffense && Preferences.Current.PvpGuardComboRelief &&
            PvpGuardRelief.Classify(id, field.Job, field.Hp, self) != PvpGuardRelief.Reason.None;
        IPlayerCharacter? best = null;
        var distance = 50f;
        Span<uint> target = stackalloc uint[64];
        var now = Environment.TickCount64;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { Address: not 0, IsTargetable: true, IsDead: false, CurrentHp: > 0 } pc ||
                pc.EntityId == field.Player.EntityId || !IsDuelOpponent(pc.EntityId) ||
                !flexible && guardWatch.Priority(pc.EntityId, now, impact) <= 0) continue;
            var edge = Edge(field.Player, pc);
            if (!(edge < distance) || !ActionManager.CanUseActionOnTarget(basic, (GameObject*)pc.Address)) continue;
            if (id == 29097)
            {
                // Eventide fires forward and backward, not in a circle.
                var offset = pc.Position - field.Player.Position;
                var lateral = offset.X * MathF.Cos(field.Player.Rotation) - offset.Z * MathF.Sin(field.Player.Rotation);
                if (MathF.Abs(lateral) > 1 + pc.HitboxRadius) continue;
            }
            var statuses = target[..CopyEnemyStatuses(pc, target)];
            if (!CheckGuardWindow(field.Player, pc, impact, id, statuses, self, AutomaticOffense) ||
                !InPvpSight(pc)) continue;
            (best, distance) = (pc, edge);
        }
        return best;
    }

    private bool CheckGuardWindow(IPlayerCharacter player, IBattleChara enemy, int impact, uint action,
        ReadOnlySpan<uint> effects, ReadOnlySpan<uint> self, bool automatic, bool trace = false)
    {
        var now = Environment.TickCount64;
        var cfg = Preferences.Current;
        var star = automatic && PvpGuardRelief.IsStar(action);
        var job = automatic ? player.ClassJob.RowId : 0;
        var pass = guardWatch.CheckWindow(enemy.EntityId, now, impact, action, effects, self,
            automatic, job, automatic && cfg.PvpGuardComboRelief ? Health(player) : 0, out var applied,
            comboRelief: cfg.PvpGuardComboRelief,
            dancerFollow: dancerFollowTarget != 0 && dancerFollowTarget == enemy.GameObjectId &&
                SeductionBudget(player, enemy, now) > 0);
        if (trace && automatic && cfg.PvpOffenseDiagnostics && !previewing && statsOwner != 0 &&
            now >= (star ? nextStarGuardLog : nextGuardDecisionLog) &&
            (star || !pass || applied != PvpGuardRelief.Reason.None))
        {
            if (star) nextStarGuardLog = now + 1500;
            else nextGuardDecisionLog = now + 2500;
            var reason = applied switch
            {
                PvpGuardRelief.Reason.ElementalStar => "元素之星与当前元素匹配，免等历史交防",
                PvpGuardRelief.Reason.Combo => "限时连段免等历史交防",
                PvpGuardRelief.Reason.Core => "核心循环免等历史交防",
                PvpGuardRelief.Reason.Recovery => "低血量回血攻击免等历史交防",
                _ when star && pass => "元素之星与当前元素匹配，已有交防窗口",
                _ when star && !PvpGuardRelief.MatchesStar(action, job, self) => "元素之星消失或元素不匹配",
                _ when effects.Contains(3180u) || !(PvpMitigation.DamageTaken(action, effects, self) > 0) ||
                    star && (effects.Contains(1420u) || effects.Contains(895u) || effects.Contains(394u))
                    => "目标不可伤害或伤害转移",
                _ when PvpGuardPolicy.Guarded(effects) || guardWatch.Pending(enemy.EntityId, now)
                    => "目标正在或即将防御",
                _ => "未满足交防窗口",
            };
            log.Information("[进攻判断] 交防复核，技能 {Action}，{Reason}，{History}，预计命中 {Impact} 毫秒。仅为候选检查。",
                action, reason, guardWatch.Describe(enemy.EntityId, now), impact);
        }
        return pass;
    }

    private int GuardImpact(uint id)
    {
        if (PvpMitigation.PiercesGuard(id) || !PvpGuardImpact.Valuable(id) && !PvpGuardImpact.Reserve(id)) return 0;
        var cast = data.GetExcelSheet<Skill>().GetRowOrDefault(id)?.Cast100ms * 100 ?? 0;
        var previous = PvpGuardImpact.EstimateMs(id, cast, guardHits.ObservedMs(id));
        // Never make an opening longer on the basis of a faster sample.
        return Preferences.Current.PvpImpactPrediction ? Math.Max(previous, impactTiming.Safety(id)) : previous;
    }

    private static bool OwnKuzushi(IBattleChara enemy, uint owner) =>
        enemy.StatusList.Any(s => s.StatusId == 3202 && s.SourceId == owner);

    private bool CanFinishGuarded(uint id, IBattleChara enemy)
    {
        if (objects.LocalPlayer is not { Address: not 0 } player) return false;
        Span<uint> target = stackalloc uint[64], own = stackalloc uint[64];
        var effects = target[..CopyEnemyStatuses(enemy, target)];
        return !PvpGuardPolicy.Skip(true, id, enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage,
            effects, own[..CopyStatuses(player, own)], client.TerritoryType,
            id == 29537 && OwnKuzushi(enemy, player.EntityId));
    }

    // Re-read the logical victim at the last check. The native action target
    // can be the player even when the plan is an offensive area attack.
    private bool GuardAllowsAction(uint action, ulong enemyId, bool manual = false)
    {
        var cfg = Preferences.Current;
        if (manual && !cfg.PvpManualGuard) return true;
        if (!DuelTargetValid(enemyId)) return false;
        var checkBurst = (cfg.PvpBurstAfterGuard || !manual && PvpGuardRelief.IsStar(action) && AutomaticOffense) &&
            PvpGuardImpact.CheckTarget(action) && InPvpFight;
        var avoidGuarded = manual || cfg.PvpAvoidGuarded;
        var timed = !manual && enemyId != 0 && ForecastProtection(action);
        if (!timed && !checkBurst && (enemyId == 0 || !avoidGuarded || PvpGuardPolicy.RemovesGuard(action))) return true;
        if (enemyId == 0 || objects.SearchById(enemyId) is not IBattleChara
            { Address: not 0, IsTargetable: true, IsDead: false, CurrentHp: > 0 } enemy ||
            objects.LocalPlayer is not { Address: not 0 } player) return false;
        Span<uint> target = stackalloc uint[64], own = stackalloc uint[64];
        var effects = target[..CopyEnemyStatuses(enemy, target, manual)];
        if (!timed && !checkBurst && !PvpGuardPolicy.Guarded(effects)) return true;
        var self = own[..CopyStatuses(player, own)];
        if (timed && HoldProtected(player, enemy, action, effects, self, Environment.TickCount64, true)) return false;
        if (checkBurst && !CheckGuardWindow(player, enemy, GuardImpact(action), action, effects, self,
            !manual && AutomaticOffense, trace: true)) return false;
        return !PvpGuardPolicy.Skip(avoidGuarded, action, enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage,
            effects, self, client.TerritoryType, action == 29537 && OwnKuzushi(enemy, player.EntityId));
    }

    // Detonate and Fate Sealed target self. Only our own mark identifies
    // the enemy, irrespective of which enemy is currently selected.
    private ulong MarkedVictim(uint owner, uint mark)
    {
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IBattleChara { Address: not 0, IsDead: false, CurrentHp: > 0 } enemy ||
                enemy.EntityId == owner || !IsDuelOpponent(enemy.EntityId)) continue;
            foreach (var status in enemy.StatusList)
                if (status.StatusId == mark && status.SourceId == owner)
                    return enemy.GameObjectId;
        }
        return 0;
    }
}
