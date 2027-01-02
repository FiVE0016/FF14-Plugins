using System.Numerics;

namespace LocalToolkit;

// A heal can erase recent HP loss while the same attackers are still in contact.
// Only actual Guard status opens this window, never a local request or a failed use.
internal struct PvpEngagePressure
{
    private long lastGuard, lastGroup, sampled;
    internal int Locks { get; private set; }
    internal int Hits { get; private set; }

    internal void Observe(long now, bool guarded, int locks, int hits)
    {
        if (now - sampled is < 0 or > 350) this = default;
        sampled = now;
        if (guarded) lastGuard = now;
        if (locks < 2 || hits < 2) return;
        lastGroup = now;
        Locks = locks;
        Hits = hits;
    }

    internal bool Active(long now) => lastGuard > 0 && lastGroup > 0 && now - sampled is >= 0 and <= 300 &&
        now - lastGuard is >= 0 and <= 5000 && now - lastGroup is >= 0 and <= 1100;

    internal readonly record struct Site(int Enemies, int Allies);

    internal bool Hold(long now, uint action, float edge, Vector2 here, Vector2 there, uint target,
        ReadOnlySpan<PvpAwareness.Contact> contacts, out Site current, out Site landing)
    {
        current = landing = default;
        if (!Active(now) || !(edge > 5) || !float.IsFinite(edge) || target == 0 ||
            !PvpDisplacementCatalog.CanAdvance(action) || action == 29516 ||
            PvpAllLimits.IsLimit(action)) return false;
        // A directional/ground landing may still be far from the pursued
        // target. Count the crowd at the landing, not around that target.
        var freeAim = PvpDisplacementCatalog.Get(action).FreeAim;
        int from = 0, to = 0, nearFriends = 0, farFriends = 0;
        var seen = false;
        foreach (ref readonly var c in contacts)
        {
            if (c.Hp <= 0 || MathF.Abs(c.HeightDelta) > 5) continue;
            var pos = new Vector2(c.X, c.Z);
            if (c.Enemy)
            {
                if (Vector2.DistanceSquared(pos, here) <= 25) ++from;
                if (freeAim && c.Id == target) seen = true;
                if (Vector2.DistanceSquared(pos, there) > 25) continue;
                ++to;
                seen |= c.Id == target;
            }
            else
            {
                if (Vector2.DistanceSquared(pos, here) <= 64) ++nearFriends;
                if (Vector2.DistanceSquared(pos, there) <= 64) ++farFriends;
            }
        }
        current = new(from, nearFriends);
        landing = new(to, farFriends);
        return seen && to >= 2 && to > farFriends && to - farFriends > from - nearFriends;
    }
}
