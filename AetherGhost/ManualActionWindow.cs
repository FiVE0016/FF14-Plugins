namespace LocalToolkit;

internal enum VisitInputSource { Manual, NativeSpell, BmrSpell }

internal readonly record struct VisitInputStamp(long Inputs, long Overrides)
{
    internal long NativeTeleports { get; private init; }
    internal long BmrTeleports { get; private init; }
    internal uint LastKind {get; private init;}
    internal uint LastId {get; private init;}
    // BMR may see Teleport before the native hook, or both hooks can see it.
    // Preserve every unrelated press even when it arrives in that same frame.
    internal VisitInputStamp Next(uint action, VisitInputSource source,uint kind=1)
    {
        var candidate = action == 5 && source is VisitInputSource.NativeSpell or VisitInputSource.BmrSpell;
        return this with
        {
            LastKind=kind,LastId=action,
            Inputs = Inputs + 1, Overrides = Overrides + (candidate ? 0 : 1),
            NativeTeleports = NativeTeleports + (candidate && source == VisitInputSource.NativeSpell ? 1 : 0),
            BmrTeleports = BmrTeleports + (candidate && source == VisitInputSource.BmrSpell ? 1 : 0),
        };
    }

    internal bool Interrupts(VisitInputStamp earlier, bool ownedRoute, string? stage) =>
        Overrides != earlier.Overrides || Inputs != earlier.Inputs && (!ownedRoute || stage != "Teleporting");
}

// Telepo can surface action 5 through both hooks on later frames. Scope
// that acknowledgement to a single accepted request in its original zone.
internal enum TransferInput { Interrupt, Own, Observe }

internal readonly record struct NativeTeleportReceipt(long At, uint Origin, VisitInputStamp Before)
{
    internal bool Accepts(VisitInputStamp current, long now, uint zone, bool pending) =>
        Review(current, now, zone, pending) == TransferInput.Own;

    internal TransferInput Review(VisitInputStamp current, long now, uint zone, bool pending)
    {
        if (!pending || Origin == 0 || zone != Origin || now < At || current.Overrides != Before.Overrides)
            return TransferInput.Interrupt;
        var native = current.NativeTeleports - Before.NativeTeleports;
        var bmr = current.BmrTeleports - Before.BmrTeleports;
        if (native < 0 || bmr < 0 || native + bmr == 0 || native + bmr != current.Inputs - Before.Inputs)
            return TransferInput.Interrupt;
        if (now - At <= 1500 && native <= 1 && bmr <= 1) return TransferInput.Own;
        // An already submitted transfer can only be observed. No new action
        // is allowed until the expected landing is independently confirmed.
        return now - At <= 6000 && native + bmr <= 4 ? TransferInput.Observe : TransferInput.Interrupt;
    }
}

// This is an input grace period, never a second action queue. Only extend it for a
// native state observed after a player input. A new button always wins immediately.
internal sealed class ManualActionWindow
{
    private long until, checkUntil;
    private bool following;
    private readonly (uint Action, ulong Target, long Until)[] failures = new (uint, ulong, long)[8];
    private int cursor;

    internal void Press(long now, int hold)
    {
        until = now + Math.Clamp(hold, 250, 1500);
        checkUntil = now + 30000;
        following = true;
    }

    internal bool Held(long now) => now < until;
    internal bool Tracking(long now) => following && now < checkUntil;

    internal void Update(long now, bool queued, bool aiming, bool casting, bool manualQueue)
    {
        if (!Tracking(now)) return;
        if (queued || aiming || casting || manualQueue)
            until = Math.Max(until, now + 120);
        else if (now >= until) following = false;
    }

    internal void Denied(long now, uint action, ulong target)
    {
        if (action == 0 || !Explicit(target)) return;
        failures[cursor++ & 7] = (action, target, now + 450);
    }

    internal void StateDenied(long now, uint action, ulong target)
    {
        if (action != 0) failures[cursor++ & 7] = (action, target, now + 180);
    }

    internal bool Waiting(long now, uint action, ulong target)
    {
        foreach (var entry in failures)
            if (now < entry.Until && entry.Action == action && entry.Target == target) return true;
        return false;
    }

    internal static bool Explicit(ulong target) => target is not (0 or 0xE0000000 or ulong.MaxValue);

    internal void Reset()
    {
        following = false;
        until = checkUntil = cursor = 0;
        Array.Clear(failures);
    }
}
