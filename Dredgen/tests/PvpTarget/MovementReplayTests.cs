using System.Numerics;
using LocalToolkit;
using Control = LocalToolkit.PvpPursuitControl;
using Input = LocalToolkit.PvpPursuitInput;
using Step = LocalToolkit.PvpPursuitStep;

internal static class MovementReplayTests
{
    // Synthetic millisecond timelines. Use the production decisions without attaching to a client.
    internal static void Run(Action<bool, string> check)
    {
        foreach (var (id, job) in new[] { (29550u, 39u), (41506u, 33u) })
        {
            var origin = new Vector3(2, 3, 4);
            var options = PvpDashSettings.Default with { ReturnSeconds = 1 };
            PvpDashOrigin Request(bool auto = true, bool ok = true, ushort before = 16, ushort after = 17) =>
                PvpDashOrigin.Request(id, 10, 1313, job, origin, 1000, auto, ok, before, after);
            var pending = Request();
            var success = new PvpMatchStats.Reply(1110, id, 17);
            bool Allowed(PvpDashOrigin state, long at = 1150) => state.Allows(id + 1, 10, 1313, job, options, at);
            check(Request(auto: false) == default && Request(ok: false) == default &&
                Request(after: 16) == default && Request(after: 18) == default &&
                Request(before: ushort.MaxValue, after: 0) == default &&
                Request(before: ushort.MaxValue, after: 1).Sequence == 1, "only one accepted automatic dash advances the sequence");
            check(PvpDashOrigin.Request(id, 0, 1313, job, origin, 1000, true, true, 16, 17) == default &&
                PvpDashOrigin.Request(id, 10, 0, job, origin, 1000, true, true, 16, 17) == default &&
                PvpDashOrigin.Request(id, 10, 1313, job + 1, origin, 1000, true, true, 16, 17) == default &&
                PvpDashOrigin.Request(id, 10, 1313, job, new(float.NaN), 1000, true, true, 16, 17) == default,
                "ignore unverified origin, owner, job or zone");
            check(!Allowed(pending) && pending.Receive(10, 1313, success with { Sequence = 16 }) == pending &&
                pending.Receive(10, 1313, success with { At = 999 }) == pending, "transformation or old feedback alone cannot arm return");
            foreach (var invalid in new[] { success with { Action = id + 1 }, success with { Error = 1 },
                         success with { At = 4001 }, success with { OwnedPet = true }, success with { OwnedTurret = true } })
                check(pending.Receive(10, 1313, invalid).Receive(10, 1313, success) == default,
                    "a conflicting receipt cannot be repaired by a late duplicate");
            check(pending.Receive(11, 1313, success) == default && pending.Receive(10, 1314, success) == default,
                "reject receipts crossing match boundaries");
            var confirmed = pending.Receive(10, 1313, success).Receive(10, 1313, success with { At = 1590 });
            check(confirmed.Position == origin && Allowed(confirmed, 2000) && !Allowed(confirmed, 2001) &&
                !confirmed.Allows(id, 10, 1313, job, options, 1400) && !confirmed.Allows(id + 1, 11, 1313, job, options, 1400) &&
                !confirmed.Allows(id + 1, 10, 1314, job, options, 1400) && !confirmed.Allows(id + 1, 10, 1313, job + 1, options, 1400) &&
                !confirmed.Allows(id + 1, 10, 1313, job, options with { Return = false }, 1400),
                "paired return only, measured from the original send even after a duplicate");
            confirmed = default; // consumed on submission, or revoked by an external dash
            check(!Allowed(confirmed.Receive(10, 1313, success with { At = 1690 }), 1700), "late feedback cannot rearm a consumed return");
        }

        check(Control.Input(true, false, 1, 0) == Input.Free && Control.Input(true, false, 1, 2) == Input.Free &&
            Control.Input(true, false, 9, 8) == Input.Steering && Control.Input(true, true, 0, 0) == Input.OtherAction &&
            Control.Input(false, false, 1, 1) == Input.Unavailable, "match actual keys and honor a queue, typing or focus loss");
        foreach (var source in new[] { Input.Steering, Input.OtherAction, Input.Unavailable })
        {
            Control chase = default;
            chase.Begin(55, 10, 1313, 39, 1000, 4500);
            check(chase.Observe(Step.Active, 1016) && chase.ReleaseFor(source, 1032) && !chase.CanDash &&
                !chase.CanCheckGround(1032), "input takes over before pursuit dash and movement");
            chase.Begin(55, 10, 1313, 39, 1320, 4480);
            check(chase.ReleaseFor(Input.Free, 1320) && !chase.TakeDash() && !chase.Observe(Step.Active, 1336) &&
                chase.ReleasedFor == source, "key-up, same cast reacquisition and a stale query cannot steal control");
            check(chase.ReleaseFor(Input.Free, 1569) && chase.ReleaseFor(source, 1570) &&
                chase.ReleaseFor(Input.Free, 1590) && !chase.ReleaseFor(Input.Free, 1840) &&
                chase.CanCheckGround(1840) && chase.TakeDash(), "stable release resumes fresh assessment after a second press");
            check(chase.ReleaseFor(source, 1900) && chase.ReleaseFor(Input.Free, 1930) &&
                !chase.ReleaseFor(Input.Free, 2180) && chase.CanCheckGround(2180) && !chase.TakeDash(),
                "resuming never reloads a consumed dash");
            chase.Begin(55, 10, 1313, 39, 5000, 8650);
            check(chase.CanCheckGround(5016) && chase.TakeDash() && !chase.TakeDash() && !chase.CanDash,
                "new cast grants just one pursuit dash attempt, even with no reply");
        }

        Control route = default;
        route.Begin(55, 10, 1313, 39, 1000, 4800);
        var pendingPath = new TaskCompletionSource();
        check(!route.Observe(Step.Waiting, 1000) && !route.CanCheckGround(1249) && route.CanCheckGround(1250) &&
            route.Observe(Control.Query(pendingPath.Task, 550), 1800), "temporarily busy engine does not spend the one recalculation");
        check(!route.Observe(Control.Query(pendingPath.Task, 551), 1801) && !route.CanCheckGround(2050) &&
            route.CanCheckGround(2051), "time out a pending calculation, wait 250 ms and rescan");
        var decline = Task.FromException(new NavigationDeclined("no path"));
        check(!route.Observe(Control.Query(decline, 12), 2063) && !route.CanCheckGround(3500) &&
            route.CanDash && !route.Yielded, "second failed calculation ends ground search only");
        pendingPath.SetCanceled();
        foreach (var interrupt in new[] { Control.Query(pendingPath.Task, 750),
                     Control.Query(Task.FromException(new InvalidOperationException()), 770), Step.Interrupted })
        {
            route = default;
            route.Begin(55, 10, 1313, 39, 1000, 4800);
            check(route.Observe(Step.Active, 1016) && !route.Observe(interrupt, 1800) &&
                route.ReleasedFor == Input.RouteInterrupted && !route.CanCheckGround(2051) && !route.TakeDash(),
                "late cancellation, unknown fault or lost plan pause both movement channels");
            check(route.ReleaseFor(Input.Free, 2060) && route.ReleaseFor(Input.Free, 2759) &&
                !route.ReleaseFor(Input.Free, 2760) && route.CanCheckGround(2760),
                "navigation interruption requires a longer idle interval before a fresh assessment");
        }
        route.Begin(56, 10, 1313, 39, 2000, 4800);
        check(route.Observe(Step.Active, 2016) && !route.Observe(Step.NextSegment, 2400) && route.CanCheckGround(2650) &&
            !route.Observe(Step.Finished, 3000) && !route.CanCheckGround(3350), "allow a validated short segment, stop on final arrival");
    }
}
