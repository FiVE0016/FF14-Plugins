using LocalToolkit;
using static LocalToolkit.RadarCue;

internal static class RadarAlertTests
{
    internal static void Run(Action<bool, string> check)
    {
        var radar = new PvpRadarAlert();
        void Expect(long now, ReadOnlySpan<uint> ids, RadarCue expected, string scenario,
            RadarCue enabled = All, bool independent = false, uint job = 31, RadarCue occupied = Stay)
        {
            var actual = radar.Observe(now, job, ids, occupied, enabled, independent);
            check(actual == expected, $"radar {scenario} at {now} ms ({enabled}, independent={independent}): expected {expected}, got {actual}");
        }

        Expect(0, [1], None, "unknown job", job: 0);
        Expect(100, [0, 0xE0000000], None, "invalid contacts do not start occupancy");
        Expect(200, [1, 1, 2, 0], Stay, "first attackable alert wins simultaneous arrivals");
        Expect(300, [2, 1, 0xE0000000, 2], None, "duplicates and reordering are not movement");
        Expect(350, [3, 2, 1], None, "first second suppresses extra arrivals in priority mode");
        Expect(400, [1], None, "partial departures never interrupt the occupied interval");
        Expect(450, [1, 2], None, "rapid re-entry before the first tick is silent");
        Expect(1199, [2, 1], None, "less than one second of occupancy");
        Expect(1200, [1, 2], Stay, "individual changes never postpone the first tick");
        Expect(1201, [1, 2], None, "one sound per occupied second");
        Expect(2200, [1, 2], Stay, "repeat while occupied");
        Expect(3200, [], Exit, "last enemy leaves on a tick, no stay");
        Expect(4200, [], None, "empty circle stops the clock");
        Expect(4300, [2], Stay, "first contact starts a new period");
        Expect(5299, [2], None, "empty time never contributes to the next period");
        Expect(5300, [2], Stay, "first tick of the new period");
        Expect(5301, [0, 0xE0000000], Exit, "invalid-only sample counts as empty");

        // Replacing every ID in one sweep fires both transitions without emptying
        // the circle. Check every nonempty event mask in both playback modes.
        foreach (var independent in new[] { false, true })
        foreach (var mask in new[] { Enter, Exit, Stay, Enter | Exit, Stay | Enter, Stay | Exit, All })
        {
            radar.Reset();
            Expect(100, [1, 2, 3], !independent && (mask & Stay) != 0 ? Stay : mask & Enter,
                "first contact respects enabled priorities, independent timer keeps initial delay", mask, independent);
            var highest = (mask & Stay) != 0 ? Stay : (mask & Enter) != 0 ? Enter : Exit;
            Expect(1100, [4, 5, 5], independent ? mask & ~(Blocked | Locked) : highest,
                "all three events coincide, disabled choices cannot preempt enabled ones", mask, independent);
            Expect(1101, [5, 4], None, "suppressed events never replay", mask, independent);
            Expect(2100, [4, 5], mask & Stay, "turnover preserves occupancy cadence", mask, independent);
            var transitions = mask & (Enter | Exit);
            var occupiedPriority = !independent && (mask & Stay) != 0;
            var swap = independent ? transitions : occupiedPriority ? None : highest;
            Expect(2150, [3, 4, 6], swap, "turnover between ticks honors the active mode", mask, independent);
            Expect(2200, [3], occupiedPriority ? None : mask & Exit,
                "partial departure between ticks honors the active mode", mask, independent);
            Expect(2350, [3, 7], occupiedPriority ? None : mask & Enter,
                "later arrivals between ticks honor the active mode", mask, independent);
            Expect(3100, [3, 7], mask & Stay, "turnover does not move the next tick", mask, independent);
            Expect(3200, [], mask & Exit, "only the last departure ends the interval", mask, independent);
        }

        radar.Reset();
        Expect(0, [1], Stay, "first enemy in attack range");
        Expect(200, [1, 2], None, "other enemy enters before first tick");
        Expect(500, [2], None, "original enemy leaves before first tick");
        Expect(1000, [2], Stay, "one second occupied");
        Expect(1100, [2, 3], None, "entry right after a tick");
        Expect(1300, [3], None, "exit between ticks");
        Expect(1600, [4], None, "entire group replaced between ticks");
        Expect(1700, [4], None, "independent mode cannot replay suppressed changes", independent: true);
        Expect(1800, [5], Enter | Exit, "independent mode alerts for both changes", independent: true);
        Expect(1900, [6], None, "returning to priority immediately suppresses changes");
        Expect(2000, [6], Stay, "toggling never restarts the timer");
        Expect(2100, [7], Enter, "disabling stay immediately restores entry priority", Enter | Exit);
        Expect(2200, [7, 8], None, "enabling stay restores interval priority");
        Expect(2300, [], Exit, "last enemy leaves after switching modes");
        Expect(2400, [8], Stay, "a new interval has an immediate attackable cue");

        radar.Reset();
        Expect(0, [1], Stay, "zero timestamp is a valid start");
        Expect(1000, [1], Stay, "zero-based clock reaches its first tick");
        Expect(5400, [1], Stay, "a stalled frame emits one current tick, not several missed ones");
        Expect(5401, [1], None, "no catch-up on subsequent frames");
        Expect(6400, [1], Stay, "periodic playback continues after a stall");
        Expect(6500, [1], None, "disabling all events clears the snapshot", None);
        Expect(6600, [1], Stay, "re-enabling starts with fresh contacts");
        Expect(7400, [1], None, "no previous tick survives disable");
        Expect(7600, [1], Stay, "job change forgets pending occupancy", job: 19);
        Expect(7700, [1], None, "losing the current job is silent", job: 0);
        Expect(7800, [1], Stay, "returning from an unknown job starts fresh", job: 19);
        Expect(500, [1], Stay, "clock rollback drops the old snapshot", job: 19);
        Expect(1500, [1], Stay, "cadence restarts from the rolled-back time", job: 19);
        radar.Reset();
        Expect(1600, [1], Stay, "death or territory reset forgets the previous occupant", job: 19);

        foreach (var audible in new[] { true, false })
        {
            check(PvpRadarAlert.RepeatFor(false, true, audible) == Blocked,
                "an orange outline bypasses the ordinary line of sight filter");
            check(PvpRadarAlert.RepeatFor(true, true, audible) == (audible ? Stay : None) &&
                PvpRadarAlert.RepeatFor(false, false, audible) == (audible ? Stay : None),
                "Guard takes precedence over obstruction and never gets a blocked cue");
        }
        radar.Reset();
        Expect(0, [], Blocked, "first enemy hidden behind cover", occupied: Blocked);
        Expect(100, [2], None, "visible immune arrival is suppressed", occupied: Blocked);
        Expect(999, [], None, "loss of sight never creates a premature tick", occupied: Blocked);
        Expect(1000, [], Blocked, "repeat despite visible-only filtering", occupied: Blocked);
        Expect(1020, [2], None, "attackable arrival does not interrupt the clock", occupied: Stay | Blocked);
        Expect(2000, [2, 3], Stay, "attackable over blocked over enter", occupied: Stay | Blocked);
        Expect(3000, [4], Blocked, "blocked over simultaneous enter and exit", occupied: Blocked);
        Expect(4000, [4], Stay, "same target becomes attackable", occupied: Stay);
        Expect(4100, [], Exit, "last audible enemy leaves", occupied: None);
        Expect(5000, [], None, "no residual blocked tick", occupied: None);
        Expect(5200, [1], Blocked, "immune arrival overrides enter immediately", occupied: Blocked);
        Expect(6200, [2], All & ~Locked, "independent channels can coincide", independent: true, occupied: Stay | Blocked);
        Expect(7200, [3], Blocked, "disabled regular sound cannot preempt blocked", All & ~Stay, occupied: Stay | Blocked);
        Expect(8200, [4], Enter, "disabled blocked sound never becomes a regular heartbeat",
            All & ~Blocked, occupied: Blocked);
        Expect(8300, [], None, "hidden enemy and blocked channel off", Stay | Enter, occupied: Blocked);
        Expect(8400, [1], Stay, "attackable beats blocked and entry on first scan", occupied: Stay | Blocked);
        Expect(9400, [1], Stay, "normal contact suppresses orange", occupied: Stay | Blocked);
        Expect(9500, [], None, "loss of sight with active orange never triggers exit", occupied: Blocked);
        Expect(10400, [], Blocked, "only the hidden enemy remains", occupied: Blocked);
        Expect(10500, [], None, "master off resets the blocked clock", None, occupied: Blocked);
        Expect(10600, [], Blocked, "fresh blocked interval after enable", occupied: Blocked);
        Expect(10700, [], None, "no exit cue for a filtered enemy", occupied: None);

        // Keep one enemy inside horizontal reach while changing only its height and the reason for its outline.
        var view = new PvpAwareness();
        RadarCue Contact(long tick, float height, bool terrain, bool protection = false, bool guarding = false)
        {
            view.Begin(tick, 0);
            view.Add(99, 19, 3, 4, 100, true, false, guarding, protection, radarBlocked: protection || terrain,
                heightDelta: height, terrainBlocked: terrain);
            view.Complete(100);
            var enemy = view.Contacts[0];
            return PvpRadarAlert.RepeatFor(enemy.Guarding, enemy.RadarBlocked, audible: !terrain);
        }
        radar.Reset();
        Expect(11000, [], Blocked, "higher enemy behind terrain", occupied: Contact(11000, 4, true));
        Expect(11500, [99], None, "solid protection takes over without restarting the timer",
            occupied: Contact(11500, 0, false, protection: true));
        Expect(12000, [99], Blocked, "lower enemy with solid protection repeats on time",
            occupied: Contact(12000, -4, false, protection: true));
        Expect(13000, [], Blocked, "dashed outline still uses the blocked cue with visibility filtering",
            occupied: Contact(13000, -4, true));
        Expect(14000, [99], Stay, "height alone does not block normal repeat",
            occupied: Contact(14000, 20, false));
        check(Contact(15000, 1, true, guarding: true) == None && Contact(15100, -1, false, guarding: true) == Stay,
            "Guard never acquires the blocked cue from terrain or elevation");
        TimedTests(check);
        PriorityTests(check);
    }

