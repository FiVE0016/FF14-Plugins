using System.Numerics;

namespace LocalToolkit;

// Only the match ledger can connect a server rejection to our own directed
// request. A local probe, manual key or ground reference must never start a hold.
internal sealed class PvpTargetRetry
{
    internal readonly record struct Aim(ulong Target, int Range, float Edge, Vector3 Origin, Vector3 Position)
    {
        internal PvpMovingSight.Forecast Sight { get; init; }
    }
    internal enum Decision { Allow, Distance, Obstructed, RecheckSight, VerifySight, Unavailable }
    private readonly record struct Failure(long Sent, long At, uint Error, Aim Aim, bool Repeat, long FirstClear);
    private readonly Dictionary<ulong, Failure> failed = [];
    internal bool HasFailures => failed.Count != 0;

    internal void Resolve(long sent, Aim aim, PvpMatchStats.Reply reply)
    {
        if (aim.Target is 0 or 0xE0000000 || aim.Range <= 0 || !float.IsFinite(aim.Edge) ||
            reply.Sequence == 0 || reply.At < sent) return;
        if (failed.TryGetValue(aim.Target, out var last) && sent < last.Sent) return;
        if (reply.Error is 562 or 563 or 564 or 566)
        {
            var repeated = reply.Error == 562 && last.Error == 562 && sent >= last.At &&
                reply.At - last.At is > 0 and < 900;
            failed[aim.Target] = new(sent, reply.At, reply.Error, aim, repeated, -1);
        }
        else if (reply.Error == 0) failed.Remove(aim.Target);
    }

    // A different spell of the same reach does not solve a range rejection.
    // Keep native validation even when movement allows an earlier retry.
    internal Decision Check(long now, ulong target, int range, float edge, Vector3 origin, Vector3 position,
        bool stabilize = false, long guardEnded = 0)
    {
        if (!failed.TryGetValue(target, out var failure)) return Decision.Allow;
        var age = now - failure.At;
        var unavailable = failure.Error is 563 or 564;
        if (age < 0 || age >= (unavailable ? 450 : 900) || unavailable && guardEnded > failure.At)
        {
            failed.Remove(target);
            return Decision.Allow;
        }
        if (unavailable) return Decision.Unavailable;
        var aim = failure.Aim;
        if (failure.Error == 566)
        {
            if (range > aim.Range || edge <= range && (aim.Edge > range || edge <= aim.Edge - .5f))
                return Decision.Allow;
            return Decision.Distance;
        }
        if (stabilize && failure.Repeat && age >= 200) return Decision.VerifySight;
        if (age >= 200 && (Vector3.DistanceSquared(origin, aim.Origin) >= .25f ||
            Vector3.DistanceSquared(position, aim.Position) >= .25f)) return Decision.RecheckSight;
        return Decision.Obstructed;
    }

    // Multiple probes in the same tick are one observation. A failed fresh
    // check or a gap in tracking starts a new pair, never a new 900 ms hold.
    internal bool StableSight(long now, ulong target, bool clear)
    {
        if (!failed.TryGetValue(target, out var f) || !f.Repeat || now - f.At >= 900) return true;
        if (!clear || f.FirstClear < 0 || now - f.FirstClear is < 0 or > 240)
        {
            failed[target] = f with { FirstClear = clear ? now : -1 };
            return false;
        }
        return now - f.FirstClear >= 70;
    }
}
