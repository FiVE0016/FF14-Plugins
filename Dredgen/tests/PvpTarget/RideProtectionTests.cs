using LocalToolkit;
using Phase = LocalToolkit.PvpMountProtection.Phase;
using Sample = LocalToolkit.PvpMountProtection.Sample;

internal static class RideProtectionTests
{
    internal static void Run(Action<bool, string> check)
    {
        var g = new PvpMountProtection();
        Sample clear = default;
        check(!g.Protected && g.Observe(100, clear) == Phase.Free, "no mount hold out of the box");
        var riding = clear with { Mounted = true };
        // Anonymous request-to-effect, request-to-state, time riding from
        // the five consecutive short crab rides and the two fastest later rides.
        foreach (var (effect, board, duration) in new[]
            {
                (1028,1639,232), (1111,1673,131), (1129,1714,139), (1072,1636,204),
                (1124,1677,197), (1051,1611,121), (1055,1593,126)
            })
        {
            g.Reset();
            g.Request(0, false, false);
            g.Request(1, false, true);
            check(g.Protected && g.Observe(2, clear) == Phase.Requested, "external or automatic input holds immediately");
            check(g.Observe(80, clear with { Casting = true }) == Phase.Casting, "native cast starts");
            g.Effect(effect);
            check(g.Observe(effect, clear) == Phase.Requested && !g.Riding, "effect alone never counts as riding");
            for (int t = effect + 1; t < board; t += 16)
                check(g.Observe(t, clear) == Phase.Requested, $"no sprint, heal or attack in {board-effect}ms gap");
            check(g.Observe(board, riding) == Phase.Mounted && g.Riding, $"boarded for {duration}ms");
            g.Request(board + 40, true, true);
            check(g.Riding, "manual dismount does not prematurely release automatic actions");
            var fall = board + duration;
            check(g.Observe(fall, clear) == Phase.Settling && g.Observe(fall + 499, clear) == Phase.Settling &&
                g.Observe(fall + 500, clear) == Phase.Free, $"settle after {duration}ms ride");
        }
        g.Reset();
        g.Request(200, false, false);
        check(g.Observe(549, clear) == Phase.Requested && g.Observe(550, clear) == Phase.Free, "bounded local rejection");
        g.Request(600, false, true);
        g.Request(650, false, false);
        check(g.Observe(3099, clear) == Phase.Requested && g.Observe(3100, clear) == Phase.Free,
            "dropped acknowledgement expires, repeated rejection cannot shorten active protection");
        g.Effect(4000);
        check(g.Observe(5249, clear) == Phase.Requested && !g.Riding && g.Observe(5250, clear) == Phase.Free,
            "standalone effect does not leave permanent protection or count boarding");
        foreach (var (sample, phase) in new[]
            {
                (clear with { Passenger = true, Mounted = true }, Phase.Passenger),
                (clear with { Siege = true }, Phase.Siege), (clear with { Mech = true }, Phase.Mech),
                (clear with { Mounted = true }, Phase.Mounted),
            })
        {
            g.Reset();
            check(g.Observe(1000, sample) == phase && g.Riding && g.Protected, "special ride without local request " + phase);
            check(g.Observe(15000, sample) == phase, "no expiry while mounted " + phase);
            var transition = clear with { Transition = true };
            check(g.Observe(15100, transition) == Phase.Transition &&
                g.Observe(15900, transition) == Phase.Transition && g.Observe(16399, clear) == Phase.Settling &&
                g.Observe(16400, clear) == Phase.Free, "long transition " + phase);
        }
        check(g.Observe(20000, clear with { Queued = true }) == Phase.Queued &&
            g.Observe(24000, clear with { Casting = true }) == Phase.Casting &&
            g.Observe(25249, clear) == Phase.Requested && g.Observe(25250, clear) == Phase.Free,
            "queued mount and interrupted cast with no observed input");
        g.Observe(26000, riding);
        g.Reset();
        check(!g.Protected && !g.Riding && g.Observe(26001, clear) == Phase.Free,
            "zone, identity or toggle clears pending state");
    }
}
