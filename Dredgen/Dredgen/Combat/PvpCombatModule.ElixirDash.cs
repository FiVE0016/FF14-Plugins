using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using Skill = Lumina.Excel.Sheets.Action;
using Dash = LocalToolkit.PvpDisplacementPolicy;
using Kind = LocalToolkit.PvpDisplacementKind;

namespace LocalToolkit;

internal static class PvpElixirDash
{
    // Only a ground skill can shorten its stride. For a backwards leap the
    // destination still points at the drinker; FaceDash reverses the facing.
    internal static bool Aim(uint id, Vector3 origin, Vector3 enemy, float maxGround,
        float angleDegrees, out Vector3 aim)
    {
        aim = default;
        var spec = PvpDisplacementCatalog.Get(id);
        if (!spec.FreeAim || !(MathF.Abs(angleDegrees) <= 60)) return false;
        var delta = enemy - origin;
        delta.Y = 0;
        var gap = delta.Length();
        if (!(gap > .1f && float.IsFinite(gap))) return false;
        var (sin, cos) = MathF.SinCos(angleDegrees * (MathF.PI / 180));
        var step = spec.Kind == Kind.Ground
            ? Math.Min(gap * cos, Math.Min(spec.Distance, maxGround) - .25f) : spec.Distance;
        if (!(step > 0 && step * cos <= gap + .001f && step < 2 * gap * cos)) return false;
        aim = origin + (delta * cos + new Vector3(-delta.Z, 0, delta.X) * sin) * (step / gap);
        return float.IsFinite(aim.LengthSquared());
    }

    // Reject wrong-way and through-target jumps even if a long ranged attack
    // would be in range on the far side. Include height in the actual reach.
    private static bool Advances(Vector3 origin, Vector3 landing, Vector3 enemy, float radii, float reach)
    {
        var to = new Vector2(enemy.X - origin.X, enemy.Z - origin.Z);
        var move = new Vector2(landing.X - origin.X, landing.Z - origin.Z);
        var along = Vector2.Dot(move, to);
        return radii >= 0 && reach > 0 && float.IsFinite(radii + reach) &&
            along > 0 && along <= to.LengthSquared() + .001f && move.LengthSquared() < 2 * along &&
            float.IsFinite(Vector3.DistanceSquared(origin, enemy)) &&
            Vector3.DistanceSquared(landing, enemy) < Vector3.DistanceSquared(origin, enemy);
    }

    internal static bool Landing(Vector3 origin, Vector3 landing, Vector3 enemy, float radii, float reach) =>
        Advances(origin, landing, enemy, radii, reach) && Dash.EntersReach(origin, landing, enemy, radii, reach);

    internal static bool CanClose(Vector3 origin, Vector3 landing, Vector3 enemy, float radii, float reach,
        float secondsLeft)
    {
        if (!(secondsLeft > 0 && float.IsFinite(secondsLeft)) ||
            !Advances(origin, landing, enemy, radii, reach)) return false;
        var remaining = Vector3.Distance(landing, enemy);
        if (remaining <= radii + reach) return true;
        // Leave time for the jump and first hit. Never spend an ally jump
        // on this estimate; those require an actual in-range destination.
        return Vector3.Distance(origin, enemy) - remaining >= 4 &&
            remaining - radii - reach <= (secondsLeft - .75f) * 6;
    }
}

internal sealed unsafe partial class PvpCombatModule
{
    private readonly record struct ElixirDashContext(IPlayerCharacter Player, IPlayerCharacter Drinker,
        ulong Visible, long Now, uint Job, float Reach, PvpDashSettings Options)
    {
        internal float Radii => Player.HitboxRadius + Drinker.HitboxRadius;
        internal float SecondsLeft => Drinker.TotalCastTime - Drinker.CurrentCastTime;
    }

    private bool TryElixirDash(ActionManager* manager, IPlayerCharacter player, IPlayerCharacter drinker,
        ulong visible, long now, ReadOnlySpan<uint> self)
    {
        var job = player.ClassJob.RowId;
        var options = Preferences.Current.PvpDash;
        if (previewing || !InPvpFight || !options.Damage || escapeRequested ||
            !DashReady(manager, player, visible, now) || PvpAbilityPolicy.Incapacitated(self) ||
            !DrinkingElixir(drinker) || !IsDashEnemy(player, drinker.GameObjectId) ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(PvpTargetPolicy.BasicAttack(job)) is not { IsPvP: true } basic ||
            !GuardAllowsAction(basic.RowId, drinker.GameObjectId)) return false;
        var hp = Health(player);
        var otherHp = Health(drinker);
        if (hp <= options.DangerHp && otherHp > options.FinishHp) return false;
        var c = new ElixirDashContext(player, drinker, visible, now, job,
            Math.Min(basic.Range, RotationRange(basic.Range)), options);
        var bound = self.Contains(1345u);

        // A hostile jump which hits the actual caster is preferable to
        // spending a general movement cooldown and then attacking.
        if (!bound)
        {
            foreach (var root in PvpFullRotation.Buttons(job))
            {
                if (PvpDisplacementCatalog.Get(root).Kind != Kind.Enemy) continue;
                if (TryElixirMove(manager, c, root, AdjustJobAction(manager, job, root), false) ||
                    waitingForTurn) return true;
            }
            if (job == PvpNinjaPolicy.Job &&
                (TryElixirMove(manager, c, 0, NinjaCombo(manager, self), false) || waitingForTurn)) return true;
        }
        foreach (var root in PvpDisplacementCatalog.ExtraButtons(job))
        {
            var id = AdjustJobAction(manager, job, root);
            var spec = PvpDisplacementCatalog.Get(id);
            // Enemy-anchored backsteps always move away from the caster.
            if (!spec.IsMovement || spec.Kind == Kind.Backstep || bound && id != 29494) continue;
            if ((spec.FreeAim || spec.Kind == Kind.Return || PvpDisplacementCatalog.DualTarget(id)) &&
                (TryElixirMove(manager, c, root, id, false) || waitingForTurn)) return true;
            if (spec.Kind is Kind.Ally or Kind.Protect && TryElixirMove(manager, c, root, id, true)) return true;
        }
        return false;
    }

