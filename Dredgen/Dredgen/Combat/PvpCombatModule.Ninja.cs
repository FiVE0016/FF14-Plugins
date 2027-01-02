using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using AttackPass = LocalToolkit.PvpTargetPolicy.AttackPass;
using Nin = LocalToolkit.PvpNinjaPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long nextNinjaLog, nextNinjaSkip;

    private bool NinjaEnabled(uint job) =>
        job == Nin.Job && AutomaticOffense && Preferences.Current.PvpAllSkills && Preferences.Current.PvpNinjaNinjutsu;

    private uint NinjaCombo(ActionManager* manager, ReadOnlySpan<uint> self)
    {
        var step = PvpFullRotation.Step(Nin.Job, manager->Combo.Action, manager->Combo.Timer);
        var current = AdjustJobAction(manager, Nin.Job, step);
        var opener = step == Nin.Spinning ? current : AdjustJobAction(manager, Nin.Job, Nin.Spinning);
        return Nin.ResolveCombo(step, current, opener, self);
    }

    // Check the *parent* again, including Meisui from the shared support pass.
    // A late manual action, expiration or a new lockout can invalidate a child
    // even when GetAdjustedActionId(child) still returns that child.
    private bool NinjaStillReady(ActionManager* manager, uint action)
    {
        var button = Nin.Button(action);
        if (button == 0 && !Nin.ComboAction(action)) return true;
        if (objects.LocalPlayer is not { Address: not 0, IsDead: false } player ||
            player.ClassJob.RowId != Nin.Job) return false;
        Span<uint> buffer = stackalloc uint[64];
        var self = buffer[..CopyStatuses(player, buffer)];
        return Nin.Available(action, self) &&
            (button == 0 ? NinjaCombo(manager, self) : AdjustJobAction(manager, Nin.Job, button)) == action;
    }

    // Count actual contacts, not a 15 m circle around the caster. Stop as
    // soon as the second valid player is found. No second target is selected.
    private bool NinjaAreaReady(Field f, uint action, IBattleChara target, ReadOnlySpan<uint> self)
    {
        if (action == Nin.Huton) return Nin.Shield(f.Hp, f.Focused) && !self.Contains(Nin.HutonShield);
        var fire = action == Nin.Katon;
        if (!fire && (action != Nin.Doton || self.Contains(Nin.DotonField))) return false;
        var radius = fire ? Nin.FireRadius : Nin.EarthRadius;
        var origin = fire ? target.Position : f.Player.Position;
        var refresh = fire && target.StatusList.Any(status => status.StatusId == Nin.KatonDot &&
            status.SourceId == f.Player.EntityId && status.RemainingTime > 3f);
        if (refresh) return SkipNinjaArea(f, action, "本人劫火效果尚余三秒以上");
        Span<uint> buffer = stackalloc uint[64];
        var hits = 0;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { Address: not 0, IsTargetable: true, IsDead: false, CurrentHp: > 0 } other ||
                other.EntityId == f.Player.EntityId || !IsDuelOpponent(other.EntityId)) continue;
            var reach = radius + other.HitboxRadius;
            if (Vector3.DistanceSquared(origin, other.Position) > reach * reach ||
                !ActionManager.CanUseActionOnTarget(Nin.Spinning, (GameObject*)other.Address)) continue;
            var effects = buffer[..CopyEnemyStatuses(other, buffer)];
            if (PvpGuardPolicy.Guarded(effects) || effects.Contains(3180u) ||
                !(PvpMitigation.DamageTaken(action, effects, self) > 0) || !InPvpSight(other)) continue;
            if (Nin.Area(action, ++hits, refresh)) return true;
        }
        return SkipNinjaArea(f, action, "实际范围内可伤害目标不足两人");
    }

    private bool SkipNinjaArea(Field f, uint action, string reason)
    {
        if (Preferences.Current.PvpOffenseDiagnostics && f.Now >= nextNinjaSkip)
        {
            nextNinjaSkip = f.Now + 1500;
            log.Information("[进攻判断] 忍者跳过忍术 {Action}，{Reason}。继续比较其他候选。", action, reason);
        }
        return false;
    }

    // Mudra and Bunshin target self. A newly admitted contact on another
    // floor must pass a real ranged attack check before spending either buff.
    private bool NinjaSetupReach(Field f, IPlayerCharacter enemy, uint action, int range)
    {
        if (Edge(f.Player, enemy) <= range) return true;
        if (!(DirectedEdge(f.Player, enemy) <= range) || enemy.Address == 0 ||
            data.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(action) is not { } row) return false;
        var check = CheckDirected(f.Player, enemy, row);
        TraceRange(f.Now, row, check, "忍术准备");
        return check.Result == PvpAttackRange.Result.Reachable;
    }

    // After Hyosho, do not open a fresh ten-second window if the only
    // apparent alternative is a disabled dash or an empty area spell.
    private bool NinjaAlternate(Field f, ReadOnlySpan<uint> self, bool dash)
    {
        if (Nin.Shield(f.Hp, f.Focused) && !self.Contains(Nin.HutonShield)) return true;
        if (f.Hurt > 0 && !self.Contains(3198u))
        {
            for (var i = -1; i < Math.Min(8, party.Length); i++)
                if (PartyMember(f.Player, i) is { } ally && Health(ally) is > 0 and <= 55 &&
                    Edge(f.Player, ally) <= Math.Min(30, RotationRange(30)) &&
                    !ally.StatusList.Any(s => s.StatusId == 3189u)) return true;
        }
        var preferred = f.SelectedEnemy ?? f.ElixirEnemy;
        var enemy = preferred ?? f.OpenTarget;
        if (enemy != null && dash && !ShouldAvoidEngage && !self.Contains(1345u))
        {
            var edge = Edge(f.Player, enemy);
            if (edge <= RotationRange(20) &&
                AutoDashMovement(Nin.Raiju, edge, f.Hp, Health(enemy), false, Preferences.Current.PvpDash))
                return true;
        }
        var fire = preferred ?? f.AttackOpenTarget;
        return fire != null && NinjaSetupReach(f, fire, Nin.Katon, RotationRange(20)) &&
                NinjaAreaReady(f, Nin.Katon, fire, self) ||
            enemy != null && f.Distance <= Nin.EarthRadius && NinjaAreaReady(f, Nin.Doton, enemy, self);
    }

    private int NinjaActions(ActionManager* manager, Field f, ReadOnlySpan<uint> self, Span<uint> actions, bool resource = false)
    {
        var active = self.Contains(Nin.ThreeMudra);
        var cfg = Preferences.Current;
        var dash = !resource && AllowsOffensiveDash(Nin.Raiju) && !ShouldAvoidEngage && !self.Contains(1345u);
        var range = Math.Min(20, RotationRange(20));
        var reach = !active && (resource ? f.Distance <= range : f.OpenTarget != null && Edge(f.Player, f.OpenTarget) <= range ||
            f.AttackOpenTarget is { } target && NinjaSetupReach(f, target, Nin.Shuriken, range));
        var weave = f.Gcd == 0 || PvpAbilityPolicy.Weave(f.Gcd);
        var buttons = new Nin.Buttons(NinjaCombo(manager, self), AdjustJobAction(manager, Nin.Job, Nin.Shuriken),
            AdjustJobAction(manager, Nin.Job, Nin.Mudra), AdjustJobAction(manager, Nin.Job, Nin.Dokumori),
            AdjustJobAction(manager, Nin.Job, Nin.Bunshin), active ? AdjustJobAction(manager, Nin.Job, Nin.Shukuchi) : 0);
        var alternate = !resource && !active && reach && weave && cfg.PvpAutoAbilities && self.Contains(3194u) &&
            buttons.Signs == Nin.Mudra && manager->GetActionStatus(ActionType.Action, Nin.Mudra, f.Player.GameObjectId) == 0 &&
            NinjaAlternate(f, self, dash);
        uint? charges = active || ActionManager.MemberFunctionPointers.GetCurrentCharges == null
            ? null : manager->GetCurrentCharges(Nin.Shuriken);
        // Under Three Mudra the melee flag controls only the self-centred Doton.
        // Otherwise it offers the melee chain to Choose for native validation.
        var melee = (active ? f.Distance : f.AttackDistance) <= RotationRange(5);
        var window = new Nin.Window(f.Hp, f.Focused, melee, reach,
            cfg.PvpAutoAbilities, dash, weave, charges, alternate);
        var n = Nin.Order(actions, self, window, buttons);
        if (active && f.Gcd == 0 && cfg.PvpOffenseDiagnostics && f.Now >= nextNinjaLog)
        {
            nextNinjaLog = f.Now + 1500;
            var locked = 0u;
            foreach (var status in self)
                if (status is >= 3193 and <= 3198) { locked = status; break; }
            log.Information("[进攻判断] 忍者三印，禁用状态 {Lock}，风魔键 {Throw}，连段键 {Chain}，体力 {Hp}%，受压 {Focus}，候选顺序 {Order}。仍须通过选敌和提交复核，非游戏确认。",
                locked, buttons.Throw, buttons.Combo, f.Hp, f.Focused, string.Join("、", actions[..n].ToArray()));
        }
        return n;
    }

    private bool TryNinjaButtons(ActionManager* manager, Field f, ReadOnlySpan<uint> self,
        ReadOnlySpan<uint> actions, AttackPass pass)
    {
        foreach (var id in actions)
        {
            if (TryOffensiveButton(manager, f, self, id, pass: pass) || waitingForTurn) return true;
        }
        return false;
    }
}
