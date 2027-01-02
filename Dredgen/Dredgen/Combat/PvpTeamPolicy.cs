namespace LocalToolkit;

// A snapshot of observed events only. Never infer an enemy input or an exact remaining cooldown.
internal static class PvpTeamPolicy
{
    internal readonly record struct Evidence(int Aiming, int Striking, float GuardAgo, float PurifyAgo, float LimitAgo);
    internal const int RecentMs = 1350;
    internal const int StaleMs = 350;
    internal const int AfterHitMs = 1250;

    internal static int Team(int votes, Evidence seen, bool risky)
    {
        if (risky) return 0;
        // The same person's last strike and their current target are correlated.
        // One idle target, or several hits by one player, cannot create a group.
        var hits = Math.Clamp(Math.Max(votes, seen.Striking), 0, 4);
        var locks = Math.Clamp(seen.Aiming, 0, 4);
        if (hits == 0) return locks >= 2 ? 1 : 0;
        return hits * 4 + Math.Min(2, locks);
    }

    internal static int Opening(Evidence seen, uint mp, uint maxMp, double hp, bool blocked)
    {
        if (blocked || !(hp > 0 && hp <= 50000) || maxMp == 0 || mp > maxMp) return 0;
        // A witnessed use matters only briefly. Unknown measurements never grant an advantage.
        var guard = seen.GuardAgo is >= 4 and <= 18;
        var cleanse = seen.PurifyAgo is >= 2 and <= 4;
        var spent = seen.LimitAgo is > 0 and <= 10;
        return (mp < 2000 ? 4 : mp < 4000 ? 1 : 0) + (guard ? 3 : 0) +
            (cleanse ? 1 : 0) + (spent ? 1 : 0);
    }

    internal static int Follow(long now, long hit, double effective, bool key, bool risky)
    {
        if (risky || hit <= 0 || now < hit || !(effective > 0 && effective <= 50000)) return 0;
        if (now - hit <= AfterHitMs && effective <= 12000) return key ? 3 : 2;
        return now - hit <= 700 && effective <= 32000 ? 1 : 0;
    }

    // A marked victim is worth building on only while a safe builder can still arrive.
    internal static bool Build(bool own, bool blocked, bool risk, bool priorityTarget, bool boostedOther,
        uint id, float left, int stacks, int delay) =>
        !blocked && !risk && !priorityTarget && !boostedOther &&
        PvpMachinistPolicy.RiflePriority(id, false, own, left, stacks, delay) > 0;
}
