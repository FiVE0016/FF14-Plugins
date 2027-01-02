using LocalToolkit;

internal static class DutyCountdownTests
{
    private static DutyCountdownPolicy Enter()
    {
        var policy = new DutyCountdownPolicy();
        policy.Sync(true, true, false, 101, 501);
        return policy;
    }

    internal static void Run(Action<bool, string> check)
    {
        for (var mask = 0; mask < 16; ++mask)
        {
            var duty = Enter();
            bool Ready(float? seconds) => duty.CanPrepare((mask & 1) != 0, (mask & 2) != 0,
                (mask & 4) != 0, (mask & 8) != 0, seconds);
            check(!Ready(15f), "no preparation before a real countdown " + mask);
            duty.Message(5255);
            check(Ready(15f) == (mask == 15) && duty.Blocked(true), "four independent preparation conditions " + mask);
            check(!Ready(null) && !Ready(float.NaN) && !Ready(0f) && !Ready(30.1f),
                "no active timer means no preparation " + mask);
            duty.Message(5257);
            check(!Ready(3f) && duty.Blocked(true), "cancel closes preparation despite a trailing timer " + mask);
            duty.Message(5262);
            check(Ready(0.2f) == (mask == 15) && duty.Blocked(true), "restart can prepare but cannot attack " + mask);
            duty.Message(5264);
            check(!Ready(1f) && !duty.Blocked(true), "after a full countdown normal settings take over " + mask);
        }
        var draw = Enter();
        draw.Observe(12f);
        check(draw.CanPrepare(true, true, true, true, 11) && !draw.CanPrepare(true, true, true, false, 10) &&
            draw.CanPrepare(true, true, true, true, 9) && draw.Blocked(true),
            "draw, sheathe and redraw during one countdown never release attack automation");
        var p = new DutyCountdownPolicy();
        p.Sync(true, false, false, 0, 501);
        p.Message(5255);
        p.Observe(10f);
        p.Message(5256);
        check(!p.InDuty && !p.Complete && !p.Counting && !p.Blocked(true), "ignore countdown outside a duty");
        p.Sync(true, true, false, 0, 501);
        check(p.InDuty && !p.Complete && !p.Counting && p.Blocked(true), "duty flag alone begins the wait");
        p.Message(0);
        p.Message(uint.MaxValue);
        p.Message(5256);
        p.Message(5264);
        check(p.Blocked(true) && !p.Complete, "an isolated finish cannot release the first pull");

        // A late join can miss the start announcement and receive only a progress message.
        foreach (var candidate in new uint[] { 1990, 5255, 5262, 5260, 5261, 5263 })
        foreach (var finish in new uint[] { 5256, 5264 })
        {
            p = Enter();
            check(DutyCountdownPolicy.Relevant(candidate) && DutyCountdownPolicy.Relevant(finish),
                $"accept countdown log message pair {candidate} -> {finish}");
            p.Message(candidate);
            check(p.Counting && p.Blocked(true) && !p.Complete, $"countdown {candidate} still blocks automation");
            p.Message(finish);
            check(p.Complete && !p.Blocked(true) && !p.Counting, $"confirmed finish {candidate} -> {finish}");
        }

        foreach (var invalid in new float?[] { null, 0f, -1f, 30.01f, float.NaN, float.PositiveInfinity })
        {
            p = Enter();
            p.Observe(invalid);
            p.Message(5264);
            check(p.Blocked(true) && !p.Counting && !p.Complete, $"invalid timer {invalid} cannot arm a finish");
        }
        foreach (var seconds in new[] { 0.01f, 15.5f, 30f })
        {
            p = Enter();
            p.Observe(seconds);
            check(p.Counting && p.Blocked(true), $"active timer {seconds} arms the current duty");
            p.Message(5264);
            check(p.Complete && !p.Blocked(true), $"confirmed finish after observing {seconds} seconds");
        }

        p = Enter();
        p.Observe(1f);
        p.Observe(0f);
        p.Observe(null);
        p.Sync(true, true, false, 101, 501);
        check(p.Blocked(true) && !p.Complete, "a disappearing or expired timer cannot release automation");
        p.Message(5255);
        p.Message(5257);
        check(DutyCountdownPolicy.Relevant(5257) && !DutyCountdownPolicy.Relevant(0) &&
            !DutyCountdownPolicy.Relevant(uint.MaxValue), "filter cancellation and unrelated game messages");
        p.Observe(1f);
        p.Message(5263);
        p.Message(5256);
        p.Message(5264);
        check(!p.Counting && !p.Complete && p.Blocked(true), "cancel followed by stray finishes remains blocked");
        p.Message(5262);
        p.Message(5264);
        check(p.Complete && !p.Blocked(true), "a new countdown after cancellation can finish");
        p.Message(5255);
        p.Observe(5f);
        p.Message(5257);
        check(p.Complete && !p.Blocked(true), "later countdowns and cancellations cannot undo the first finish");

        // Loading and moving between maps within a duty must not re-arm the gate.
        p.Sync(true, false, true, 0, 0);
        p.Sync(true, true, false, 101, 502);
        p.Sync(true, true, false, 101, 502);
        check(p.InDuty && p.Complete && !p.Blocked(true), "same duty retains completion across loading and a wipe");
        p.Sync(true, true, false, 102, 502);
        check(p.InDuty && p.Blocked(true) && !p.Complete, "a distinct duty can use the same map");
        p.Message(5255);
        p.Sync(true, false, false, 103, 502);
        p.Message(5256);
        check(p.InDuty && !p.Counting && p.Blocked(true), "a pending countdown cannot cross duty identities");
        p.Message(5260);
        p.Sync(true, false, false, 0, 502);
        check(!p.InDuty && !p.Counting && !p.Complete && !p.Blocked(true), "stable duty exit clears a pending countdown");
        p.Sync(true, false, false, 103, 502);
        check(p.InDuty && p.Blocked(true) && !p.Blocked(false), "content alone starts a new wait, disabled is permissive");
        p.Message(5255);
        check(!p.Blocked(false) && p.Counting && p.Blocked(true), "disabling never clears a countdown in progress");
        p.Message(5256);
        check(!p.Blocked(false) && !p.Blocked(true) && p.Complete, "completion survives re-enabling the feature");
        p.Sync(false, true, true, 103, 502);
        check(!p.InDuty && !p.Complete && !p.Counting && !p.Blocked(true), "logout clears even stale bound or loading flags");
        p.Sync(true, true, false, 103, 502);
        check(p.Blocked(true), "logging back in cannot inherit a prior session's completion");
        p = Enter();
        check(!p.Blocked(false), "a disabled gate permits actions immediately on entry");
        p.Message(5262);
        p.Message(5264);
        check(!p.Blocked(true) && p.Complete, "a full countdown while disabled counts toward the current duty");
        p.Sync(true, false, false, 0, 501);
        p.Sync(true, true, false, 0, 501);
        check(p.Blocked(true) && !p.Complete, "exit and re-entry to the same duty starts another wait");
        p.Message(5255);
        p.Message(5256);
        p.Sync(true, true, false, 101, 501);
        check(p.Complete && !p.Blocked(true), "late duty identification retains the confirmed finish");
        p = Enter();
        p.Observe(5f);
        p.Message(5257);
        p.Observe(4f);
        check(!p.Counting && p.Blocked(true), "a trailing timer frame after cancellation cannot rearm the gate");
        p.Observe(null);
        p.Observe(12f);
        p.Message(5256);
        check(p.Complete && !p.Blocked(true), "a new timer after cancellation and a clean gap can finish");
    }
}
