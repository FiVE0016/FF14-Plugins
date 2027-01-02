using System.Numerics;

namespace LocalToolkit;

// This policy never steers movement. The caller supplies the distance to the
// first clear point on the active BMR segment, not the final DPS destination.
internal static class EvadePolicy
{
    internal enum Intent { Walk, Prefer, Urgent, Return }

    internal static bool ReturnTarget(ulong offer, ulong selected, ulong locked, ulong hit, bool confirmed) =>
        offer is > 0 and < uint.MaxValue and not 0xE0000000 && offer == hit &&
        (selected == offer || selected is 0 or 0xE0000000 && confirmed) && (locked == 0 || locked == offer);

    // An ordinary walk may have unlimited slack or no ETA. Compare time to the
    // first point in melee reach, never the time to reach the enemy's centre.
    internal static bool ReturnUseful(Vector2 from, Vector2 landing, Vector2 goal, float speed, float gap,
        out float walk)
    {
        var leg = goal - from;
        var dash = landing - from;
        var length = dash.Length();
        walk = 0;
        if (!(speed is > 0 and <= 30) || !(gap is > 3 and <= 30) || !(length is > 0 and <= 30) ||
            !(leg.Length() is > .3f and < 80) || Vector2.Dot(dash, leg) < .9f * length * leg.Length() ||
            Vector2.DistanceSquared(landing, goal) > 3.25f * 3.25f) return false;
        walk = Math.Min(gap - 3, leg.Length()) / speed;
        return walk >= .18f + length / 42f + .30f;
    }

    internal static Intent Decide(bool prefer, float due, float leeway, float walk, float frameAge)
    {
        if (!float.IsFinite(due) || !float.IsFinite(leeway) || !float.IsFinite(walk) ||
            !(walk > 0 && walk < 60) || !(due >= 0 && due <= 60) || !(frameAge >= 0 && frameAge <= .12f))
            return Intent.Walk;
        // Leeway is already reduced by BMR. Never equate a zero by itself with
        // a failed walk. An active persistent voidzone has no future deadline.
        if (due > 0 && leeway <= 0 && walk >= due - frameAge) return Intent.Urgent;
        return prefer ? Intent.Prefer : Intent.Walk;
    }

    internal static bool Useful(Vector2 from, Vector2 to, Vector2 goal, float speed, float walk, float remaining)
    {
        var delta = to - from;
        var motion = goal - from;
        var distance = delta.Length();
        if (!(distance is >= 1.5f and <= 30f) || !(motion.LengthSquared() > .09f) ||
            !(speed is > 0 and <= 30) || !(remaining >= 0) || !(walk > 0)) return false;
        // Favor the side chosen by BMR. Reject moving away or across the arena
        // for a marginal time saving. Keep a conservative request/travel budget.
        var along = Vector2.Dot(delta, Vector2.Normalize(motion));
        var arrival = .18f + distance / 42f;
        return along >= .68f * distance && walk > arrival &&
            (remaining == 0 || remaining >= arrival) &&
            distance <= Math.Max(15.1f, motion.Length() + 5);
    }

    internal static bool MayAct(bool manual, bool casting, bool locked, bool queued, bool targeting, bool busy,
        long now, long blockedUntil) =>
        !manual && !casting && !locked && !queued && !targeting && !busy && now >= blockedUntil;

    internal static bool Fresh(long stamp, long now) => stamp > 0 && now - stamp is >= 0 and <= 120;

    internal static bool Receipt(uint player, uint sender, uint action, uint observed, uint request, uint sequence) =>
        player != 0 && player == sender && action != 0 && action == observed && request != 0 && sequence == request;

    internal static bool Sprint(Intent intent, bool enabled, float walk, float remaining) =>
        enabled && intent == Intent.Urgent && walk > .45f && remaining > .25f;
}
