namespace LocalToolkit;

// Each sample is from one framework frame. A request, a cast effect and the
// actual mounted state arrive separately and may straddle multiple polls.
internal sealed class PvpMountProtection
{
    internal enum Phase { Free, Requested, Queued, Casting, Transition, Mounted, Passenger, Siege, Mech, Settling }
    internal readonly record struct Sample(bool Mounted, bool Passenger, bool Siege, bool Mech,
        bool Queued, bool Casting, bool Transition);

    private long waitUntil, settleUntil;
    internal Phase Current { get; private set; }
    internal bool Protected => Current != Phase.Free;
    internal bool Riding => Current is Phase.Mounted or Phase.Passenger or Phase.Siege or Phase.Mech;

    internal void Reset()
    {
        waitUntil = settleUntil = 0;
        Current = Phase.Free;
    }

    internal void Request(long now, bool dismount, bool accepted)
    {
        if (Riding) return; // The same button toggles dismount. Wait for the actual falling edge.
        if (dismount)
        {
            settleUntil = Math.Max(settleUntil, now + 500);
            if (!Protected) Current = Phase.Settling;
            return;
        }
        // false can also mean another plugin took the input. Never shorten an
        // earlier window, and bound the delay when nothing follows a rejected key.
        waitUntil = Math.Max(waitUntil, now + (accepted ? 2500 : 350));
        if (Current is Phase.Free or Phase.Settling) Current = Phase.Requested;
    }

    internal void Effect(long at)
    {
        if (!Riding && Current != Phase.Settling) waitUntil = Math.Max(waitUntil, at + 1250);
    }

    internal Phase Observe(long now, Sample frame)
    {
        // Only a real state transition proves boarding. A mount action effect
        // alone was also seen on a failed ride.
        var riding = frame.Passenger ? Phase.Passenger : frame.Siege ? Phase.Siege :
            frame.Mech ? Phase.Mech : frame.Mounted ? Phase.Mounted : Phase.Free;
        if (riding != Phase.Free)
        {
            waitUntil = settleUntil = 0;
            return Current = riding;
        }
        if (Riding) settleUntil = now + 500;
        if (frame.Casting || frame.Queued)
        {
            waitUntil = Math.Max(waitUntil, now + 1250);
            return Current = frame.Casting ? Phase.Casting : Phase.Queued;
        }
        if (frame.Transition)
        {
            settleUntil = now + 500;
            return Current = Phase.Transition;
        }
        return Current = now < waitUntil ? Phase.Requested :
            now < settleUntil ? Phase.Settling : Phase.Free;
    }

    internal static string Describe(Phase phase) => phase switch
    {
        Phase.Requested => "等待骑乘状态",
        Phase.Queued => "骑乘已排队",
        Phase.Casting => "上坐骑读条",
        Phase.Transition => "上下坐骑过渡",
        Phase.Mounted => "骑乘中",
        Phase.Passenger => "搭乘他人坐骑",
        Phase.Siege => "操作攻城器械",
        Phase.Mech => "驾驶机甲",
        Phase.Settling => "等待下骑状态稳定",
        _ => "已解除",
    };
}
