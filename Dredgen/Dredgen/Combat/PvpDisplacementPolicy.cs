using System.Numerics;
using Kind = LocalToolkit.PvpDisplacementKind;

namespace LocalToolkit;

internal static class PvpDisplacementPolicy
{
    internal const float Nearby = 30;
    // Only the defensive pass can attest to an escape and must still check
    // its landing. A protection button can have either purpose (e.g. Guardian).
    internal static bool ObjectiveAllows(uint action, bool holding, bool escape = false,
        Kind use = Kind.None, bool affectsPosition = false)
    {
        if (!holding) return true;
        var kind = PvpDisplacementCatalog.Get(action).Kind;
        if (kind == Kind.None) return !affectsPosition;
        if (kind == Kind.Enemy) return false;
        if (!escape) return false;
        return kind == Kind.Protect ? use == Kind.Ally : use == kind;
    }

    internal static bool Backstep(uint id, Vector3 origin, Vector3 target, out Vector3 landing)
    {
        landing = default;
        return PvpFullRotation.Retreat(id) && AimAt(origin, 2 * origin - target,
            PvpDisplacementCatalog.Get(id).Distance, out landing);
    }

    internal static bool HasTarget(ulong id) => id is not (0 or 0xE0000000);

    // Soft targeting (e.g. gamepad) takes precedence over the persistent target.
    // An implicit self ID on a directional button is not a manual selection.
    internal static ulong Pinned(ulong soft, ulong visible, ulong requested, ulong player) =>
        HasTarget(soft) ? soft : HasTarget(visible) ? visible :
        HasTarget(requested) && requested != player ? requested : 0;

    internal static bool AllowsTarget(ulong pinned, ulong candidate) =>
        HasTarget(candidate) && (!HasTarget(pinned) || pinned == candidate);

    internal readonly record struct Intent(uint Action, uint Owner, uint Zone, ulong Pinned, ulong Target, long Until)
    {
        internal bool Active(uint owner, uint zone, long now) =>
            Action != 0 && Owner == owner && Zone == zone && now <= Until;

        internal bool Accepts(ulong selected, ulong executing) => Target != 0
            ? Target == executing && AllowsTarget(selected, executing)
            : !HasTarget(selected) || selected == Pinned;
    }

    internal static bool CheckGuard(bool routing, bool pinned, bool manualGuard, bool autoGuard) =>
        routing && pinned ? manualGuard : autoGuard || routing && manualGuard;

    // Support and directional moves have their own pass. They must never slip
    // through the offensive, combo or ordinary healer paths after a replacement.
    internal static bool OffensivePass(uint id, bool enabled, PvpDashSettings? options = null, bool escaping = false) =>
        PvpDisplacementCatalog.Get(id).Kind switch
    {
        Kind.None => true,
        Kind.Enemy => enabled && (!escaping || PvpAllLimits.IsLimit(id) || id == 29516) &&
            (options ?? PvpDashSettings.Default).Allows(id),
        _ => false,
    };

    internal static bool CasterChase(bool combat, bool full, int targetHp, PvpDashSettings s) =>
        combat && full && targetHp > 0 && targetHp <= s.ChaseHp;

    // A shared travel button is worth spending only when the next attack
    // gains reach. Enemy-only attacks still keep their job-specific conditions.
    internal static bool CanCloseGap(uint id, float edge, float reach, int hp, int targetHp, bool bound,
        bool escaping, PvpDashSettings s, float near)
    {
        if (!PvpDisplacementCatalog.CanClose(id) || !s.Damage || escaping || bound ||
            !(reach > 0 && edge > Math.Max(reach, near) && float.IsFinite(edge)) ||
            hp <= 0 || targetHp <= 0 || hp <= s.DangerHp && targetHp > s.FinishHp ||
            hp < s.AdvanceHp && targetHp > s.ChaseHp) return false;
        var spec = PvpDisplacementCatalog.Get(id);
        return spec.FreeAim ? edge <= spec.Distance + reach : edge <= spec.Range;
    }

