using LocalToolkit;

internal static class AutomationRecoveryTests
{
    internal static void Run(Action<bool, string> check)
    {
        const PvpControlMode one = PvpControlMode.OneKey;
        var controls = new PvpControl();
        PvpRunSession run = default;
        run.Observe(71, true);
        check(run.Active(71) && !run.Active(0) && !run.Active(72), "bind automatic scene to one live actor");
        check(!run.Select(false, 71) && !run.Select(true, 72) && !run.AcceptIpc(false, 71) &&
            !run.AcceptIpc(true, 72) && run.Active(71), "mode and IPC cannot release or replace an active owner");
        run.Observe(0, false);
        run.Observe(72, false);
        check(run.Requested && run.Active(71), "loading or another character's scene cannot end the owner's run");
        run.Observe(71, false);
        check(run.Requested && !run.Active(71) && !run.Stopped, "completed duel suspends live actions only");
        check(!run.Select(false, 71) && !run.Select(true, 72) && !run.AcceptIpc(false, 0) &&
            PvpTargetPolicy.SessionCommand("toggle", run.Requested) == PvpTargetPolicy.SessionAction.StopHint &&
            PvpTargetPolicy.SessionCommand("off", run.Requested) == PvpTargetPolicy.SessionAction.StopHint,
            "identity wait and scene suspension are protected just like an active session");
        run.Observe(72, true);
        check(!run.Active(72), "another character cannot inherit the suspended session");
        run.Observe(71, true);
        check(run.Active(71), "new scene of the original actor can resume");
        check(controls.Press(one, 100, 1313, 10, 33, 44, 0), "queued one-key request");
        run.Stop(controls);
        check(!controls.Pending && !controls.Consume(one, 110, 1313, 10, 33, 44, 0) &&
            !controls.Allow(one, false, true, 29247), "stop clears even a valid queued request");
        check(controls.Press(one, 300, 1313, 10, 33, 44, 0) && controls.Consume(one, 310, 1313, 10, 33, 44, 0),
            "simulate an in-flight one-key decision");
        run.Stop(controls);
        check(!controls.Allow(one, false, true, 29247), "stop also revokes the consumed submission token");
        var reloaded = new PvpRunSession(run.Stopped);
        check(!reloaded.AcceptIpc(true, 71), "no external restart after a stop");
        var selection = reloaded;
        check(selection.Select(false, 72) && !selection.Stopped && !selection.Requested &&
            controls.Press(one, 500, 1313, 10, 33, 44, 0) && controls.Consume(one, 530, 1313, 10, 33, 44, 0) &&
            controls.Allow(one, false, true, 29247) && !controls.Allow(one, false, true, 29247),
            "explicit one-key mode remains available after stopping, one token only");
        selection.Observe(72, true);
        check(!selection.Requested && !selection.AcceptIpc(true, 72),
            "selecting a manual mode after stop cannot reopen automatic control to scene or IPC");
        foreach (var actor in new ulong[] { 0, 71, 72, 71 })
        {
            reloaded.Observe(actor, true);
            check(reloaded.Stopped && !reloaded.Requested && !reloaded.Active(actor), "stop outranks login, reload, match or duel");
        }
        reloaded.Select(true, 71);
        check(reloaded.Active(71) && !controls.Pending, "explicit start only checks the current scene");

        check(PvpControl.MayScanNext(null, true, true, false, 12, 12), "pre-call target veto allows other live candidates");
        check(!PvpControl.MayScanNext(true, true, true, false, 12, 12) &&
            !PvpControl.MayScanNext(false, true, true, false, 12, 12), "every native submission consumes the decision");
        check(!PvpControl.MayScanNext(null, false, true, false, 12, 12) &&
            !PvpControl.MayScanNext(null, true, false, false, 12, 12) &&
            !PvpControl.MayScanNext(null, true, true, true, 12, 12) &&
            !PvpControl.MayScanNext(null, true, true, false, 12, 13), "no fallback for manual changes, queue, new sequence or one key");
        foreach (uint code in new uint[] { 563, 564 })
        {
            var stats = new PvpMatchStats();
            var aim = new PvpTargetRetry.Aim(55, 25, 12, default, new(12, 0, 0));
            stats.Submit(1000, 29404, 18, true, aim);
            check(!stats.Receive(new(1050, 29404, 19, code)) && stats.Waiting(1210, 17) &&
                !stats.TargetRetry.HasFailures, "foreign rejection cannot free an accepted action");
            check(stats.Receive(new(1220, 29404, 18, code)) && !stats.Waiting(1221, 18) &&
                !stats.Receive(new(1225, 29404, 18, code)), "exact target rejection resolves once");
            PvpTargetRetry.Decision Probe(long time, ulong target) => stats.TargetRetry.Check(time, target, 25, 12, default, aim.Position);
            check(Probe(1230, 55) == PvpTargetRetry.Decision.Unavailable && Probe(1230, 56) == PvpTargetRetry.Decision.Allow,
                "target-specific pause leaves other opponents eligible");
            stats.Submit(1250, 29405, 19, true, aim with { Target = 56 });
            check(stats.Receive(new(1400, 29405, 19)) && !stats.Receive(new(1401, 29405, 19)) &&
                stats.Rows[29405].Confirmed == 1 && stats.Rows[29404].ServerRejects == 1, "fresh candidate finishes once");
            check(Probe(1669, 55) == PvpTargetRetry.Decision.Unavailable && Probe(1670, 55) == PvpTargetRetry.Decision.Allow,
                "target-specific pause expires after 450 ms");
        }
        var local = new PvpMatchStats();
        local.Submit(100, 29405, 0, false);
        check(local.Waiting(299, 0) && !local.Waiting(300, 0), "local rejection frees unrelated decisions at the next normal poll");
        local.Uncertain(500, 29404);
        check(!local.Receive(new(570, 29404, 44)) && local.Rows[29404].Unknown == 1 &&
            local.Waiting(1599, 44) && !local.Waiting(1600, 44), "unowned result is never claimed or immediately retried");
        check(reloaded.Active(71), "individual recovery exhaustion preserves the combat session");
    }
}
