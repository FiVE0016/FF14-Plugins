using System.Numerics;

namespace LocalToolkit;

internal enum SprintChoice { Travel, Gap, Retreat, AttackSoon, Obstructed, BriefGap, Cooldown }

// Observations only. A decision never grants permission to submit an action.
internal sealed class PvpSprintWindow
{
    internal const int GraceMs = 150;
    private long since, previous, gapSince, gapPrevious;
    private bool blocked, inGap;
    private long sampleAt;
    private Vector2 point, delta;
    private bool sampled;
    private uint job;
    private bool manualCancel;

    internal void Reset() => blocked = inGap = false;
    internal void Clear()
    {
        Reset();
        manualCancel = sampled = false;
        delta = default;
    }

    // Keep a deliberate manual toggle off until the player stops moving.
    internal void CancelByHand() => manualCancel = true;
    internal bool ManualCancel => manualCancel;

    // Sample the player's own horizontal movement, never the camera, facing,
    // or a change in enemy distance caused by the opponent moving.
    internal void Sample(long now, uint currentJob, Vector3 position, bool moving)
    {
        var here = new Vector2(position.X, position.Z);
        if (!moving || !float.IsFinite(here.LengthSquared()))
        {
            Clear();
            return;
        }
        var elapsed = now - sampleAt;
        var step = here - point;
        var maxDistance = .25f + .012f * elapsed;
        if (!sampled || currentJob != job || elapsed is <= 0 or > 250 ||
            step.LengthSquared() > maxDistance * maxDistance)
        {
            Reset();
            delta = default;
        }
        else delta = step;
        point = here;
        sampled = true;
        job = currentJob;
        sampleAt = now;
    }

    internal bool AwayFrom(Vector3 enemy)
    {
        var away = point - new Vector2(enemy.X, enemy.Z);
        var d2 = away.LengthSquared();
        var length2 = delta.LengthSquared();
        // Ignore jitter, strafing, teleports and crossing through the enemy.
        return d2 is >= .25f and <= 900 && length2 >= .04f &&
            Vector2.Dot(delta, away) >= .55f * MathF.Sqrt(length2 * d2) &&
            Vector2.Dot(delta, away - delta) > 0;
    }

    internal bool Approaching(Vector3 enemy)
    {
        var toward = new Vector2(enemy.X, enemy.Z) - point;
        var d2 = toward.LengthSquared();
        var length2 = delta.LengthSquared();
        return d2 >= .25f && length2 >= .04f &&
            Vector2.Dot(delta, toward) >= .55f * MathF.Sqrt(length2 * d2);
    }

    // Require consecutive probes. An open path never inherits an old delay.
    internal bool Ready(long now, bool obstructed)
    {
        if (!obstructed)
        {
            blocked = false;
            return true;
        }
        if (!blocked || now < previous || now - previous > 250) since = now;
        previous = now;
        blocked = true;
        return now - since >= GraceMs;
    }

    internal SprintChoice Decide(long now, bool obstructed, bool reachable, bool nearReach,
        bool attackReady, float gcd, bool retreat)
    {
        if (!reachable) inGap = false;
        if (!Ready(now, !reachable && obstructed)) return SprintChoice.Obstructed;
        // CN 29057 shares group 58. Observe movement and obstruction during
        // recast, but never spend the shared cooldown ahead of an attack.
        if (reachable && attackReady || nearReach && !retreat)
        {
            inGap = false;
            return SprintChoice.AttackSoon;
        }
        if (reachable)
        {
            if (!inGap || now < gapPrevious || now - gapPrevious > 250) gapSince = now;
            gapPrevious = now;
            inGap = true;
        }
        if (!float.IsFinite(gcd) || gcd != 0) return SprintChoice.Cooldown;
        if (retreat) return SprintChoice.Retreat;
        if (!reachable) return SprintChoice.Travel;
        return now - gapSince >= 200 ? SprintChoice.Gap : SprintChoice.BriefGap;
    }
}
