using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Full = LocalToolkit.PvpFullRotation;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private (ulong Target, long At) monkResumed;

    private static float MeleeEffect(IBattleChara enemy, uint owner, uint id)
    {
        foreach (var effect in enemy.StatusList)
            if (effect.StatusId == id && Full.OwnEffect(owner, effect.SourceId, effect.RemainingTime))
                return effect.RemainingTime;
        return 0;
    }

    private static bool SamuraiLimitTarget(IPlayerCharacter player, IBattleChara enemy,
        ReadOnlySpan<uint> effects, ReadOnlySpan<uint> self, uint zone) =>
        enemy is IPlayerCharacter && Full.Zantetsuken(enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage,
            effects.Contains(3202u) && MeleeEffect(enemy, player.EntityId, 3202) > 0, effects, self, zone);

    private bool SamuraiLimitStillValid(Field f, ulong target)
    {
        if (!f.FullGauge || !Preferences.Current.PvpAutoLimit ||
            objects.SearchById(target) is not IPlayerCharacter
                { Address: not 0, IsDead: false, IsTargetable: true, CurrentHp: > 0 } enemy ||
            enemy.GameObjectId != target) return false;
        Span<uint> own = stackalloc uint[64], other = stackalloc uint[64];
        return SamuraiLimitTarget(f.Player, enemy, other[..CopyEnemyStatuses(enemy, other)],
            own[..CopyStatuses(f.Player, own)], client.TerritoryType);
    }

    private bool TrySamuraiResponse(ActionManager* manager, Field f, ReadOnlySpan<uint> self)
    {
        if (!f.Combat || !Preferences.Current.PvpAutoAbilities || waitingForTurn) return false;
        // The limit pass has already tried the execution. If movement, a
        // shield or cooldown blocked it, Mineuchi can extend our own Kuzushi.
        if (f.FullGauge && (f.SelectedEnemy ?? f.OpenTarget) is { } victim &&
            Edge(f.Player, victim) <= 5 && MeleeEffect(victim, f.Player.EntityId, 3202) is > 0 and <= 2 &&
            (TryOffensiveButton(manager, f, self, 29535, openingOn: victim.GameObjectId) || waitingForTurn)) return true;
        var aimed = f.Nearest?.TargetObjectId == f.Player.GameObjectId;
        return Full.ChitenReady(true, f.Hp, f.Distance, aimed, f.Focused || burst.Threatened, f.FullGauge, self) &&
            TrySupplement(manager, f.Player, 29533, f.Now);
    }

    // Keep the follow-up on the observed player. A failed check yields to
    // the normal target passes, including a different reachable opponent.
    private bool TryMonkFollow(ActionManager* manager, Field f, ReadOnlySpan<uint> self,
        ReadOnlySpan<uint> actions)
    {
        var enemy = f.SelectedEnemy ?? f.ElixirEnemy ?? f.OpenTarget;
        if (enemy == null || HasActiveGuard(enemy)) return false;
        var now = Environment.TickCount64;
        var opened = guardWatch.Priority(enemy.EntityId, now, 1) == 2 &&
            (monkResumed.Target != enemy.GameObjectId || now - monkResumed.At >= 8000);
        var pressure = MeleeEffect(enemy, f.Player.EntityId, 3172) > 0;
        var step = Full.Step(20, manager->Combo.Action, manager->Combo.Timer);
        var edge = Edge(f.Player, enemy);
        var action = Full.MonkFollow(step, edge, pressure, opened, self);
        if (action == 0) return false;
        var before = submitted;
        if (f.Gcd == 0 && actions.Contains(action) &&
            (TryOffensiveButton(manager, f, self, action, openingOn: enemy.GameObjectId) || waitingForTurn))
        {
            if (submitted != before && opened) monkResumed = (enemy.GameObjectId, now);
            return true;
        }
        // Thunderclap is an approach, never a substitute for an available
        // melee combo. Retain the normal dash, retreat and objective checks.
        if (action != 41448 || self.Contains(1345u) || !opened && !pressure ||
            enemy.GameObjectId != (PvpDisplacementPolicy.HasTarget(f.Visible) ? f.Visible : f.OpenTarget?.GameObjectId) ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(29475) is not { } basic) return false;
        return TryApproach(manager, f, basic, self);
    }
}
