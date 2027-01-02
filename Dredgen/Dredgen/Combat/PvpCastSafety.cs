using System.Numerics;

namespace LocalToolkit;

// Only the automatic planner owns this state. Never cancel a running action or modify the native queue.
internal sealed class PvpCastSafety
{
    internal enum Reason { Ready, Moving, Settling, Retry }
    internal const int StableMs = 120;
    private const int MaxGap = 250;
    private const int RetryLife = 4500;
    private const float Tolerance = .01f;
    private uint owner, zone, job;
    private long sampled, since = -1;
    private Vector2 anchor;
    private readonly record struct Retry(long At, uint Sequence, int Extra);
    private readonly Dictionary<uint, Retry> retries = new(4);

    internal uint Pending { get; private set; }
    internal uint Sequence { get; private set; }
    private long requested, lastFrame, end;
    internal bool Active => owner != 0;
    internal long StillMs => since < 0 ? 0 : sampled - since;

    internal static bool Mobile(uint id) => id is 29391 or 29402; // 强劲射击、蓄力冲击
    internal static bool Tracked(uint id, int baseMs) =>
        baseMs > 0 && id != 0 && id != 29055 && !Mobile(id); // 圣灵药 has a separate travel and safety gate.

    // A zero returned by a changed timer is not evidence of a proc. Only an explicit
    // instant proc or the CN PvP Quick Sketch status on a motif overrides a cast row.
    internal static bool Instant(uint id, int adjustedMs, bool proc, bool sketch) =>
        adjustedMs == 0 && proc || sketch && id is >= 39200 and <= 39204;

    internal void Reset()
    {
        owner = zone = job = Pending = Sequence = 0;
        sampled = 0;
        since = -1;
        retries.Clear();
    }

    internal void Sample(long now, uint actor, uint area, uint currentJob, Vector3 position, bool moving)
    {
        var p = new Vector2(position.X, position.Z);
        if (actor == 0 || area == 0 || currentJob == 0 || !float.IsFinite(p.LengthSquared()))
        {
            Reset();
            return;
        }
        if (actor != owner || area != zone || currentJob != job || now < sampled || now - sampled > MaxGap)
        {
            Reset();
            (owner, zone, job) = (actor, area, currentJob);
        }
        sampled = now;
        if (moving) since = -1;
        else if (since < 0 || Vector2.DistanceSquared(p, anchor) > Tolerance * Tolerance)
            (since, anchor) = (now, p);
    }

    internal Reason Check(uint action, long now, bool stationary, bool instant, int minimumMs = StableMs)
    {
        if (instant || Mobile(action)) return Reason.Ready;
        if (!stationary || since < 0) return Reason.Moving;
        if (now < sampled || now - sampled > MaxGap || StillMs < minimumMs) return Reason.Settling;
        if (retries.TryGetValue(action, out var retry) && now - retry.At is >= 0 and < RetryLife &&
            (now - retry.At < 500 || StillMs < minimumMs + retry.Extra)) return Reason.Retry;
        return Reason.Ready;
    }

    internal void Submitted(uint id, uint sequence, long at)
    {
        if (!Active || sequence == 0 || id == 0 || Mobile(id)) return;
        (Pending, Sequence, requested, lastFrame) = (id, sequence, at, -1);
    }

    // Only an observed cast with substantial remaining time can be classified as
    // ending early. Normal slidecast, replies and subsequent manual requests are not failures.
    internal uint Observe(long now, uint latest, uint castId, float secondsLeft)
    {
        if (Pending == 0) return 0;
        if (Sequence != latest || now < requested || now - requested > 4000 ||
            castId != 0 && castId != Pending || !float.IsFinite(secondsLeft))
        {
            Pending = 0;
            return 0;
        }
        if (castId == Pending && secondsLeft > 0)
        {
            lastFrame = now;
            end = now + (long)(secondsLeft * 1000);
            return 0;
        }
        if (lastFrame < 0) return 0;
        var id = Pending;
        Pending = 0;
        if (now - lastFrame > MaxGap || end - now < 600) return 0;
        Defer(now, id, Sequence);
        return id;
    }

    private void Defer(long now, uint action, uint seq)
    {
        var extra = retries.TryGetValue(action, out var prev) && now - prev.At is >= 0 and < RetryLife
            ? prev.Extra : 0;
        retries[action] = new(now, seq, Math.Min(420, extra + 180));
    }

    internal bool Resolve(long now, uint id, uint seq, uint error)
    {
        if (seq == 0 || id == 0) return false;
        var isPending = Pending == id && Sequence == seq;
        var isEarly = retries.TryGetValue(id, out var previous) && previous.Sequence == seq;
        if (!isPending && !isEarly) return false;
        if (isPending) Pending = 0;
        if (error == 0) retries.Remove(id);
        else if (error == 576 && !isEarly) Defer(now, id, seq);
        else if (error != 576 && isEarly) retries.Remove(id);
        return true;
    }
}
