using System.Numerics;

namespace LocalToolkit;

// The caller checks the action's native range, target flags and line of sight.
// Threats include nearby opponents even when the skill cannot target them.
internal static class PvpDisplacementPlanner
{
    internal readonly record struct Candidate(ulong Id, Vector3 Position, uint Hp);
    private static bool Valid(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
    private static Vector2 Horizontal(Vector3 p) => new(p.X, p.Z);

    internal static Candidate LowestHp(Vector3 origin, ReadOnlySpan<Candidate> candidates)
    {
        if (!Valid(origin)) return default;
        var best = default(Candidate);
        var nearest = float.PositiveInfinity;
        foreach (var c in candidates)
        {
            if (c.Id is 0 or 0xE0000000 || c.Hp == 0 || !Valid(c.Position)) continue;
            var distance = Horizontal(c.Position - origin).LengthSquared();
            if (!float.IsFinite(distance)) continue;
            if (best.Id == 0 || c.Hp < best.Hp || c.Hp == best.Hp &&
                (distance < nearest || distance == nearest && c.Id < best.Id))
            {
                best = c;
                nearest = distance;
            }
        }
        return best;
    }

    internal static Candidate ChooseAlly(uint id, Vector3 origin, ReadOnlySpan<Candidate> allies,
        ReadOnlySpan<Vector3> enemies, int sectorDegrees = 90, float? escapeGain = null,
        ReadOnlySpan<ulong> enemyLocks = default)
    {
        var kind = PvpDisplacementCatalog.Get(id).Kind;
        if (kind is not (PvpDisplacementKind.Ally or PvpDisplacementKind.Protect)) return default;
        if (kind == PvpDisplacementKind.Protect && !escapeGain.HasValue) return LowestHp(origin, allies);
        // Guardian also intercepts damage. An observed lock is a reason to
        // skip that landing when escaping, never when deliberately rescuing.
        return SafestAlly(origin, allies, enemies, sectorDegrees, escapeGain,
            id == PvpPaladinPolicy.Guardian ? enemyLocks : default);
    }

    internal static Candidate SafestAlly(Vector3 origin, ReadOnlySpan<Candidate> allies,
        ReadOnlySpan<Vector3> enemies, int sectorDegrees = 90, float? escapeGain = null,
        ReadOnlySpan<ulong> avoid = default)
    {
        if (!Valid(origin)) return default;
        // Preserve the exact 45-degree boundary of the original manual targeting cone.
        var cosineSquared = sectorDegrees switch
        {
            90 => .5f,
            180 => 0f,
            _ => (float)Math.Pow(Math.Cos(sectorDegrees * Math.PI / 360), 2),
        };
        var best = default(Candidate);
        var fewest = int.MaxValue;
        var farthest = 0f;
        foreach (var c in allies)
        {
            if (c.Id is 0 or 0xE0000000 || c.Hp == 0 || !Valid(c.Position)) continue;
            if (escapeGain is { } gain && (avoid.Contains(c.Id) ||
                !PvpDisplacementPolicy.Safer(origin, c.Position, enemies, gain))) continue;
            var direction = Horizontal(c.Position - origin);
            var distance = direction.LengthSquared();
            if (!float.IsFinite(distance) || distance < .01f) continue;
            var threats = 0;
            foreach (var enemy in enemies)
            {
                if (!Valid(enemy)) continue;
                // A sector at the player, independent of dash length.
                // Allies on the same bearing therefore see the same opponents.
                var offset = Horizontal(enemy - origin);
                var dot = Vector2.Dot(direction, offset);
                if (dot >= 0 && offset.LengthSquared() > 0 &&
                    dot * dot >= cosineSquared * distance * offset.LengthSquared()) ++threats;
            }
            if (threats < fewest || threats == fewest &&
                (distance > farthest || distance == farthest && c.Id < best.Id))
            {
                best = c;
                fewest = threats;
                farthest = distance;
            }
        }
        return best;
    }

    internal static bool TryEscape(Vector3 origin, float distance, ReadOnlySpan<Vector3> enemies,
        out Vector3 landing, Func<Vector3, bool>? safe = null)
    {
        landing = default;
        if (!Valid(origin) || !float.IsFinite(distance) || distance <= 0) return false;
        var away = Vector2.Zero;
        var count = 0;
        foreach (var enemy in enemies)
        {
            if (!Valid(enemy)) continue;
            away += Horizontal(origin - enemy);
            ++count;
        }
        if (count == 0) return false;

        // Start exactly opposite a lone attacker. When opponents surround the
        // player their mean can cancel, so evaluate a full ring in either case.
        const int samples = 32;
        var axis = away.LengthSquared() > .0001f ? Vector2.Normalize(away) : Vector2.UnitY;
        Span<(double Risk, int Index, Vector3 Point)> options = stackalloc (double, int, Vector3)[samples];
        for (var i = 0; i < samples; ++i)
        {
            var (sin, cos) = Math.SinCos(Math.Tau * i / samples);
            var step = (axis * (float)cos + new Vector2(-axis.Y, axis.X) * (float)sin) * distance;
            var point = origin + new Vector3(step.X, 0, step.Y);
            if (!Valid(point)) return false;
            double total = 0, peak = 0;
            foreach (var enemy in enemies)
            {
                if (!Valid(enemy)) continue;
                // Equal weight for the closest threat and the whole group.
                // An isolated attacker at the landing still matters in a crowd.
                var risk = 1d / (1d + Horizontal(enemy - point).LengthSquared());
                total += risk;
                peak = Math.Max(peak, risk);
            }
            options[i] = (peak + total / count, i, point);
        }

        // Only probe terrain for as many destinations as needed, best first.
        options.Sort(static (a, b) => a.Risk != b.Risk ? a.Risk.CompareTo(b.Risk) : a.Index.CompareTo(b.Index));
        foreach (var option in options)
        {
            if (safe != null && !safe(option.Point)) continue;
            landing = option.Point;
            return true;
        }
        return false;
    }
}
