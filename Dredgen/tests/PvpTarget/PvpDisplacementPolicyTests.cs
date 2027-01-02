using System.Numerics;
using LocalToolkit;
using static LocalToolkit.PvpDisplacementPolicy;
using Kind = LocalToolkit.PvpDisplacementKind;

internal static class PvpDisplacementPolicyTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(Pinned(7, 6, 5, 4) == 7 && Pinned(0, 6, 5, 4) == 6 &&
            Pinned(0, 0, 5, 4) == 5 && Pinned(0, 0, 4, 4) == 0 &&
            Pinned(0, 0xE0000000, 0xE0000000, 4) == 0, "soft/hard/requested vs self default");
        check(!AllowsTarget(6, 5) && AllowsTarget(6, 6) && !AllowsTarget(6, 0) &&
            AllowsTarget(0, 5) && !AllowsTarget(0, 0xE0000000), "no fallback from a selected target");
        var queued = new Intent(29065, 7, 431, 4, 4, 1500);
        check(queued.Active(7, 431, 1500) && !queued.Active(7, 431, 1501) &&
            !queued.Active(7, 888, 500) && !queued.Active(1, 431, 500) &&
            !default(Intent).Active(0, 0, 0), "queued dash holds its slot only for this owner and zone");
        check(queued.Accepts(4, 4) && queued.Accepts(0, 4) && !queued.Accepts(2, 4) &&
            !queued.Accepts(4, 2) && !queued.Accepts(0, 0), "queued enemy must match original and current selections");
        var directional = new Intent(29494, 7, 431, 4, 0, 1500);
        check(directional.Accepts(4, 7) && !directional.Accepts(2, 7) &&
            !(directional with { Pinned = 0 }).Accepts(2, 7), "new selection cancels a pending directional move");
        check(!CheckGuard(true, true, false, true) && CheckGuard(true, true, true, false) &&
            CheckGuard(true, false, false, true) && CheckGuard(false, true, false, true) &&
            !CheckGuard(false, true, true, false), "manual direct and automatic Guard switches stay independent");
        var least = EnemyRank(10500, 18, 10);
        var nearby = EnemyRank(10600, 1, 11);
        check(least.BetterThan(nearby, false) && !nearby.BetterThan(least, true) &&
            EnemyRank(10500, 3, 12).BetterThan(least, false), "raw HP precedes distance");
        foreach (uint id in new uint[] { 29065, 29079, 29084, 29092, 29123, 29229, 29485, 29493,
            29510, 29515, 29516, 29532, 29537, 29667, 29699, 29707, 39190 })
            check(PvpDisplacementCatalog.Get(id) is { Kind: Kind.Enemy, EnemyTargeted: true } &&
                !OffensivePass(id, false) && OffensivePass(id, true), $"dash and movement LB opt-in {id}");
        foreach (uint id in new uint[] { 29066, 29261, 29430, 29484, 29494, 29513, 29550, 29551,
            29660, 39184, 39210, 41506, 41507 })
            check(!PvpDisplacementCatalog.Get(id).EnemyTargeted &&
                !OffensivePass(id, false) && !OffensivePass(id, true), $"utility path isolated {id}");
        foreach (uint id in new uint[] { 29495, 29514, 29668, 41432, 29057, 43249 })
            check(OffensivePass(id, false) && OffensivePass(id, true), $"non-movement replacement preserved {id}");
        check(Rescue(50, 70) && !Rescue(49, 30) && !Rescue(100, 71) && !Rescue(90, 0), "rescue gates");
        var defaults = PvpDashSettings.Default;
        foreach (var (job, id, range, distance) in new[] { (23u, 29399u, 10, 10), (35u, 29700u, 5, 15) })
        {
            var spec = PvpDisplacementCatalog.Get(id);
            var buttons = PvpDisplacementCatalog.ExtraButtons(job);
            check(buttons.Length == 1 && buttons[0] == id && spec.Kind == Kind.Backstep &&
                spec.EnemyTargeted && !spec.FreeAim && spec.Range == range && spec.Distance == distance,
                $"targeted backstep has a defensive button, enemy range and fixed travel {id}");
            check(!OffensivePass(id, true) && !OffensivePass(id, false) &&
                DefensiveUse(id, false, false, defaults) == Kind.None &&
                DefensiveUse(id, false, true, defaults) == Kind.None &&
                DefensiveUse(id, true, false, defaults with { Damage = false }) == Kind.Backstep &&
                DefensiveUse(id, true, true, defaults) == Kind.Backstep &&
                DefensiveUse(id, true, true, defaults with { Backward = false }) == Kind.None,
                $"backstep depends on escape approval and the backward switch {id}");
        }
        foreach (var id in new uint[] { 29066, 29484 })
        {
            var overlap = Escape(id, 50, false, false, false, 12);
            check(overlap && Rescue(50, 70) && DefensiveUse(id, overlap, false, defaults) == Kind.Ally,
                $"escape wins even at the exact overlapping rescue thresholds {id}");
            var escapeOnly = defaults with { Protect = false, ProtectSelfHp = 100, ProtectAllyHp = 1 };
            check(!Rescue(10, 100, escapeOnly) &&
                DefensiveUse(id, Escape(id, 10, false, false, false, 3), false, escapeOnly) == Kind.Ally &&
                DefensiveUse(id, Escape(id, 95, true, false, false, 3), false, escapeOnly) == Kind.Ally &&
                DefensiveUse(id, Escape(id, 95, false, false, false, 3, true), true, escapeOnly) == Kind.Ally &&
                DefensiveUse(id, false, false, escapeOnly) == Kind.None,
                $"low HP, focus and retreat use the ally switch independently of rescue HP and switch {id}");
            var rescueOnly = defaults with { Ally = false };
            check(DefensiveUse(id, false, false, defaults) == Kind.Protect &&
                DefensiveUse(id, true, false, rescueOnly) == Kind.Protect &&
                DefensiveUse(id, true, true, rescueOnly) == Kind.None &&
                DefensiveUse(id, false, true, defaults) == Kind.None &&
                DefensiveUse(id, true, false, rescueOnly with { Protect = false }) == Kind.None,
                $"rescue-only mode respects retreat suppression and independent opt-outs {id}");
            check(!Escape(id, 10, true, true, false, 3) &&
                !Escape(id, 10, true, false, false, 3, threatRange: 2) &&
                !Escape(id, 10, true, false, false, 3, escapeRange: 2) &&
                !Escape(id, 10, true, false, false, 3, true,
                    defaults with { EscapeLow = false, EscapeFocus = false, EscapeRetreat = false }),
                $"dual-purpose dash still requires mobility, both live ranges and an active trigger {id}");
        }
        check(DefensiveUse(29065, true, false, defaults) == Kind.None &&
            DefensiveUse(29057, true, false, defaults) == Kind.None &&
            DefensiveUse(29660, false, false, defaults) == Kind.None &&
            DefensiveUse(29660, true, true, defaults) == Kind.Ally &&
            DefensiveUse(29660, true, false, defaults with { Ally = false }) == Kind.None &&
            DefensiveUse(29494, true, true, defaults) == Kind.Backward,
            "defensive pass keeps unrelated movement kinds and rejects ordinary attacks");
        check(Escape(29494, 90, false, true, false, 12) && Escape(29494, 90, false, false, true, 8) &&
            !Escape(29513, 30, true, true, false, 5), "DRG clears Bind and Heavy");
        check(Escape(29660, 50, false, false, false, 12) && Escape(29513, 80, true, false, false, 3) &&
            !Escape(29430, 80, false, false, false, 3) && !Escape(39210, 20, true, false, false, 12.1f),
            "escape only under nearby pressure");
        var origin = new Vector3(15, 2, -12);
        check(AimAt(origin, origin + new Vector3(2, 12, 0), 15, out var landing) &&
            landing == origin + Vector3.UnitX * 15 && !AimAt(origin, origin, 15, out _), "fixed horizontal distance");
        check(Faces(origin, FacePoint(Kind.Forward, origin, landing), MathF.PI / 2) &&
            Faces(origin, FacePoint(Kind.Backward, origin, landing), -MathF.PI / 2) &&
            !Faces(origin, FacePoint(Kind.Backward, origin, landing), MathF.PI / 2) &&
            !Faces(origin, origin, 0), "backflip turns the opposite way and verifies heading");
        var attacker = origin - Vector3.UnitX * 2;
        check(Safer(origin, landing, [attacker]) && !Safer(origin, landing, []) &&
            !Safer(origin, landing, [attacker, landing]) && !Safer(origin, origin, [attacker]) &&
            !Safer(origin, landing, [attacker, landing + 5 * Vector3.UnitX, landing + 6 * Vector3.UnitX]),
            "do not return into a crowd or onto another enemy");
    }
}
