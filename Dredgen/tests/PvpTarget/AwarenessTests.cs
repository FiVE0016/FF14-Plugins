using System.Numerics;
using LocalToolkit;

internal static class AwarenessTests
{
    internal static void Run(Action<bool, string> check)
    {
        var a = new PvpAwareness();
        check(!a.Active && a.Contacts.IsEmpty && float.IsNaN(a.SafeAngle), "no stale awareness at startup");

        void Enemy(uint id, float x, float z, bool aim = false, bool guard = false, bool immune = false, uint job = 21)
            => a.Add(id, job, x, z, 80, true, aim, guard, immune);
        void Ally(uint id) => a.Add(id, 24, -10, 0, 90, false, false, false, false);
        a.Begin(1000, 1f);
        Enemy(2, 25, 0, true);
        Enemy(2, 0, 1, true);
        Enemy(3, 26, 0, true);
        Enemy(4, 40, 0, true);
        Enemy(5, 100, 0);
        Enemy(6, 100.1f, 0);
        Enemy(7, float.NaN, 0);
        Enemy(0, 1, 1);
        Ally(9);
        a.Used(970, 2, PvpAbilityPolicy.Guard, 50);
        a.Used(990, 2, PvpAbilityPolicy.Guard, 50);
        a.Used(999, 2, PvpAbilityPolicy.Guard, 0);
        a.Used(995, 3, 29083, 5);
        a.Used(999, 4, PvpAbilityPolicy.Purify, 7);
        a.Used(999, 5, 29499, 8);
        a.Used(999, 9, 29083, 9);
        a.Complete(95);
        check(a.Active && a.Contacts.Length == 5 && a.Heading == 1f, "100m radar, valid unique contacts");
        check(a.Allies == 1 && a.Enemies == 1 && a.Targeting == 2, "nearby and aim radii are distinct");
        check(a.RadarCounts(5) == (0, 0) && a.RadarCounts(10) == (0, 1) && a.RadarCounts(25) == (1, 1) &&
            a.RadarCounts(40) == (3, 1) && a.RadarCounts(100) == (4, 1), "job radar counts include the exact boundary");
        check(a.Enemies == 1 && a.Allies == 1, "custom radar reach does not change tactical danger counts");
        check(!a.ShouldGuard && !a.Danger && !a.Retreat, "two targets alone are not incoming damage");
        check(a.Contacts[0].GuardAgo == .03f && !a.Exposed(2), "duplicate confirmations do not restart Guard");
        check(a.Contacts[1].LimitAgo == .005f && a.Contacts[2].PurifyAgo == .001f,
            "enemy cooldowns represent observed usage times");
        check(a.Contacts[3].LimitAgo == -1 && a.Contacts[4].LimitAgo == -1, "ignore followups and allied LBs");

        a.Begin(2500, 0);
        Enemy(2, 5, 0, true, true);
        Enemy(3, 6, 0, true);
        Enemy(4, 7, 0, true, false, true);
        Ally(9);
        Ally(10);
        a.Hit(2300, 2, 1, 1, true);
        a.Hit(2350, 2, 1, 1, false);
        a.Hit(2400, 3, 1, 1, false);
        a.Hit(2460, 4, 9, 1, true);
        a.Hit(2420, 9, 2, 1, true);
        a.Hit(2430, 9, 3, 1, true);
        a.Hit(2420, 9, 4, 1, true);
        a.Hit(2420, 10, 3, 1, true);
        a.Hit(2440, 10, 4, 1, false);
        a.Hit(2450, 1, 3, 1, true);
        a.Complete(48);
        check(a.Targeting == 3 && a.Attackers == 2 && a.ShouldGuard && a.Danger, "unique incoming sources preempt burst");
        check(!a.Exposed(2) && !a.Exposed(4), "active Guard and immunity veto burst");
        check(a.Focus(3) == 2 && a.Focus(2) == 0 && a.Focus(4) == 0 && a.Focus(1) == 0,
            "one newest single-target vote per other allied player");
        check(MathF.Abs(a.SafeAngle + MathF.PI / 2) < .001f, "safe heading opposite east-side pressure");

        a.Begin(3900, 0);
        Enemy(2, 5, 0);
        Enemy(3, 6, 0);
        Enemy(4, 7, 0);
        a.Complete(60);
        check(a.Attackers == 0 && a.Retreat && a.Danger && !a.ShouldGuard, "outnumbered, expired damage, no automatic Guard");
        check(a.Exposed(2) && a.Exposed(4) && !a.Exposed(3), "guard ended and purification elapsed");
        check(a.Focus(3) == 0, "despawned allies no longer vote");

        a.Begin(12000, 0);
        Enemy(2, 5, 0);
        Enemy(3, 6, 0, job: 24);
        a.Complete(100);
        check(!a.Exposed(2) && !a.Exposed(4) && a.Contacts[1].LimitAgo == -1, "burst opportunities expire and jobs reset");
        a.Begin(32000, 0);
        Enemy(2, 5, 0);
        a.Complete(15);
        check(a.Contacts[0].GuardAgo == -1 && a.Retreat && !a.ShouldGuard, "retreat at low HP without wasting Guard");
        a.Reset();
        check(!a.Active && !a.Danger && a.Contacts.IsEmpty && a.Attackers == 0 && a.Focus(2) == 0, "zone or login resets");
        a.Begin(33000, 0);
        Enemy(2, 1, 0);
        a.Complete(0);
        check(!a.Active && a.Contacts.IsEmpty, "death clears state");

        const uint guard = PvpAbilityPolicy.Guard, purify = PvpAbilityPolicy.Purify;
        var packet = PvpAwareness.ObservationKey(guard, 0, 8, true);
        check(packet > uint.MaxValue && PvpAwareness.ObservationKey(guard, 8, 9, false) == 8,
            "targeted server effects can fill a missing source sequence without collisions");
        check(PvpAwareness.ObservationKey(guard, 0, 8, false) == 0 &&
              PvpAwareness.ObservationKey(guard, 0, 0, true) == 0 &&
              PvpAwareness.ObservationKey(29499, 0, 8, true) == 0,
            "ignore empty global replies, unnumbered effects and LB followups");
        a.Begin(40000, 0);
        Enemy(2, 5, 0, guard: true);
        Enemy(3, 5, 0);
        Enemy(4, 5, 0);
        a.Used(39990, 4, guard, packet);
        a.Used(39995, 4, purify, PvpAwareness.ObservationKey(purify, 0, 9, true));
        a.Used(39998, 4, 29083, 10);
        a.Complete(100);
        check(a.Contacts[0].Guarding && a.Contacts[0].GuardAgo < 0, "already guarding on first sight leaves use time unknown");
        check(a.Contacts[2].GuardAgo == .01f && a.Contacts[2].PurifyAgo == .005f, "fallback guard and purify are independent");
        a.Begin(40100, 0);
        Enemy(2, 5, 0, guard: true);
        Enemy(3, 5, 0, guard: true);
        Enemy(4, 5, 0, guard: true);
        a.Complete(100);
        check(a.Contacts[0].GuardAgo < 0 && a.Contacts[1].GuardAgo == 0 && !a.Exposed(3),
            "only a continuous rising edge records Guard, with no vulnerability while active");
        check(a.Contacts[2].GuardAgo == .11f, "Guard status does not overwrite earlier effect time");
        a.Begin(41300, 0);
        Enemy(2, 5, 0);
        Enemy(3, 5, 0);
        Enemy(4, 5, 0);
        a.Used(41200, 3, guard, packet);
        a.Used(41250, 4, 29083, PvpAwareness.ObservationKey(29083, 0, 11, true));
        a.Complete(100);
        check(!a.Exposed(2) && a.Exposed(3) && a.Contacts[1].GuardAgo == 1.2f,
            "deduplicate a late effect after an observed Guard transition");
        check(a.Contacts[2].LimitAgo == 1.302f, "delayed Scream effect cannot restart LB timer");
        a.Begin(48000, 0);
        Enemy(2, 5, 0, guard: true);
        Enemy(4, 5, 0);
        a.Used(47950, 4, guard, packet);
        a.Complete(100);
        check(a.Contacts[0].GuardAgo < 0 && a.Contacts[1].GuardAgo == 8.01f,
            "scan gaps break edge detection and replayed sequence remains ignored");

        a.Reset();
        a.Begin(50000, 0, 30);
        Enemy(2, 18, 24, true);
        Enemy(3, 30.01f, 0, true);
        Ally(4);
        a.Complete(100);
        check(a.Contacts.Length == 2 && a.NearestEnemySquared == 900 && a.Targeting == 1 &&
            a.Enemies == 0 && a.Allies == 1 && a.RadarCounts(200) == (1, 1),
            "30m scan includes its circular boundary, rejects contacts beyond it and retains 25m nearby counts");

        a.Begin(50100, 0, 200);
        Enemy(5, 100.1f, 0, true);
        Enemy(6, 120, 160, true);
        Enemy(7, 200.01f, 0, true);
        a.Add(8, 24, 0, -150, 90, false, false, false, false);
        a.Used(50090, 6, guard, 201);
        a.Complete(100);
        check(a.Contacts.Length == 3 && a.RadarCounts(100) == (0, 0) &&
            a.RadarCounts(150) == (1, 1) && a.RadarCounts(200) == (2, 1) &&
            a.Contacts[1].Id == 6 && a.Contacts[1].GuardAgo == .01f,
            "200m tactical scan observes players and skill use above 100m through the exact 200m boundary");
        check(a.Targeting == 0 && a.Enemies == 0 && a.Allies == 0 && !a.Danger &&
            a.Contacts[0].LockedOn && !a.Contacts[0].Targeting,
            "expanding tactical observation does not enlarge nearby danger or aim thresholds");

        a.Begin(50200, 0, 30);
        Enemy(6, 120, 160);
        a.Complete(100);
        check(a.Contacts.IsEmpty && float.IsPositiveInfinity(a.NearestEnemySquared),
            "shrinking the scan drops far contacts and the previous nearest enemy");
        a.Begin(50300, 0, 200);
        Enemy(6, 120, 160);
        a.Complete(100);
        check(a.Contacts.Length == 1 && a.Contacts[0].GuardAgo < 0,
            "expanding after a scan gap never revives discarded Guard history");
        a.Begin(50400, 0);
        Enemy(6, 120, 160);
        Enemy(9, -100, 0);
        a.Complete(100);
        check(a.ScanRadius == 100 && a.Contacts.Length == 1 && a.Contacts[0].Id == 9,
            "two-argument Begin restores 100m rather than inheriting a previous custom radius");
        a.Begin(50500, 0, int.MaxValue);
        Enemy(10, 600, 800);
        Enemy(11, 1000.1f, 0);
        a.Complete(100);
        check(a.ScanRadius == 1000 && a.Contacts.Length == 1 && a.Contacts[0].Id == 10,
            "oversized radius clamps before squaring and retains the 1000m boundary");
        a.Begin(50600, 0, int.MinValue);
        Enemy(10, 1, 0);
        Enemy(11, 1.01f, 0);
        a.Complete(100);
        check(a.ScanRadius == 1 && a.Contacts.Length == 1 && a.Contacts[0].Id == 10,
            "negative scan radius clamps before squaring and retains the 1m boundary");
        a.BeginScan(50700, 0, 19.5f);
        Enemy(10, 19.5f, 0);
        Enemy(11, 19.51f, 0);
        a.Complete(100);
        check(a.ScanRadius == 19.5f && a.Contacts.Length == 1 && a.Contacts[0].Id == 10,
            "minimap-derived tactical radius retains fractional metres and its exact boundary");

        var floor = new Vector3(3, 7, 5);
        Vector3? Flat(Vector2 xz) => new Vector3(xz.X, 7, xz.Y);
        Vector3? Near(Vector3 p, float xz, float y) => xz <= 1 && y <= 1 ? p : null;
        check(PvpAwareness.MeshPoint(floor, false, null, null, null, null) == null,
            "retreat hints have no mandatory navigator");
        check(PvpAwareness.MeshPoint(floor, false, Flat, null, null, null) == floor &&
            PvpAwareness.MeshPoint(floor, true, null, null, Near, null) == floor &&
            PvpAwareness.MeshPoint(floor, true, null, null, null, Near) == floor,
            "each standalone navigator can check the retreat floor");
        check(PvpAwareness.MeshPoint(floor, false, Flat, null, (_, _, _) => throw new Exception(), null) == floor &&
            PvpAwareness.MeshPoint(floor, true, _ => throw new Exception(), (p, _) => p, null, null) == floor,
            "prefer the local query on flat ground but always use a height on stacked floors");
        check(PvpAwareness.MeshPoint(floor, false, _ => floor + Vector3.UnitY * 8, null,
                (_, _, _) => floor + Vector3.UnitX, Near) == floor &&
            PvpAwareness.MeshPoint(floor, true, null, null, (_, _, _) => new Vector3(float.NaN), null) == null,
            "reject bridges and off-path samples, try the next provider, never accept a nonfinite point");
        void Scan(long tick)
        {
            a.Begin(tick, 0);
            Enemy(2, 6, 0);
            a.Complete(20);
        }
        Scan(60000);
        var original = a.SafeAngle;
        a.CheckRetreat(floor, (_, _) => null);
        check(a.SafeAngle == original && a.Retreat && !a.ShouldGuard,
            "unavailable meshes retain the pressure angle and defensive decisions");
        Scan(60500);
        var probes = 0;
        a.CheckRetreat(floor, (_, _) => ++probes > 1);
        var alternate = a.SafeAngle;
        check(probes == 2 && alternate > original && MathF.Sin(alternate) < -.8f && a.Retreat && !a.ShouldGuard,
            "a blocked westward hint shifts slightly while still moving away from eastern pressure");
        Scan(60600);
        a.CheckRetreat(floor, (_, _) => throw new Exception());
        check(a.SafeAngle == alternate, "reuse a recent terrain hint at the same position");
        Scan(60700);
        a.CheckRetreat(floor + 3 * Vector3.UnitY, (_, _) => throw new Exception());
        check(a.SafeAngle == original, "never reuse a terrain hint on another floor");
        a.Begin(60800, 0);
        Enemy(2, 6, 0);
        Enemy(3, 0, 9);
        Enemy(4, 0, -9);
        a.Complete(20);
        a.CheckRetreat(floor, (_, _) => throw new Exception());
        check(MathF.Abs(a.SafeAngle - original) < .001f, "new flanking opponents override a cached angle");
        a.Begin(61000, 0);
        Enemy(2, 6, 0);
        Enemy(3, 0, 9);
        Enemy(4, 0, -9);
        a.Complete(20);
        a.CheckRetreat(floor, (_, end) => MathF.Abs(end.Z - floor.Z) > 1);
        check(MathF.Abs(a.SafeAngle - original) < .001f, "do not detour into enemies even if a lateral path looks open");
        a.Reset();
        Scan(61100);
        a.CheckRetreat(floor, (_, _) => true);
        check(a.SafeAngle == original, "reset clears old mesh hints, direct retreats stay unchanged");
    }
}
