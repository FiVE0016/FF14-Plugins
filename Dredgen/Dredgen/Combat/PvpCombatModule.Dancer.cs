using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Dnc = LocalToolkit.PvpDancerPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long dancerLimitAt;
    private ulong dancerFollowTarget;

    private bool DancerLimitReady(Field f)
    {
        var contacts = 0;
        var closest = float.PositiveInfinity;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { Address: not 0, IsDead: false, IsTargetable: true, CurrentHp: > 0 } pc ||
                pc.EntityId == f.Player.EntityId || !IsDuelOpponent(pc.EntityId)) continue;
            var distance = Math.Max(0, Vector3.Distance(f.Player.Position, pc.Position) - pc.HitboxRadius);
            if (!(distance <= 15) || !ActionManager.CanUseActionOnTarget(29416, (GameObject*)pc.Address) ||
                !InPvpSight(pc)) continue;
            ++contacts;
            closest = Math.Min(closest, distance);
            if (Dnc.LimitReady(f.Hp, contacts, closest)) return true;
        }
        return false;
    }

    private bool PartnerNeedsWaltz(IPlayerCharacter player)
    {
        for (var i = 0; i < Math.Min(8, party.Length); ++i)
        {
            if (PartyMember(player, i) is not { } ally || Health(ally) > 50) continue;
            foreach (var s in ally.StatusList)
                if (s.StatusId == 2027 && Dnc.PartnerNeedsWaltz(player.EntityId, s.SourceId, Health(ally)))
                    return true;
        }
        return false;
    }

    private int SeductionBudget(IPlayerCharacter player, IBattleChara enemy, long now)
    {
        if (!Dnc.Window(dancerLimitAt, now)) return 0;
        foreach (var status in enemy.StatusList)
            if (status.StatusId == Dnc.Charm && status.SourceId == player.EntityId)
                return Dnc.Budget(dancerLimitAt, now, player.EntityId, status.SourceId, status.RemainingTime);
        return 0;
    }

    private bool DancerPriority(ActionManager* manager, Field f, IPlayerCharacter? target,
        ReadOnlySpan<uint> actions, ReadOnlySpan<uint> self)
    {
        if (target == null || DirectedEdge(f.Player, target) > ProbeRange(25)) return false;
        Span<uint> buffer = stackalloc uint[64];
        var effects = buffer[..CopyEnemyStatuses(target, buffer)];
        if (effects.Contains(3180u) || effects.Contains(1420u) ||
            PvpGuardPolicy.Guarded(effects) && Preferences.Current.PvpAvoidGuarded ||
            PvpMitigation.DamageTaken(29416, effects, self) <= 0) return false;
        foreach (var id in actions)
        {
            if (id is not (>= 29416 and <= 29421 or Dnc.Fan or Dnc.Dawn) ||
                id == Dnc.Fan && !Preferences.Current.PvpAutoAbilities) continue;
            if (manager->GetActionStatus(ActionType.Action, id, target.GameObjectId) is 0 or 565)
                return true;
        }
        return false;
    }

    // Survival and manual actions already ran. Only one special follow-up,
    // prior to a discretionary movement. Never cast a predicted status or
    // request a dash to force contact. Fall through immediately on failure.
    private bool TryDancerFollow(ActionManager* manager, IPlayerCharacter player, ulong visible, long now)
    {
        var cfg = Preferences.Current;
        if (!Dnc.Window(dancerLimitAt, now) || !cfg.PvpSmartLimit || !AutomaticOffense || !AllSkills ||
            player.EntityId != statsOwner || client.TerritoryType != statsZone ||
            !Dnc.CanFollow(Health(player), cfg.PvpDash.EscapeLow ? cfg.PvpDash.EscapeHp : 0,
                FocusEscape(now) || FocusCurrent(now) && focusPlan.Critical, ShouldAvoidEngage)) return false;

        var f = ScanField(manager, player, visible, now, true);
        IPlayerCharacter? victim = null;
        var distance = float.PositiveInfinity;
        Span<uint> storage = stackalloc uint[64], enemyStorage = stackalloc uint[64];
        var self = storage[..CopyStatuses(player, storage)];
        if (PvpAbilityPolicy.Incapacitated(self)) return false;
        Span<uint> buffer = stackalloc uint[17];
        var actions = buffer[..JobActions(manager, f, self, buffer)];
        var priority = DancerPriority(manager, f, f.SelectedEnemy, actions, self) ? f.SelectedEnemy :
            DancerPriority(manager, f, f.ElixirEnemy, actions, self) ? f.ElixirEnemy : null;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { Address: not 0, IsDead: false, IsTargetable: true, CurrentHp: > 0 } pc ||
                pc.GameObjectId == player.GameObjectId || priority != null && pc.GameObjectId != priority.GameObjectId ||
                !IsDuelOpponent(pc.EntityId)) continue;
            var gap = Math.Max(0, Vector3.Distance(player.Position, pc.Position) - pc.HitboxRadius);
            if (!(gap <= 25 && gap < distance) || SeductionBudget(player, pc, now) <= 0 ||
                !ActionManager.CanUseActionOnTarget(29416, (GameObject*)pc.Address) || !InPvpSight(pc)) continue;
            var effects = enemyStorage[..CopyEnemyStatuses(pc, enemyStorage)];
            if (PvpGuardPolicy.Guarded(effects) || effects.Contains(1420u) || effects.Contains(3180u) ||
                PvpMitigation.DamageTaken(29416, effects, self) <= 0) continue;
            (victim, distance) = (pc, gap);
        }
        if (victim == null) return false;
        var step = actions.IsEmpty ? 0 : actions[^1];
        ReadOnlySpan<uint> order = [Dnc.Blade, Dnc.Saber, Dnc.Dawn, Dnc.Fan, Dnc.Star,
            step is >= 29416 and <= 29419 ? step : 0u];
        dancerFollowTarget = victim.GameObjectId;
        try
        {
            foreach (var id in order)
            {
                if (id == 0 || !actions.Contains(id) || id == Dnc.Blade && distance > 6 ||
                    id == Dnc.Fan && !cfg.PvpAutoAbilities) continue;
                var left = SeductionBudget(player, victim, Environment.TickCount64);
                var delay = cfg.PvpImpactPrediction ? impactTiming.Typical(id) : 0;
                if (!Dnc.CanLand(id, left, delay)) continue;
                var before = submitted;
                if (!TryOffensiveButton(manager, f, self, id, danceOn: victim))
                {
                    if (waitingForTurn) return true;
                    continue;
                }
                if (before != submitted)
                {
                    dancerLimitAt = 0;
                    if (cfg.PvpOffenseDiagnostics)
                        log.Information("[舞者循环] 行列舞后已向本人诱惑的目标提交 {Action}，剩余约 {Left} 毫秒，命中与延长另核。", id, left);
                }
                return true;
            }
            return false;
        }
        finally { dancerFollowTarget = 0; }
    }
}
