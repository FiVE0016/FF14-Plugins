using LocalToolkit;
using Delay = LocalToolkit.PvpSageLinkTiming.Delay;

internal static class SageTiming52Tests
{
    internal static void Run(Action<bool, string> check)
    {
        PvpSageLinkTiming t = default;
        check(t.Check(10000, 9500, false, false, false, false) == Delay.None, "initial Kardia needs no enemy");
        check(t.Check(10000, 8500, true, false, false, false) == Delay.NoTrigger, "no Dosis opportunity");
        check(t.Check(10000, 8500, true, false, true, false) == Delay.RecentLink, "avoid switching repeatedly");
        check(t.Check(11000, 8500, true, false, true, false) == Delay.None, "fresh Dosis opportunity");
        t.Confirm(29257, 10576);
        check(t.Check(11071, 9816, true, false, true, false) == Delay.Barrier, "SGE #282 wait for barrier");
        check(t.Check(11071, 9816, true, true, true, false) == Delay.None, "critical or selected ally wins");
        check(t.Check(11232, 9816, true, false, true, true) == Delay.None, "SGE #282 own barrier observed");
        check(t.Check(11526, 9816, true, false, true, false) == Delay.None, "lost shield bounded");
        t.Confirm(29256, 12500);
        t.Confirm(29264, 12900);
        check(t.Check(13100, 9816, true, false, true, false) == Delay.Heal, "Dosis heal not applied yet");
        check(t.Check(13300, 9816, true, false, true, false) == Delay.None, "heal time bound");
    }
}
