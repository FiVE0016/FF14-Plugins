namespace LocalToolkit;

internal static class PvpViperPolicy
{
    internal const uint Job = 41, Reawakened = 4094, Finish = 39173;
    internal enum Reason { Chain, Fourth, Expiring, Drain, LosingContact }
    internal static bool Follow(uint id) => id is >= 39169 and <= 39173 or >= 39179 and <= 39182;

    internal readonly record struct Window(float Seconds, int Hp, bool Pressure, bool Edge, bool Fourth,
        uint Combo, uint Actual);

    // 4094's parameter is the movement bonus, not a count of remaining attacks.
    // One 1.5 s GCD plus animation, decision and request margin needs ~2.5 s.
    internal static Reason Aim(Window w)
    {
        if (w.Seconds <= 2.6f) return Reason.Expiring;
        if (w.Hp <= 45 || w.Hp <= 68 && w.Pressure) return Reason.Drain;
        if (w.Fourth || w.Combo == 39172) return Reason.Fourth;
        if (w.Seconds <= 5 && (w.Edge || w.Pressure)) return Reason.LosingContact;
        return Reason.Chain;
    }

    internal static int Order(Span<uint> result, ReadOnlySpan<uint> self, Window w)
    {
        if (!self.Contains(Reawakened) || !float.IsFinite(w.Seconds) || w.Seconds <= 0 || w.Hp <= 0) return 0;
        var reason = Aim(w);
        var first = reason is Reason.Drain or Reason.Expiring or Reason.LosingContact;
        var n = 0;
        if (first) result[n++] = Finish;
        for (uint stage = 0; stage < 4; ++stage)
            if (self.Contains(4090u + stage)) result[n++] = 39179u + stage;
        if (reason == Reason.Fourth) result[n++] = Finish;
        // The actual chain can change after a manual hit or a lost reply.
        // A combo hint orders probes only. Never advance on local submission.
        var next = w.Actual is >= 39169 and <= 39172 ? w.Actual :
            w.Combo is >= 39169 and <= 39171 ? w.Combo + 1 : 39169u;
        result[n++] = next;
        for (uint id = 39169; id <= 39172; ++id)
            if (id != next) result[n++] = id;
        if (reason == Reason.Chain) result[n++] = Finish;
        return n;
    }
}

// Only an optional automatic retreat may yield to a nearby opponent. The
// regular survival pass, targeted rescues and manually requested dashes never enter here.
internal sealed class PvpMeleeRetreat
{
    internal readonly record struct Sample(int Hp, int Emergency, bool Fresh, bool Urgent, int LossPercent,
        long Pending, int Attackers, int Locks, bool Outnumbered, bool Transformed);

    private long first, last;
    private uint owner, territory, job;
    internal void Reset() => (first, last, owner, territory, job) = (0, 0, 0, 0, 0);

    internal static bool Stable(Sample s) =>
        s.Fresh && !s.Urgent && !s.Outnumbered && s.Hp > s.Emergency &&
        s.Hp >= (s.Transformed ? 85 : 90) && s.LossPercent < 10 && s.Pending == 0 &&
        s.Attackers < 3 && !(s.Attackers >= 2 && s.Locks >= 2) && s.Locks < 4;

    internal bool Hold(long now, uint actor, uint zone, uint currentJob, Sample s, bool contact)
    {
        if (currentJob is not (30 or 41) || !contact || !Stable(s))
        {
            Reset();
            return false;
        }
        // Locks alone are not incoming damage. Give weak, recent pressure
        // one bounded recheck window. Repeated frames cannot extend it.
        if (actor != owner || zone != territory || currentJob != job || now - last is < 0 or > 1200 ||
            s.Attackers == 0) first = now;
        (owner, territory, job, last) = (actor, zone, currentJob, now);
        return now - first < (s.Transformed ? 950 : 650);
    }
}
