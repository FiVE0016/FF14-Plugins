using LocalToolkit;

internal static class RevivalWindowTests
{
    internal static void Run(Action<bool, string> check)
    {
        var gate = new RevivalWindow();
        void Frame(bool down = false, bool fighting = true, bool drawn = false, bool allowed = false,
            bool buff = false, ulong actor = 1, uint job = 31, uint zone = 501, long duty = 4) =>
            gate.Observe(actor, job, zone, duty, down, fighting, drawn, allowed, buff);
        void Fall(bool allowed = true)
        {
            Frame(drawn: allowed);
            Frame(down: true, fighting: false, allowed: allowed);
            Frame(down: true, fighting: false);
        }
        check(RevivalWindow.IsProtection(418) && RevivalWindow.IsProtection(2648) &&
            !RevivalWindow.IsProtection(148) && !RevivalWindow.IsProtection(1140),
            "only real post-raise protection gates offensive actions");
        Fall();
        Frame(fighting: false, buff: true);
        check(gate.JustRaised && gate.Protected && gate.AllowMechanics && !gate.Continuing,
            "first living frame allows mechanics before the in-combat flag catches up");
        for (int i = 0; i < 1000; ++i) Frame(buff: true);
        check(!gate.JustRaised && gate.Protected && !gate.Continuing, "no timer can cut short raise protection");
        Frame();
        check(gate.Continuing && gate.AllowMechanics && !gate.Protected, "a sheathed raise resumes when protection fades");
        Frame(drawn: true);
        Frame();
        check(!gate.Continuing && !gate.AllowMechanics, "a deliberate re-sheathe still pauses");
        Fall(false);
        Frame(buff: true);
        Frame();
        check(!gate.Continuing, "a pause from before the death survives the raise");
        Fall();
        Frame();
        check(gate.Continuing, "a raise without a buff does not introduce a fixed delay");
        Frame(buff: true);
        check(gate.Protected && !gate.Continuing, "late protection interrupts automatic output");
        Frame(fighting: false);
        Frame();
        check(!gate.Continuing, "a wipe never leaks a sheathe exemption into a new fight");
        foreach (var edge in new Action[] { () => Frame(actor: 2), () => Frame(job: 33),
                     () => Frame(zone: 502), () => Frame(duty: 5), gate.Reset })
        {
            Fall();
            edge();
            Frame();
            check(!gate.Protected && !gate.Continuing, "revival cannot cross player, job, area, duty or logout");
        }
    }
}
