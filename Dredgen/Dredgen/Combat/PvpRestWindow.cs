using System.Numerics;

namespace LocalToolkit;

internal sealed class PvpRestWindow
{
    internal const float Radius = 25;
    private Vector3 origin;
    private long since, previous;
    private bool tracking;
    internal long ElapsedMs => tracking ? previous - since : 0;

    // Field objects can be classified as hostile. Only exclude identified
    // noncombat objects. Hidden traps and pets can still interrupt a cast.
    internal static bool Harmless(uint zone, uint baseId, uint nameId) =>
        (baseId == PvpTurretPolicy.CrystalBase && nameId == PvpTurretPolicy.CrystalName &&
            PvpTurretPolicy.CrystalMap(zone)) ||
        (zone is 1116 or 1117 && baseId == 15774 && nameId == 6091) || // reward
        (zone is 1034 or 1060 && baseId == 14472 && nameId == 11353) || // feather
        (baseId == 8016 && nameId == PvpTargetPolicy.Dummy);

    internal static bool NeedsRecovery(uint hp, uint maximum, uint mp, uint maxMp) =>
        hp > 0 && hp <= maximum && mp <= maxMp && (hp < maximum || mp < maxMp);

    internal static bool NeutralStone(uint zone, uint baseId, uint nameId, uint owner, uint maxHp) =>
        zone == 554 && PvpResourcePolicy.Objective(zone, baseId, nameId, owner, maxHp);

    internal static bool Nearby(Vector3 delta, float playerRadius, float otherRadius)
    {
        var limit = Radius + playerRadius + otherRadius;
        var d2 = delta.LengthSquared();
        return !float.IsFinite(d2) || !float.IsFinite(limit) || d2 <= limit * limit;
    }

    // Do not let a mount, routine support or a neutral objective interrupt
    // a short rest once all nearby enemies and incoming hits were ruled out.
    internal static bool ReserveRest(bool inCombat, uint hp, uint max, uint mp, uint maxMp) =>
        !inCombat || PvpAbilityPolicy.Low(hp, max, 75) || maxMp > 0 && mp < 4000;

    internal void Reset() => tracking = false;

    internal bool Ready(long now, Vector3 at, bool moving, bool enemy, bool resting = false)
    {
        if (moving || enemy || !float.IsFinite(at.LengthSquared()))
        {
            Reset();
            return false;
        }
        if (!tracking || now < previous || now - previous > (resting ? 500 : 300) ||
            Vector3.DistanceSquared(origin, at) > (resting ? .0625f : .01f))
        {
            since = now;
            origin = at;
            tracking = true;
        }
        previous = now;
        return now - since >= 1000;
    }
}