    private static void TimedTests(Action<bool, string> check)
    {
        var radar = new PvpRadarAlert();
        var timing = new PvpRadarAlert.Intervals(0, 0, 1000, 1000, 0);
        void Scan(long now, ReadOnlySpan<uint> enemies, RadarCue occupied, ReadOnlySpan<uint> locks,
            RadarCue expect, string label, RadarCue enabled = All, bool independent = false, uint job = 24)
        {
            var actual = radar.ObserveTimed(now, job, enemies, occupied, enabled, independent, locks, timing);
            check(actual == expect, $"radar timed {label}: expected {expect}, got {actual}");
        }

        Scan(0, [], None, [0, 0xE0000000], None, "invalid lock candidates");
        Scan(100, [], None, [1, 2, 2], Locked, "out of range locks merge, no attack or hit needed");
        check(radar.LockCount == 2, "radar shows exact distinct targeting players");
        Scan(150, [1], Stay, [2, 1], Stay, "held lock never suppresses later attackable contact");
        Scan(1150, [1], Stay, [2, 1], Stay, "held lock does not repeat on ordinary heartbeat");
        Scan(2150, [1], Stay, [1, 3], Locked, "new targeting player replaces another on the same heartbeat");
        Scan(2160, [1], Stay, [1], None, "lock loss and suppressed periodic cue do not replay");
        Scan(3150, [1], Stay, [], Stay, "ordinary clock preserved through lock priority");
        check(radar.LockCount == 0, "radar lock count cleared on release");
        Scan(3160, [], None, [1], Locked, "reacquired lock overrides simultaneous departure");
        Scan(3170, [], None, [1], None, "same lock held");
        Scan(3180, [], None, [1], None, "turning off lock clears previous targeting set", All & ~Locked);
        check(radar.LockCount == 0, "disabled lock has no stale count");
        Scan(3190, [], None, [1], Locked, "turning lock back on samples current targets");
        Scan(3200, [], None, [1], Locked, "new job re-evaluates same players", job: 25);
        Scan(120, [], None, [1], Locked, "clock rollback clears lock identity", job: 25);
        Scan(200, [], None, [1], None, "master switch silences lock", enabled: None);
        check(!radar.Active && radar.LockCount == 0, "master switch drops both snapshots");
        Scan(300, [1], Stay, [], Enter, "start independent interval", independent: true);
        Scan(1300, [2], Stay | Blocked, [2], All, "all five events in independent mode", independent: true);
        radar.Reset();
        check(!radar.Active && radar.LockCount == 0, "zone, owner and death reset drop all locks");

        timing = new(500, 800, 750, 1300, 400);
        Scan(0, [], None, [1], Locked, "start numbered lock interval at time zero");
        Scan(50, [], None, [2], None, "different locker inside cooldown");
        Scan(150, [], None, [], None, "all locks released");
        Scan(380, [], None, [3], None, "lock cooldown survives reacquisition");
        Scan(400, [], None, [3], Locked, "live lock repeats at expiry");
        Scan(800, [], None, [], None, "no repeated warning for a released lock");
        Scan(1000, [], None, [4], Locked, "new attacker after release");
        Scan(4150, [], None, [4], Locked, "slow frame permits one repeat only");
        Scan(4151, [], None, [4], None, "no pile of late alarms");

        radar.Reset();
        Scan(0, [11], Stay, [], Enter, "enter anti-spam starts", independent: true);
        Scan(50, [12], Stay, [], Exit, "exit unaffected by enter cooldown", independent: true);
        Scan(100, [13], Stay, [], None, "turnover during both cooldowns", independent: true);
        Scan(500, [14], Stay, [], Enter, "entry ready before exit", independent: true);
        Scan(750, [14], Stay, [], Stay, "periodic independent of turnover", independent: true);
        Scan(850, [15], Stay | Blocked, [], Exit | Blocked, "first blocked joins an existing period", independent: true);
        Scan(1500, [15], Stay | Blocked, [], Stay, "normal clock not shifted by blocked presence", independent: true);
        Scan(2150, [15], Stay | Blocked, [], Blocked, "own blocked period starts from first appearance", independent: true);
        Scan(2250, [15], Stay | Blocked, [], Stay, "different occupied clocks do not suppress each other", independent: true);

        radar.Reset();
        timing = new(0, 0, 0, 0, 0);
        Scan(0, [1], Stay, [], Stay, "one-shot regular cue wins first entry");
        Scan(100, [2], Stay, [], None, "one-shot continues through turnover");
        Scan(9000, [2], Stay, [], None, "zero never means every poll");
        Scan(9100, [2], Blocked, [], Blocked, "one-shot changed to blocked");
        Scan(9200, [3], Blocked, [], None, "blocked turnover is silent");
        Scan(9300, [3], Stay, [], Stay, "recovered line of sight begins a new condition");
        Scan(9400, [], None, [], Exit, "empty condition resets once-only interval");
        Scan(9500, [4], Stay | Blocked, [4], Enter | Stay | Blocked | Locked, "independent once-only first sounds", independent: true);
        Scan(9600, [4], Stay | Blocked, [4], None, "once-only channels never repeat while unchanged", independent: true);
    }

