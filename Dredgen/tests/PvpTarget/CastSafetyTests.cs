using System.Numerics;
using LocalToolkit;
using Reason = LocalToolkit.PvpCastSafety.Reason;

internal static class CastSafetyTests
{
    internal static void Run(Action<bool, string> check)
    {
        const uint dosis = 29256, flare = 29651;
        var gate = new PvpCastSafety();
        void Sample(long t, float x = 0, bool moving = false, uint job = 40, uint actor = 110, uint zone = 1032) =>
            gate.Sample(t, actor, zone, job, new Vector3(x, 3, 10), moving);
        bool Ready(uint action, long now) => gate.Check(action, now, true, false) == Reason.Ready;

        check(!PvpCastSafety.Tracked(29391, 1500) && !PvpCastSafety.Tracked(29402, 1500) &&
            !PvpCastSafety.Tracked(29055, 4500) && !PvpCastSafety.Tracked(29257, 0) &&
            PvpCastSafety.Tracked(41480, 1500), "walking shots, elixir and instant replacements are exempt");
        check(!PvpCastSafety.Instant(dosis, 0, false, false) &&
            !PvpCastSafety.Instant(dosis, -1, false, false) &&
            !PvpCastSafety.Instant(dosis, 1000, true, false) &&
            PvpCastSafety.Instant(dosis, 0, true, false),
            "a modified zero, an unavailable timer or a partial reduction cannot alone certify instant cast");
        check(PvpCastSafety.Instant(39200, 0, false, true) &&
            PvpCastSafety.Instant(39203, -1, false, true) &&
            !PvpCastSafety.Instant(39194, 0, false, true) && !PvpCastSafety.Instant(dosis, 0, false, true),
            "Quick Sketch only affects the corresponding motifs");

        Sample(0, moving: true);
        check(!Ready(dosis, 0) && Ready(29391, 0) && Ready(29402, 0) &&
            gate.Check(dosis, 0, false, true) == Reason.Ready,
            "real procs and walking shots stay available on the move");
        Sample(15);
        Sample(135, .04f);
        check(!Ready(dosis, 135), "recent physical movement overrides a stationary UI flag");
        Sample(254, .04f);
        check(!Ready(dosis, 254), "brief stops cannot start a cast");
        Sample(255, .04f);
        check(Ready(dosis, 255) && gate.Check(dosis, 255, true, false, 180) == Reason.Settling,
            "normal and job-specific stable periods are distinct");
        check(gate.Check(dosis, 255, false, false) == Reason.Moving,
            "a last-moment movement flag blocks the final automatic request");

        gate.Submitted(dosis, 88, 255);
        gate.Observe(270, 88, dosis, 1.43f);
        Sample(300, .04f);
        check(gate.Observe(300, 88, 0, 0) == dosis && !Ready(dosis, 300) && Ready(flare, 300),
            "an observed early end defers only the failed skill even when switching targets");
        check(gate.Check(dosis, 300, true, true) == Reason.Ready &&
            !gate.Resolve(310, dosis, 87, 0) && !Ready(dosis, 310),
            "an instant proc can bypass retry and an older reply cannot clear it");
        check(gate.Resolve(320, dosis, 88, 0) && Ready(dosis, 320), "a matching late confirmation clears the estimate");
        gate.Submitted(dosis, 89, 340);
        gate.Observe(350, 89, dosis, .44f);
        check(gate.Observe(400, 89, 0, 0) == 0 && Ready(dosis, 400), "allow normal slidecast completion");
        gate.Submitted(dosis, 90, 400);
        gate.Observe(425, 90, dosis, 1.4f);
        check(gate.Observe(435, 91, 0, 0) == 0 && Ready(dosis, 435), "manual request superseding a cast does not create backoff");
        gate.Submitted(dosis, 92, 440);
        check(gate.Observe(460, 92, 0, 0) == 0 && gate.Resolve(470, dosis, 92, 562) && Ready(dosis, 470),
            "lack of cast frames and an unrelated line-of-sight rejection are not a cast cancellation");
        Sample(490, .04f);
        gate.Submitted(dosis, 93, 490);
        check(gate.Resolve(500, dosis, 93, 576) && !Ready(dosis, 500), "a movement rejection defers the same action");
        Sample(680, moving: true);
        Sample(830);
        Sample(1000);
        check(!Ready(dosis, 1000) && Ready(flare, 1000), "retry also requires a longer stable stop");
        Sample(1130);
        check(Ready(dosis, 1130), "retry stops holding once stable");
        gate.Submitted(dosis, 94, 1130);
        gate.Resolve(1140, dosis, 94, 576);
        Sample(1250, moving: true);
        Sample(1370); Sample(1570); Sample(1720);
        check(!Ready(dosis, 1720), "multiple early stops extend a bounded per-action window");
        Sample(1850);
        check(Ready(dosis, 1850), "bounded retry does not stall long enough to lose another entire GCD");

        gate.Submitted(dosis, 95, 1850);
        Sample(1860, job: 25);
        Sample(1980, job: 25);
        check(gate.Pending == 0 && Ready(dosis, 1980), "job changes invalidate pending casts and history");
        Sample(1990, job: 25, zone: 1313);
        check(!Ready(flare, 1990), "territory changes require new movement samples");
        Sample(2110, job: 25, zone: 1313);
        Sample(2500, job: 25, zone: 1313);
        check(!Ready(flare, 2500), "gaps do not certify a stable player");
        Sample(2520, actor: 0);
        check(!gate.Active && !Ready(dosis, 2520), "missing owner clears state");
    }
}
