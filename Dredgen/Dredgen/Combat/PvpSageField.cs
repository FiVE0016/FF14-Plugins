using System.Numerics;

namespace LocalToolkit;

// Both placements of Mesotes are ground actions. Range applies to the point
// on the floor; the recipient only needs to be inside the resulting field.
internal static class PvpSageField
{
    internal const uint Initial = 29266, Relocate = 29267, Protected = 3119;
    internal readonly record struct Member(ulong Id, Vector3 Position, uint Hp, uint MaxHp,
        bool Selected = false, bool Sheltered = false)
    {
        internal bool Before(Member other)
        {
            var a = (ulong)Hp * other.MaxHp;
            var b = (ulong)other.Hp * MaxHp;
            return a != b ? a < b : Selected != other.Selected ? Selected : Id < other.Id;
        }
    }

    internal readonly record struct Plan(Member Primary, Vector3 Center, int Count);
    internal delegate bool Project(Vector3 origin, Vector3 aim, float range, out Vector3 floor);

    internal static bool Covers(Vector3 center, Vector3 player, float radius) =>
        Math.Abs(center.Y - player.Y) <= 2 && Vector3.DistanceSquared(center, player) <= radius * radius;

    internal static bool TryPick(Vector3 origin, float range, float radius, ReadOnlySpan<Member> party,
        Project project, Func<Vector3, Vector3, bool> clear, out Plan plan)
    {
        plan = default;
        if (!(range > 0 && radius > 0) || !float.IsFinite(range + radius) ||
            !float.IsFinite(origin.LengthSquared()) || party.Length > 9) return false;
        Span<Member> candidates = stackalloc Member[9];
        var n = 0;
        foreach (var member in party)
        {
            if (member.Id is 0 or 0xE0000000 || member.Hp == 0 || member.Hp > member.MaxHp ||
                !(Vector3.DistanceSquared(member.Position, origin) <= (range + radius) * (range + radius))) continue;
            var j = n++;
            while (j > 0 && member.Before(candidates[j - 1]))
            {
                candidates[j] = candidates[j - 1];
                --j;
            }
            candidates[j] = member;
        }

        // A larger cluster must never outweigh a reachable, less healthy member.
        // Try a second member only once this one has no valid placement.
        Span<Vector3> aims = stackalloc Vector3[18];
        foreach (var primary in candidates[..n])
        {
            // Preserve the single relocation while the most injured ally
            // still has our protection from the active field.
            if (primary.Sheltered) return false;
            var focus = primary.Position;
            var m = 0;
            aims[m++] = focus;
            var sum = focus;
            foreach (var other in candidates[..n])
            {
                if (other.Id == primary.Id ||
                    Vector3.DistanceSquared(focus, other.Position) > 4 * radius * radius) continue;
                aims[m++] = (focus + other.Position) * .5f;
                sum += other.Position;
            }
            if (m > 2)
            {
                aims[m] = sum / m;
                ++m;
            }
            var direct = m;
            // Alternative landing points around blocked ground. Evaluate
            // them only if the direct or shared centers were all unusable.
            for (var k = 0; k < 8; ++k)
            {
                var (sin, cos) = MathF.SinCos(k * (MathF.PI / 4));
                aims[m++] = focus + new Vector3(sin, 0, cos) * (radius * .85f);
            }
            var wounded = -1;
            var bestDistance = float.PositiveInfinity;
            for (var i = 0; i < m; ++i)
            {
                if (i == direct && plan.Count != 0) break;
                var aim = aims[i];
                var delta = aim - origin;
                var distance = delta.Length();
                if (distance > range)
                {
                    // Do not lose the last few centimeters of the field to
                    // a fixed safety margin at the very edge of cast range.
                    var margin = Math.Clamp((range + radius - distance) * .5f, 0, .05f);
                    aim = origin + delta * ((range - margin) / distance);
                }
                if (!project(origin, aim, range, out var floor) ||
                    !(Vector3.DistanceSquared(origin, floor) <= range * range) ||
                    !Covers(floor, focus, radius) || !clear(floor, focus)) continue;

                var seen = 0;
                var hurt = 0;
                foreach (var member in candidates[..n])
                {
                    if (member.Id != primary.Id &&
                        (!Covers(floor, member.Position, radius) || !clear(floor, member.Position))) continue;
                    ++seen;
                    if (member.Hp < member.MaxHp) ++hurt;
                }
                var d = Vector3.DistanceSquared(floor, focus);
                if (hurt < wounded || hurt == wounded &&
                    (seen < plan.Count || seen == plan.Count && d >= bestDistance)) continue;
                plan = new(primary, floor, seen);
                wounded = hurt;
                bestDistance = d;
            }
            if (plan.Count > 0) return true;
        }
        return false;
    }
}
