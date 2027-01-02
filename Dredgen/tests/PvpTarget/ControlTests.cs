using LocalToolkit;
using static LocalToolkit.PvpControlMode;

internal static class ControlTests
{
    internal static void Run(Action<bool, string> check)
    {
        var c = new PvpControl();
        const uint zone = 1313, me = 12, job = 40, skill = 29257;
        foreach (var mode in Enum.GetValues<PvpControlMode>())
        {
            check(!c.Allow(mode, false, false, skill) && !c.Allow(mode, false, true, skill),
                $"No accidental submission from {mode}");
            check(c.Allow(mode, true, false, skill) == (mode == Automatic), $"Only Auto can repeatedly spend {mode}");
            check(!PvpControl.Coordinate(mode, true, false, false, true) &&
                !PvpControl.Coordinate(mode, true, true, true, true) &&
                !PvpControl.Coordinate(mode, true, true, false, false), $"No leases in PvE, maintenance or opt out {mode}");
            check(PvpControl.Coordinate(mode, true, true, false, true) == (mode is Automatic or OneKey) &&
                PvpControl.Coordinate(mode, false, true, false, true) == (mode == OneKey), $"Coordinate modes {mode}");
            if (mode != OneKey) check(!c.Press(mode, 0, zone, me, job, 0, 0), $"Disabled trigger {mode}");
        }
        check(!c.Press(OneKey, 1, 0, me, job, 0, 0) && !c.Press(OneKey, 2, zone, 0, job, 0, 0),
            "No press without a zone and owner");
        check(c.Press(OneKey, 100, zone, me, job, 7, 0) && !c.Press(OneKey, 101, zone, me, job, 7, 0) &&
            c.Consume(OneKey, 118, zone, me, job, 7, 0) && !c.Pending &&
            c.Allow(OneKey, false, true, skill) && !c.Allow(OneKey, false, true, 29055) &&
            !c.Consume(OneKey, 119, zone, me, job, 7, 0), "One press is consumed only once even across action paths");
        check(!c.Press(OneKey, 120, zone, me, job, 7, 0), "No bounce");
        for (var i = 0; i < 7; i++)
        {
            var now = 400 + 300 * i;
            check(c.Press(OneKey, now, zone, me, job, 7, 0) &&
                !c.Consume(i == 0 ? Off : OneKey, now + (i == 1 ? 201 : 10),
                    i == 2 ? 1u : zone, i == 3 ? 33u : me, i == 4 ? 21u : job, i == 5 ? 6u : 7u, i == 6 ? 4u : 0u) &&
                !c.Allow(OneKey, false, true, skill) && !c.Pending, $"No stale one-key request after change {i}");
        }
        check(c.Press(OneKey, 3000, zone, me, job, 0, 0) && c.Consume(OneKey, 3010, zone, me, job, 0, 0),
            "Empty-target press with smart targeting");
        c.Clear();
        check(!c.Allow(OneKey, false, true, skill) && !c.Allow(Recommend, true, false, skill),
            "A failed decision cannot send on a later tick, recommendation cannot execute");
    }
}
