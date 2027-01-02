using LocalToolkit;

internal static class RaiseFlowTests
{
    internal static void Run(Action<bool, string> check)
    {
        const ulong body = 0x10000200, other = body + 1;
        foreach (var source in Enum.GetValues<RaiseSource>())
        {
            var flow = new RaiseFlow();
            foreach (var noTarget in new[] { 0UL, 0xE0000000UL, ulong.MaxValue })
                check(!flow.Begin(0, source, 24287, noTarget), "missing target blocks swift");
            check(flow.Begin(0, source, 24287, body) && flow.Commit(1, 7561, 19, false), "one swift");
            for (var i = 2; i < 302; ++i)
                check(!flow.Begin(i, source, 24287, body) && !flow.Commit(i, 7561, 20, false) &&
                    !flow.Commit(i, 24287, 21, true), "no double submit before status");
            check(!flow.Matches(7561, 18, 2) && !flow.Matches(24287, 19, 2) &&
                !flow.Matches(7561, 19, 0) && flow.Matches(7561, 19, 302), "scope, time and sequence");
            check(flow.Prepare(311) && !flow.Prepare(312) && !flow.Continue(source, 24287, other) &&
                !flow.Continue(source, 125, body) && flow.Continue(source, 24287, body), "pinned target and spell");
            check(flow.Eligible(650, body) == (source == RaiseSource.Wrath) && !flow.Eligible(650, other),
                "Wrath cannot claim another source's Swiftcast or redirect it");
            check(!flow.Commit(660, 7561, 20, false) && flow.Commit(670, 24287, 20, true) &&
                !flow.Commit(680, 24287, 21, true), "one follow-up after real buff");
            check(!flow.Matches(7561, 19, 700) && flow.Matches(24287, 20, 700), "late swift ignored");
            flow.Finish(705, true);
            check(!flow.Begin(705, source, 24287, body) && !flow.Begin(4704, source, 24287, body) &&
                flow.Begin(4705, source, 24287, body), "wait after confirmed cast");
            flow.Finish(4706, false);
            check(!flow.Begin(4900, source, 24287, body), "failure backoff");
            flow.Reset();
            check(flow.Begin(5000, source, 125, body) && flow.Commit(5050, 125, 8, false) &&
                flow.Matches(125, 8, 13100), "hardcast survives 8 seconds");
            flow.Reset();
            check(!flow.Matches(125, 8, 13200) && !flow.Prepare(13201), "switching zones cancels old replies");
            check(flow.Begin(14000, source, 173, body) && !flow.Commit(14900, 173, 1, true), "stale input expires");
            flow.ResetPending();
            check(flow.Begin(15000, source, 173, body) && flow.Commit(15001, 7561, 65535, false) &&
                !flow.Prepare(17301) && !flow.Continue(source, 173, body), "no follow on timeout");
        }
        // Reproduce 75 candidate passes with no usable instant and no action request.
        var waiting = new RaiseFlow();
        check(waiting.Begin(100, RaiseSource.Wrath, 7523, body) && waiting.WaitForWrathInstant(100) &&
            !waiting.Active && waiting.Expected == 0 && waiting.WaitingSpell == 7523,
            "unavailable Verraise does not create an in-flight request");
        var probes = 0;
        for (var i = 1; i <= 75; i++)
        {
            var now = 100 + i * 20;
            if (waiting.MayScanWrath(now))
            {
                probes++;
                check(!waiting.CheckWrathInstant(now, false), "missing instant still prevents candidate scan");
            }
            check(!waiting.Active && !waiting.ManualPending(now), "missing instant cannot hold player input or ordinary DPS");
        }
        check(probes is > 0 and <= 12, "75 candidate retries reduced to bounded readiness probes");
        check(waiting.MayScanWrath(1750) && waiting.CheckWrathInstant(1750, true) &&
            waiting.Begin(1750, RaiseSource.Wrath, 7523, body), "new proc reopens the same target without a false rejection timer");
        check(waiting.WaitForWrathInstant(1750) && waiting.Begin(1751, RaiseSource.Manual, 7523, body) &&
            waiting.WaitingSpell == 0 && waiting.ManualPending(1752), "the same manual target bypasses the automatic readiness hold");
        waiting.Reset();
        check(waiting.Begin(2000, RaiseSource.Wrath, 125, body) && waiting.WaitForWrathInstant(2000) &&
            waiting.MayScanWrath(4500) && waiting.WaitingSpell == 0, "retry original strategy after a bounded wait");
        check(waiting.Begin(4600, RaiseSource.Wrath, 125, body) && waiting.WaitForWrathInstant(4600), "new waiting epoch");
        waiting.Reset();
        check(waiting.MayScanWrath(4601) && waiting.WaitingSpell == 0, "zone or job change clears wait state");

        foreach (var manual in new[] { RaiseSource.Manual, RaiseSource.Macro })
        foreach (var source in new[] { RaiseSource.Party, RaiseSource.Wrath, RaiseSource.Alliance })
        {
            var f = new RaiseFlow();
            check(f.Begin(100, source, 7523, body) && f.Commit(110, 7561, 123, false) &&
                !f.WaitForWrathInstant(111) && !f.MayScanWrath(112) && !f.ManualPending(113), "Swiftcast in flight blocks second automatic raise");
            check(f.ReservingInstant(114) && !f.ReservingInstant(f.Until), "automatic raise reserves instant only until timeout");
            var deadline = f.Until;
            check(!f.TakePreparation(120, manual, 125, other) && !f.TakePreparation(120, manual, 7523, 0) &&
                !f.TakePreparation(120, RaiseSource.External, 7523, other) &&
                f.TakePreparation(120, manual, 7523, other) && f.Source == manual && f.Target == other &&
                f.Until == deadline && f.Matches(7561, 123, 130), "player takes over preparation without renewing or resending Swiftcast");
            check(f.Prepare(140) && !f.MayScanWrath(145) && f.ManualPending(1100) &&
                !f.TakePreparation(1101, manual, 7523, body) && !f.Commit(1102, 7561, 124, false),
                "manual follow-up protected past the short general window, repeated presses cannot redirect");
            check(f.Commit(1300, 7523, 124, true) && f.ManualPending(1310) && !f.ManualPending(f.Until) &&
                !f.TakePreparation(1320, manual, 7523, body), "already submitted raise cannot be retargeted and protection is bounded");
            f.Finish(1350, true);
            check(!f.ManualPending(1351) && f.MayScanWrath(1351), "confirmed manual raise releases other actions");
            f.Reset();
            check(f.Begin(1400, source, 7523, body) && f.Commit(1410, 7561, 125, false) &&
                f.Prepare(1510) && f.ReservingInstant(1511) && f.MayScanWrath(1520) == (source == RaiseSource.Wrath) &&
                f.TakePreparation(1530, manual, 7523, body) && f.Commit(2020, 7523, 126, true),
                "confirmed automatic preparation can be used once by a player");
            f.Reset();
            check(f.Begin(2100, source, 7523, body) && f.Commit(2110, 7523, 127, true) &&
                !f.ReservingInstant(2111) && !f.TakePreparation(2120, manual, 7523, other), "an automatic raise already sent is never issued twice");
        }
        var blocked = new RaiseFlow();
        blocked.Hold(100, body, false);
        check(!blocked.Begin(110, RaiseSource.Wrath, 125, other) &&
            blocked.Begin(110, RaiseSource.Manual, 125, other), "automatic backoff leaves another manual target usable");
        foreach (var code in new uint[] { 562, 563, 565, 566, 579 })
            check(RaiseFlow.Reason(code) != RaiseFlow.Reason(0), "known CN error " + code);
    }
}
