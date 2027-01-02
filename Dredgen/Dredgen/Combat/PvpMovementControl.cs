using System.Numerics;

namespace LocalToolkit;

// A transformed return button does not identify who used the outward dash.
// Only a single automatic request with its own successful effect can grant a return.
internal readonly record struct PvpDashOrigin(uint Action, uint Owner, uint Zone, uint Job,
    Vector3 Position, long At, ushort Sequence, bool Confirmed = false)
{
    internal static PvpDashOrigin Request(uint id, uint owner, uint zone, uint job, Vector3 origin, long at,
        bool automatic, bool accepted, ushort before, ushort after)
    {
        if (!automatic || !accepted || (id, job) is not ((29550, 39) or (41506, 33)) ||
            owner is 0 or 0xE0000000 || zone == 0 || !float.IsFinite(origin.LengthSquared()) ||
            after == 0 || after != (before == ushort.MaxValue ? 1 : before + 1)) return default;
        return new(id, owner, zone, job, origin, at, after);
    }

    internal PvpDashOrigin Receive(uint owner, uint zone, PvpMatchStats.Reply reply)
    {
        if (Sequence == 0 || reply.Sequence != Sequence || reply.At < At) return this;
        if (owner != Owner || zone != Zone || reply.Action != Action || reply.Error != 0 ||
            reply.At - At > 3000 || reply.OwnedPet || reply.OwnedTurret) return default;
        return this with { Confirmed = true };
    }

    internal bool Allows(uint id, uint owner, uint zone, uint job, PvpDashSettings options, long now) =>
        Confirmed && id == Action + 1 && Owner == owner && Zone == zone && Job == job && options.CanReturn(At, now);
}

// Bound retries to one drinker's current cast. No saved target, waypoint,
// ability or input is replayed. A fresh scan must choose and verify the next route.
internal enum PvpPursuitStep { Waiting, Active, Declined, NextSegment, Finished, Interrupted }
internal enum PvpPursuitInput { Free, Steering, OtherAction, Unavailable, RouteInterrupted }

internal struct PvpPursuitControl
{
    private (ulong Target, uint Owner, uint Zone, uint Job) cast;
    private long expires;
    private long retryAt;
    private long freeSince;
    private bool retried, groundFinished, dashAttempted;
    internal PvpPursuitInput ReleasedFor { get; private set; }
    internal bool Yielded => ReleasedFor != PvpPursuitInput.Free;
    internal bool CanDash => !Yielded && !dashAttempted;
    internal bool CanCheckGround(long now) => !Yielded && !groundFinished && now >= retryAt;

    internal void Begin(ulong target, uint owner, uint zone, uint job, long now, long until)
    {
        // A soft target, cast or sensor gap may briefly remove the same drinker from the scan.
        if (cast == (target, owner, zone, job) && now < expires && Math.Abs(until - expires) <= 400) return;
        this = default;
        cast = (target, owner, zone, job);
        expires = until;
    }

    internal static PvpPursuitInput Input(bool available, bool occupied, int gameKeys, int physicalKeys) =>
        !available ? PvpPursuitInput.Unavailable :
        occupied ? PvpPursuitInput.OtherAction :
        (gameKeys & physicalKeys) != 0 ? PvpPursuitInput.Steering : PvpPursuitInput.Free;

    internal bool ReleaseFor(PvpPursuitInput input, long now)
    {
        if (input != PvpPursuitInput.Free)
        {
            ReleasedFor = input;
            freeSince = -1;
        }
        else if (Yielded)
        {
            if (freeSince < 0) freeSince = now;
            // A pause never replenishes a spent dash. Resume by a new live
            // scan, with no stored coordinates, ticket or action to replay.
            if (now - freeSince >= (ReleasedFor == PvpPursuitInput.RouteInterrupted ? 700 : 250))
                ReleasedFor = PvpPursuitInput.Free;
        }
        return Yielded;
    }

    internal bool TakeDash()
    {
        if (!CanDash) return false;
        dashAttempted = true;
        return true;
    }

    internal static PvpPursuitStep Query(Task task, long elapsed)
    {
        // Cancellation provenance cannot be inferred from elapsed time.
        if (task.IsCanceled) return PvpPursuitStep.Interrupted;
        if (task.IsFaulted)
            return task.Exception?.InnerExceptions is [NavigationDeclined] ?
                PvpPursuitStep.Declined : PvpPursuitStep.Interrupted;
        return elapsed > 550 ? PvpPursuitStep.Declined : PvpPursuitStep.Active;
    }

    internal bool Observe(PvpPursuitStep step, long now)
    {
        if (Yielded || groundFinished) return false;
        switch (step)
        {
            case PvpPursuitStep.Active: return true;
            case PvpPursuitStep.Waiting:
            case PvpPursuitStep.NextSegment: retryAt = now + 250; break;
            case PvpPursuitStep.Declined:
                if (retried) groundFinished = true;
                else { retried = true; retryAt = now + 250; }
                break;
            case PvpPursuitStep.Finished: groundFinished = true; break;
            default: ReleaseFor(PvpPursuitInput.RouteInterrupted, now); break;
        }
        return false;
    }
}
