using System.Numerics;
using B = LocalToolkit.PvpBlackMagePolicy;

namespace LocalToolkit;

// Values describe a single automatic decision. Never infer a buff from an input.
internal static class PvpBlackMageTactics
{
    internal const uint HighFire = 41473, HighIce = 41474;
    internal const int Radius = 5;

    internal static bool HasSplash(uint id, bool wreath) =>
        id is HighFire or HighIce or B.Flare or B.Freeze or B.FlareStar or B.FrostStar ||
        wreath && (id is B.Paradox or B.Xenoglossy || B.Parent(id) is B.Fire or B.Blizzard);

    internal static bool Damageable(ReadOnlySpan<uint> target, ReadOnlySpan<uint> self, bool pending) =>
        !pending && !PvpGuardPolicy.Guarded(target) && !target.Contains(3180u) &&
        !target.Contains(895u) && !target.Contains(394u) &&
        PvpMitigation.DamageTaken(B.Fire, target, self) > 0;

    // Count damage separately from control. Purify immunity does not stop damage.
    internal static bool Freezable(ReadOnlySpan<uint> effects) =>
        PvpWhiteMagePolicy.CanTransform(true, effects) && !effects.Contains(3219u);

    internal readonly record struct Contact(Vector3 Position, bool Control, bool Center);
    internal readonly record struct Group(int Hits, int Control)
    {
        // After a secure kill, prefer an additional hit over any number of control ties.
        internal int Rank(uint id) => Hits < 2 ? 0 : Hits * 64 + (id == B.FrostStar ? Control : 0);
    }

    internal static Group Count(Vector3 center, ReadOnlySpan<Contact> nearby)
    {
        var hits = 0;
        var control = 0;
        foreach (var contact in nearby)
        {
            if (!(Vector3.DistanceSquared(center, contact.Position) <= Radius * Radius)) continue;
            ++hits;
            if (contact.Control) ++control;
        }
        return new(hits, control);
    }

    internal static Group Best(ReadOnlySpan<Contact> nearby)
    {
        Group best = default;
        foreach (var contact in nearby)
        {
            if (!contact.Center) continue;
            var group = Count(contact.Position, nearby);
            if (group.Hits > best.Hits || group.Hits == best.Hits && group.Control > best.Control)
                best = group;
        }
        return best;
    }

    internal enum Drain { Normal, Hold, Recover, Spend }
    internal readonly record struct Danger(int Hp, uint Mp, uint? Charges, int Shield, int Pending,
        int RecentLoss, bool Focused, bool Pressured, bool FocusTarget);

    // Use observed damage only as risk. The low-HP multiplier requires actual HP < 50%.
    internal static Drain DrainPlan(Danger d)
    {
        if (d.Hp is <= 0 or > 100 || d.Charges == 0) return Drain.Normal;
        if (d.Hp < 50) return Drain.Recover;
        var after = d.Hp + d.Shield - d.Pending;
        var falling = d.RecentLoss >= 12 && (d.Pressured || d.Focused);
        var danger = d.Focused || falling || d.Pending >= 8 || d.Pressured && d.Mp < 4000;
        if (d.Hp <= 75 && (after < 50 || after <= 65 && (falling || d.Focused && d.Mp < 2000)))
            return Drain.Recover;
        if (d.Charges == 1)
        {
            if (danger || d.Hp <= 65) return Drain.Hold;
            return d.FocusTarget ? Drain.Spend : Drain.Hold;
        }
        // At charge cap use one before the next refill, after an available group finisher.
        return d.Charges >= 2 ? Drain.Spend : Drain.Normal;
    }

    internal enum Choice { Standard, Moving, Pressure, Chase, IceFinish, FireFinish, FreezeGroup }
    internal readonly record struct Plan(Choice Reason, Drain Drain, Group Group, int RecentLoss,
        int Pending, bool ShiftStar)
    {
        internal bool Ice => Reason is Choice.Moving or Choice.Pressure or Choice.Chase or Choice.IceFinish or Choice.FreezeGroup;
        internal bool Finish => Reason is Choice.FireFinish or Choice.IceFinish;
    }

    internal static Choice Element(bool moving, bool pressured, bool chasing, Group group,
        bool star, bool resonance, bool fireIII, bool iceIII, bool urgentStar)
    {
        if (moving) return Choice.Moving;
        if (pressured) return Choice.Pressure;
        if (chasing) return Choice.Chase;
        if (star && resonance && !urgentStar && group.Control >= 3) return Choice.FreezeGroup;
        if (!resonance && group.Hits >= 2)
        {
            if (iceIII) return Choice.IceFinish;
            if (fireIII) return Choice.FireFinish;
        }
        return Choice.Standard;
    }

    // Only put Freeze ahead of an available Flare Star when an instant setup is
    // useful and there is enough time left for the following GCD. Otherwise cast
    // the actual star first. A blocked action must never prevent a legal fallback.
    internal static int Limits(Span<uint> into, ReadOnlySpan<uint> self, Plan plan)
    {
        var n = 0;
        var star = self.Contains(4317u);
        var resonance = self.Contains(3222u);
        var fire = star && PvpGuardRelief.MatchesStar(B.FlareStar, B.Job, self);
        var ice = star && PvpGuardRelief.MatchesStar(B.FrostStar, B.Job, self);
        if (ice) into[n++] = B.FrostStar;
        var setup = fire && plan.ShiftStar && resonance && plan.Ice;
        if (setup) into[n++] = B.Freeze;
        if (fire) into[n++] = B.FlareStar;
        if (!star && !resonance) into[n++] = B.Resonance;
        if (resonance)
        {
            if (!setup && plan.Ice) into[n++] = B.Freeze;
            into[n++] = B.Flare;
            if (!plan.Ice) into[n++] = B.Freeze;
        }
        return n;
    }
}