    private static void PriorityTests(Action<bool, string> check)
    {
        var radar = new PvpRadarAlert();
        var timing = new PvpRadarAlert.Intervals(0, 0, 1000, 1000, 0);
        var order = PvpRadarAlert.DefaultOrder.ToArray();
        check(order.SequenceEqual(new[] { Locked, Stay, Blocked, Enter, Exit }), "requested cue priority default");
        int orders = 0;
        void Permute(int pos)
        {
            if (pos < order.Length)
            {
                for (var i = pos; i < order.Length; i++)
                {
                    (order[pos], order[i]) = (order[i], order[pos]);
                    Permute(pos + 1);
                    (order[pos], order[i]) = (order[i], order[pos]);
                }
                return;
            }
            orders++;
            // Change occupants at a shared tick while a new attacker targets us.
            // Muted and disabled cues have both been removed from this mask.
            for (var mask = 1; mask <= (int)All; ++mask)
            {
                var enabled = (RadarCue)mask;
                radar.Reset();
                radar.ObserveTimed(0, 19, [1], Stay | Blocked, enabled, false, [], timing, order);
                var winner = radar.ObserveTimed(1000, 19, [2], Stay | Blocked, enabled, false, [2], timing, order);
                var expected = order.First(cue => (cue & enabled) != 0);
                check(winner == expected, $"priority permutation {orders}, enabled {enabled}, expected {expected}, got {winner}");
                check(radar.ObserveTimed(1001, 19, [2], Stay | Blocked, enabled, false, [2], timing, order) == None,
                    "lower-ranked events never replay on the next scan");
            }
            radar.Reset();
            radar.ObserveTimed(0, 19, [1], Stay | Blocked, All, true, [], timing, order);
            check(radar.ObserveTimed(1000, 19, [2], Stay | Blocked, All, true, [2], timing, order) == All,
                "independent playback ignores every saved ordering");
        }
        Permute(0);
        check(orders == 120, "all permutations covered");

        radar.Reset();
        order = [Exit, Enter, Locked, Blocked, Stay];
        RadarCue Scan(long now, uint id, uint target) =>
            radar.ObserveTimed(now, 19, [id], Stay | Blocked, All, false, [target], timing, order);
        check(Scan(0, 1, 1) == Enter && Scan(50, 2, 2) == Exit, "promoted entry and exit interrupt occupancy ahead of lock");
        check(Scan(1000, 2, 2) == Blocked, "promoted blocked heartbeat and preserved clock");
        order = [Locked, Stay, Blocked, Enter, Exit];
        check(Scan(1001, 2, 2) == None && Scan(2000, 2, 2) == Stay, "live reorder never fabricates movement or resets clocks");
        order = [Enter, Exit, Locked, Stay, Blocked];
        timing = timing with { Enter = 500, Exit = 800 };
        check(Scan(2010, 3, 2) == Enter && Scan(2020, 4, 2) == Exit && Scan(2030, 5, 3) == Locked,
            "per-event cooldown checked before arbitration and unplayed exit remains ready");
    }
}