    // Directional moves travel the full distance. Do not pass a target or
    // project onto a lower floor merely because the horizontal gap is small.
    internal static bool ApproachPoint(uint id, Vector3 origin, Vector3 enemy, float maxGround, out Vector3 aim)
    {
        aim = default;
        var spec = PvpDisplacementCatalog.Get(id);
        if (spec.Kind is not (Kind.Forward or Kind.Ground)) return false;
        var delta = enemy - origin;
        var gap = new Vector2(delta.X, delta.Z).Length();
        if (spec.Kind == Kind.Forward && gap < spec.Distance) return false;
        var step = spec.Kind == Kind.Ground ? Math.Min(gap, Math.Min(maxGround, spec.Distance) - .25f) : spec.Distance;
        return AimAt(origin, enemy, step, out aim);
    }

    internal static bool EntersReach(Vector3 origin, Vector3 landing, Vector3 enemy, float radii, float reach)
    {
        var after = Vector3.Distance(landing, enemy);
        return after < Vector3.Distance(origin, enemy) && after <= radii + reach;
    }

    internal static PvpTargetPolicy.Rank EnemyRank(uint currentHp, float edge, ulong id) =>
        new(currentHp, false, edge, id);

    internal static bool Rescue(int hp, int allyHp, PvpDashSettings? options = null)
    {
        var s = options ?? PvpDashSettings.Default;
        return s.Protect && hp >= s.ProtectSelfHp && allyHp > 0 && allyHp <= s.ProtectAllyHp;
    }

    // Resolve one purpose before looking for a target. A failed escape must
    // never retry the same button as a rescue into the enemy group.
    internal static Kind DefensiveUse(uint id, bool escape, bool retreat, PvpDashSettings options)
    {
        var kind = PvpDisplacementCatalog.Get(id).Kind;
        if (kind is Kind.None or Kind.Enemy) return Kind.None;
        if (kind == Kind.Protect)
        {
            if (escape && options.Ally) return Kind.Ally;
            return !retreat && options.Protect ? Kind.Protect : Kind.None;
        }
        return escape && options.Allows(id) ? kind : Kind.None;
    }

    internal static bool Escape(uint id, int hp, bool focused, bool bound, bool heavy, float nearest,
        bool retreat = false, PvpDashSettings? options = null, float? threatRange = null, float? escapeRange = null)
    {
        var s = options ?? PvpDashSettings.Default;
        return hp > 0 && (!bound || id == 29494) && nearest >= 0 &&
            nearest <= Math.Min(threatRange ?? s.ThreatRange, escapeRange ?? s.EscapeRange) &&
            (s.EscapeLow && hp <= (id == 29700 ? s.RetreatHp : s.EscapeHp) || s.EscapeFocus && focused || s.EscapeRetreat && retreat ||
             s.EscapeControl && id == 29494 && (bound || heavy));
    }

    internal static bool AimAt(Vector3 origin, Vector3 target, float distance, out Vector3 point)
    {
        var delta = target - origin;
        delta.Y = 0;
        point = default;
        if (!(delta.LengthSquared() >= .01f) || !float.IsFinite(delta.LengthSquared()) ||
            !(distance > 0 && float.IsFinite(distance))) return false;
        point = origin + Vector3.Normalize(delta) * distance;
        return true;
    }

    internal static Vector3 FacePoint(Kind kind, Vector3 origin, Vector3 landing) =>
        kind == Kind.Backward ? 2 * origin - landing : landing;

    internal static bool Faces(Vector3 origin, Vector3 face, float rotation)
    {
        var direction = new Vector2(face.X - origin.X, face.Z - origin.Z);
        return Vector2.Dot(direction, new Vector2(MathF.Sin(rotation), MathF.Cos(rotation))) >
            .995f * direction.Length();
    }

    // Use an observed departure only to judge whether a native return can
    // improve both distances. Never send a guessed position as a destination.
    internal static bool Safer(Vector3 origin, Vector3 landing, ReadOnlySpan<Vector3> enemies, float gain = 1)
    {
        if (enemies.IsEmpty) return false;
        var before = float.PositiveInfinity;
        var after = float.PositiveInfinity;
        double balance = 0;
        foreach (var enemy in enemies)
        {
            var a = new Vector2(origin.X - enemy.X, origin.Z - enemy.Z).Length();
            var b = new Vector2(landing.X - enemy.X, landing.Z - enemy.Z).Length();
            before = Math.Min(before, a);
            after = Math.Min(after, b);
            balance += b - a;
        }
        return after > before + gain && balance > 0;
    }
}