    private bool TryElixirMove(ActionManager* manager, ElixirDashContext c, uint root, uint id, bool ally)
    {
        var spec = PvpDisplacementCatalog.Get(id);
        var (player, drinker, visible, now, job, reach, options) = c;
        if (!spec.IsMovement || spec.Kind == Kind.Backstep || !options.Allows(id) ||
            PvpAllLimits.IsLimit(id) || id == 29516 || ObjectiveBlocksDash(id) ||
            now < retryFull.GetValueOrDefault(id) || id == rejectedAction && now < retryRejected ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not { IsPvP: true } row ||
            row.ClassJob.RowId != job || row.ActionCategory.RowId is not (2 or 3 or 4) ||
            (row.CooldownGroup == 58 || row.AdditionalCooldownGroup == 58) && GcdRemaining(manager) > 0 ||
            warriorTiming.HoldGcd(now, id) || job == PvpSagePolicy.Job && !SageAllowed(id)) return false;
        var origin = player.Position;
        var edge = Edge(player, drinker);
        var victim = drinker.GameObjectId;
        var target = victim;
        var landing = drinker.Position;
        var direct = !ally && !spec.FreeAim && spec.Kind != Kind.Return;
        var aimed = spec.Kind is Kind.Forward or Kind.Backward;
        PvpTargetRetry.Aim aim = default;
        if (direct)
        {
            if (!row.CanTargetHostile || row.TargetArea || edge > Math.Min(spec.Range, RotationRange(row.Range)) ||
                spec.Kind == Kind.Enemy && !AutoDashMovement(id, edge, Health(player), Health(drinker), false, options) ||
                manager->GetActionStatus(ActionType.Action, id, victim) is not (0 or 565) ||
                Choose(player, row, victim, true, only: victim, fullAttack: true, elixirOnly: true)?.GameObjectId != victim ||
                !DashUnit(manager, player, id, victim, out _) || !GuardAllowsAction(id, victim) ||
                !GuardianLinkFor(player, id, true).Allows(origin, landing, c.Radii) ||
                !PrepareAttack(row, victim, now, out aim)) return false;
        }
        else if (ally)
        {
            if (!ElixirAlly(manager, c, id, spec, out target, out landing) ||
                !DashUnit(manager, player, id, target, out var unit, true) ||
                unit is not IPlayerCharacter friend || !ElixirAllyEligible(c, id, friend)) return false;
            landing = friend.Position;
        }
        else if (spec.Kind == Kind.Return)
        {
            target = NoDashTarget;
            if (!departure.Allows(id, player.EntityId, client.TerritoryType, job, options, now) ||
                !TryPvpGround(origin, departure.Position, spec.Range, out landing) ||
                Vector3.DistanceSquared(landing, departure.Position) > 1) return false;
            landing = departure.Position;
        }
        else
        {
            target = aimed ? player.GameObjectId : NoDashTarget;
            if (manager->GetActionStatus(ActionType.Action, id, target) != 0 ||
                !ElixirPoint(c, spec, id, out landing)) return false;
        }
        if (!DashReady(manager, player, visible, now) || player.ClassJob.RowId != job ||
            Preferences.Current.PvpDash != options || !DuelTargetValid(victim) ||
            !IsDashEnemy(player, victim) || !DrinkingElixir(drinker) ||
            root != 0 && AdjustJobAction(manager, job, root) != id ||
            job == PvpNinjaPolicy.Job && !NinjaStillReady(manager, id) ||
            ObjectiveBlocksDash(id) || manager->GetActionStatus(ActionType.Action, id, target) != 0 ||
            HoldRiskyDash(player, drinker, id, edge, now, landing) || LiveKuzushi(player, true, landing)) return false;
        if (aimed)
        {
            if (!FaceDash(manager, player, spec.Kind, landing)) return false;
            // Auto-face has a small angular tolerance. Check where the current
            // heading will really land, particularly beside narrow cover.
            var (sin, cos) = MathF.SinCos(player.Rotation);
            var stride = spec.Kind == Kind.Backward ? -spec.Distance : spec.Distance;
            var destination = origin + new Vector3(sin, 0, cos) * stride;
            if (!TryPvpGround(origin, destination, spec.Distance + .25f, out landing) ||
                HoldRiskyDash(player, drinker, id, edge, now, landing) || LiveKuzushi(player, true, landing)) return false;
        }
        if (!direct && (!PvpElixirDash.CanClose(origin, landing, drinker.Position, c.Radii, reach, c.SecondsLeft) ||
            !GroundLineClear(landing, drinker.Position))) return false;
        StopElixirRoute();
        if (!DrinkingElixir(drinker) || !DashReady(manager, player, visible, now) ||
            YieldPursuitMovement(manager)) return false;
        return SubmitMove(manager, player, row, target, origin, landing, now, options,
            true, "打断圣灵药", false, false, aim, pursuing: true);
    }

