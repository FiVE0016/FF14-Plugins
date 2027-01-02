using System.Numerics;

namespace LocalToolkit;

internal static class PvpWhiteMageHeal
{
    internal const uint CureIII = PvpWhiteMagePolicy.CureArea, Ready = 3083;
    internal readonly record struct Member(ulong Id, Vector3 Position, int Hp, float Edge,
        bool CanTarget, bool Self = false);

    // CN 1420 搭乘 makes the recipient immune to healing even as an indirect target.
    internal static bool CanReceive(ReadOnlySpan<uint> effects) => !effects.Contains(PvpWhiteMagePolicy.Mech);

    // CN Cure III is centered on the recipient. An eligible explicit selection
    // wins. With area preference, rescue the lowest reachable HP first, then
    // maximize the number of injured members covered without losing that patient.
    internal static Member Select(ReadOnlySpan<Member> party, int hp, ReadOnlySpan<uint> self,
        ulong preferred, float radius, int offset, Func<Vector3, Vector3, bool> clear, bool preferArea)
    {
        if (!self.Contains(Ready) || !(radius > 0) || !float.IsFinite(radius)) return default;
        Member best = default;
        var bestLow = 101;
        var bestCount = 0;
        foreach (var center in party)
        {
            if (!center.CanTarget || center.Id is 0 or 0xE0000000 || center.Hp is < 1 or > 85 ||
                !float.IsFinite(center.Position.LengthSquared())) continue;
            var low = 101;
            var hurt = 0;
            foreach (var member in party)
            {
                if (member.Id is 0 or 0xE0000000 || member.Hp is < 1 or > 70 ||
                    !(Vector3.DistanceSquared(center.Position, member.Position) <= radius * radius) ||
                    member.Id != center.Id && !clear(center.Position, member.Position)) continue;
                ++hurt;
                low = Math.Min(low, member.Hp);
            }
            if (!PvpHealerSupport.Allow(CureIII, hp, center.Hp, center.Self, hurt, 0, center.Edge,
                    self, [], preferred: center.Id == preferred, offset: offset)) continue;
            if (center.Id == preferred) return center;
            if (!preferArea)
            {
                if (best.Id == 0 || center.Hp < best.Hp) best = center;
                continue;
            }
            if (low > bestLow || low == bestLow && (hurt < bestCount ||
                hurt == bestCount && center.Hp >= best.Hp)) continue;
            best = center;
            bestLow = low;
            bestCount = hurt;
        }
        return best;
    }
}
