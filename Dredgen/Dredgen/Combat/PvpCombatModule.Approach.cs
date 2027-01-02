using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using Dash = LocalToolkit.PvpDisplacementPolicy;
using Kind = LocalToolkit.PvpDisplacementKind;
using Full = LocalToolkit.PvpFullRotation;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    // The basic rotation can close a gap too. Reuse the real hostile action
    // gates, without enabling general abilities, LB or travel at a dummy.
    private bool TryBasicAdvance(ActionManager* manager, IPlayerCharacter player, ulong visible, long now)
    {
        if (previewing || !InPvpFight || !Preferences.Current.PvpDash.Damage || escapeRequested ||
            ShouldAvoidEngage || !DashReady(manager, player, visible, now) ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(PvpTargetPolicy.BasicAttack(player.ClassJob.RowId))
                is not { IsPvP: true } basic) return false;
        var f = ScanField(manager, player, visible, now, condition[ConditionFlag.InCombat]);
        if (f.Nearest == null || f.Distance <= basic.Range || InBasicReach(player, f.Nearest, basic, f.Distance) ||
            f.Focused && Preferences.Current.PvpDash.EscapeFocus) return false;
        Span<uint> storage = stackalloc uint[64];
        var self = storage[..CopyStatuses(player, storage)];
        if (PvpAbilityPolicy.Incapacitated(self) || self.Contains(1345u)) return false;
        var buttons = Full.Buttons(f.Job);
        var chain = f.Job == 30 ? Full.Step(f.Job, manager->Combo.Action, manager->Combo.Timer) : 0;
        for (var i = 0; i <= buttons.Length; ++i)
        {
            var button = i == buttons.Length ? chain : buttons[i];
            if (!PvpDisplacementCatalog.CanResolve(button)) continue;
            var id = AdjustJobAction(manager, f.Job, button);
            if (PvpDisplacementCatalog.Get(id).Kind != Kind.Enemy || PvpAllLimits.IsLimit(id) || id == 29516) continue;
            if (TryOffensiveButton(manager, f, self, id) || waitingForTurn) return true;
        }
        return TryApproach(manager, f, basic, self);
    }

    // The caster jumps already have the same range as the opener. Spend one
    // offensively only for a ready, short-range follow-up against a weak player.
    private float ApproachReach(ActionManager* manager, Field f, IPlayerCharacter enemy, Skill basic)
    {
        if (f.Job is not (25 or 40)) return Math.Min(basic.Range, RotationRange(basic.Range));
        var cfg = Preferences.Current;
        if (!Dash.CasterChase(f.Combat, cfg.PvpAllSkills, Health(enemy), cfg.PvpDash)) return 0;
        var follow = f.Job == 25 ? PvpBlackMagePolicy.Burst : PvpSagePolicy.Phlegma;
        var target = f.Job == 25 ? f.Player.GameObjectId : enemy.GameObjectId;
        if (AdjustJobAction(manager, f.Job, follow) != follow ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(follow) is not { } row || !CanTry(manager, f, row) ||
            manager->GetActionStatus(ActionType.Action, follow, target) is not (0 or 565)) return 0;
        return f.Job == 25 ? row.EffectRange : Math.Min(row.Range, RotationRange(row.Range));
    }

    private bool CanPursue(IPlayerCharacter player, IPlayerCharacter enemy, Skill basic, ReadOnlySpan<uint> self)
    {
        if (enemy is not { Address: not 0, IsDead: false, IsTargetable: true, CurrentHp: > 0 } ||
            !IsDuelOpponent(enemy.EntityId) || !IsDashEnemy(player, enemy.GameObjectId) || !InPvpSight(enemy) ||
            !GuardAllowsAction(basic.RowId, enemy.GameObjectId)) return false;
        Span<uint> effects = stackalloc uint[64];
        return PvpMitigation.DamageTaken(basic.RowId, effects[..CopyEnemyStatuses(enemy, effects)], self) > 0;
    }

    private bool TryApproach(ActionManager* manager, Field f, Skill basic, ReadOnlySpan<uint> self)
    {
        var player = f.Player;
        var options = Preferences.Current.PvpDash;
        var buttons = PvpDisplacementCatalog.ExtraButtons(f.Job);
        if (buttons.IsEmpty || previewing || !InPvpFight || !options.Damage || escapeRequested ||
            ShouldAvoidEngage || f.Focused && options.EscapeFocus || self.Contains(1345u) ||
            !DashReady(manager, player, f.Visible, f.Now)) return false;
        if (Dash.HasTarget(f.Visible))
            return objects.SearchById(f.Visible) is IPlayerCharacter selected &&
                TryApproachTarget(manager, f, basic, self, selected, options);
        // A drinker beyond the combined reach must not hide a closer player.
        var nearby = f.OpenTarget ?? f.Nearest;
        if (f.ElixirEnemy is { } drinking && drinking.GameObjectId != nearby?.GameObjectId &&
            DrinkingElixir(drinking) && TryApproachTarget(manager, f, basic, self, drinking, options)) return true;
        return nearby != null && TryApproachTarget(manager, f, basic, self, nearby, options);
    }

    private bool TryApproachTarget(ActionManager* manager, Field f, Skill basic, ReadOnlySpan<uint> self,
        IPlayerCharacter enemy, PvpDashSettings options)
    {
        var player = f.Player;
        if (!Dash.AllowsTarget(f.Visible, enemy.GameObjectId) || !CanPursue(player, enemy, basic, self)) return false;

        var edge = Edge(player, enemy);
        var reach = ApproachReach(manager, f, enemy, basic);
        var near = DistanceFor(options.NearMode, options.NearRange);
        var origin = player.Position;
        foreach (var button in PvpDisplacementCatalog.ExtraButtons(f.Job))
        {
            var id = AdjustJobAction(manager, f.Job, button);
            if (!Dash.CanCloseGap(id, edge, reach, f.Hp, Health(enemy), self.Contains(1345u),
                    escapeRequested, options, near) ||
                f.Now < retryFull.GetValueOrDefault(id) || id == rejectedAction && f.Now < retryRejected ||
                ObjectiveBlocksDash(id) || data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not { IsPvP: true } row ||
                row.ClassJob.RowId != f.Job) continue;
            var spec = PvpDisplacementCatalog.Get(id);
            var target = enemy.GameObjectId;
            var landing = enemy.Position;
            if (spec.FreeAim)
            {
                var ground = spec.Kind == Kind.Ground;
                var range = ground ? Math.Min(spec.Distance, RotationRange((int)spec.Distance)) : spec.Distance + .25f;
                target = ground ? NoDashTarget : player.GameObjectId;
                if (manager->GetActionStatus(ActionType.Action, id, target) != 0 ||
                    !Dash.ApproachPoint(id, origin, enemy.Position, range, out var aim) ||
                    !TryPvpGround(origin, aim, range, out landing) ||
                    !Dash.EntersReach(origin, landing, enemy.Position, player.HitboxRadius + enemy.HitboxRadius, reach) ||
                    !GroundLineClear(landing, enemy.Position)) continue;
            }
            else if (!row.CanTargetHostile || edge > RotationRange((int)spec.Range) ||
                manager->GetActionStatus(ActionType.Action, id, target) is not (0 or 565) ||
                !DashReach(player, id, enemy)) continue;

            if (HoldRiskyDash(player, enemy, id, edge, f.Now, landing) ||
                !DashReady(manager, player, f.Visible, f.Now) || !DuelTargetValid(enemy.GameObjectId) ||
                Preferences.Current.PvpDash != options || AdjustJobAction(manager, f.Job, button) != id ||
                !CanPursue(player, enemy, basic, self) ||
                !spec.FreeAim && !DashUnit(manager, player, id, target, out _) ||
                manager->GetActionStatus(ActionType.Action, id, target) != 0 || ObjectiveBlocksDash(id)) continue;
            if (spec.Kind == Kind.Forward && !FaceDash(manager, player, spec.Kind, landing))
            {
                retryFull[id] = f.Now + 500;
                continue;
            }
            return SubmitMove(manager, player, row, target, origin, landing, f.Now, options, true,
                Health(enemy) <= options.ChaseHp ? "追击" : "突进", f.Focused, false);
        }
        return false;
    }
}