    private bool ElixirPoint(ElixirDashContext c, PvpDisplacementSpec spec, uint id, out Vector3 landing)
    {
        var origin = c.Player.Position;
        var enemy = c.Drinker.Position;
        var range = spec.Kind == Kind.Ground
            ? Math.Min(spec.Distance, RotationRange((int)spec.Distance)) : spec.Distance + .25f;
        ReadOnlySpan<float> bearings = [0, 10, -10, 20, -20, 30, -30, 45, -45, 60, -60];
        foreach (var angle in bearings)
        {
            if (PvpElixirDash.Aim(id, origin, enemy, range, angle, out var point) &&
                TryPvpGround(origin, point, range, out landing) &&
                PvpElixirDash.CanClose(origin, landing, enemy, c.Radii, c.Reach, c.SecondsLeft) &&
                GroundLineClear(landing, enemy) &&
                !HoldRiskyDash(c.Player, c.Drinker, id, Edge(c.Player, c.Drinker), c.Now, landing)) return true;
        }
        landing = default;
        return false;
    }

    private bool ElixirAllyEligible(ElixirDashContext c, uint id, IPlayerCharacter friend)
    {
        if (friend is not { Address: not 0, IsTargetable: true, IsDead: false, CurrentHp: > 0 } ||
            friend.EntityId == c.Player.EntityId || !Dash.HasTarget(friend.GameObjectId) ||
            ActionManager.MemberFunctionPointers.ClassifyTarget == null ||
            ActionManager.ClassifyTarget((Character*)friend.Address) == ActionManager.TargetCategory.Enemy ||
            id == PvpPaladinPolicy.Guardian && (!InParty(friend) ||
                !Dash.Rescue(Health(c.Player), Health(friend), c.Options))) return false;
        var origin = c.Player.Position;
        var enemy = c.Drinker.Position;
        var point = friend.Position;
        // Unit jumps may stop at contact, short of the ally's exact centre.
        var back = origin - point;
        var contact = point + back * Math.Min(1f, (c.Player.HitboxRadius + friend.HitboxRadius) /
            Math.Max(.01f, back.Length()));
        return PvpElixirDash.Landing(origin, point, enemy, c.Radii, c.Reach) &&
            PvpElixirDash.Landing(origin, contact, enemy, c.Radii, c.Reach) &&
            GroundLineClear(point, enemy) && GroundLineClear(contact, enemy) &&
            !HoldRiskyDash(c.Player, c.Drinker, id, Edge(c.Player, c.Drinker), c.Now, point);
    }

    private bool ElixirAlly(ActionManager* manager, ElixirDashContext c, uint id, PvpDisplacementSpec spec,
        out ulong target, out Vector3 landing)
    {
        target = 0;
        landing = default;
        if (DuelBlocksPractice || !c.Options.Ally) return false;
        // Guardian also intercepts damage. Never trade an existing link or
        // jump onto an enemy's locked target just to borrow their position.
        Span<ulong> locks = stackalloc ulong[MaxDashContacts];
        var count = 0;
        if (id == PvpPaladinPolicy.Guardian)
        {
            if (GuardianLinkFor(c.Player, PvpPaladinPolicy.Intervene, true).Required) return false;
            Span<Vector3> enemies = stackalloc Vector3[MaxDashContacts];
            count = DashThreats(c.Player, enemies, out _, enemyLocks: locks);
        }
        var range = Math.Min(spec.Range, RotationRange((int)spec.Range));
        var best = float.PositiveInfinity;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { Address: not 0 } ally || !(Edge(c.Player, ally) <= range) ||
                locks[..count].Contains(ally.GameObjectId) || !ElixirAllyEligible(c, id, ally) ||
                !DashReach(c.Player, id, ally, escaping: true) ||
                manager->GetActionStatus(ActionType.Action, id, ally.GameObjectId) is not (0 or 565)) continue;
            var after = Vector3.DistanceSquared(ally.Position, c.Drinker.Position);
            if (!(after < best)) continue;
            best = after;
            target = ally.GameObjectId;
            landing = ally.Position;
        }
        return target != 0;
    }
}
