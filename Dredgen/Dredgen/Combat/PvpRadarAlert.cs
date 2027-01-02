namespace LocalToolkit;

[Flags]
internal enum RadarCue
{
    None = 0, Enter = 1, Exit = 2, Stay = 4, Blocked = 8, Locked = 16,
    All = Enter | Exit | Stay | Blocked | Locked
}

// Keep geometry separate from status protection and the Guard outline.
internal readonly record struct PvpRadarSight(bool Reachable, bool Blocked,
    bool TerrainBlocked = false, bool RangeBlocked = false, bool HeightBlocked = false)
{
    internal static PvpRadarSight From(PvpAttackRange.Result result) => result switch
    {
        PvpAttackRange.Result.Reachable => new(true, false),
        PvpAttackRange.Result.Cover => new(false, true, TerrainBlocked: true),
        PvpAttackRange.Result.Elevation => new(false, true, RangeBlocked: true, HeightBlocked: true),
        PvpAttackRange.Result.OutOfRange => new(false, true, RangeBlocked: true),
        PvpAttackRange.Result.Invalid => new(false, true),
        _ => default
    };

    internal bool Entry(bool visibleOnly) => !RangeBlocked && (!visibleOnly || Reachable);
    internal RadarCue Occupancy(bool guarding, bool protectedTarget) =>
        PvpRadarAlert.RepeatFor(guarding, protectedTarget || Blocked, Reachable && !guarding);

    // Guard is tracked separately on the contact. Control immunity, ordinary
    // mitigation and a past use of an invulnerability do not change its color.
    internal static bool Protected(ReadOnlySpan<uint> effects, bool targetable, bool pain) =>
        !targetable || PvpMitigation.IsInvulnerable(effects) || effects.Contains(3180u) ||
        effects.Contains(3119u) && !pain;
}

// Compare complete scans, coalescing simultaneous changes of the same kind.
internal sealed class PvpRadarAlert
{
    internal static ReadOnlySpan<RadarCue> DefaultOrder =>
        [RadarCue.Locked, RadarCue.Stay, RadarCue.Blocked, RadarCue.Enter, RadarCue.Exit];

    private static RadarCue First(RadarCue cues, ReadOnlySpan<RadarCue> order)
    {
        foreach (var cue in order)
            if ((cues & cue) != 0) return cue;
        return RadarCue.None;
    }

    internal readonly record struct Intervals(int Enter, int Exit, int Stay, int Blocked, int Locked);
    private HashSet<uint> previous = new(), current = new();
    private HashSet<uint> lockers = new(), nextLockers = new();
    private uint previousJob;
    private long lastScan, stayTick, blockedTick;
    private long? lastEnter, lastExit, lastLock;
    private bool occupiedBefore;
    private RadarCue previousRepeat;

    internal int LockCount => lockers.Count;
    internal bool Active => previousJob != 0;

    internal void Reset()
    {
        previous.Clear();
        current.Clear();
        lockers.Clear();
        nextLockers.Clear();
        previousJob = 0;
        lastScan = stayTick = blockedTick = 0;
        lastEnter = lastExit = lastLock = null;
        occupiedBefore = false;
        previousRepeat = RadarCue.None;
    }

    // Match the marker's priority. The dedicated alert includes enemies behind
    // cover even when they are filtered out of ordinary entry, exit and stay cues.
    internal static RadarCue RepeatFor(bool guarding, bool blocked, bool audible) =>
        !guarding && blocked ? RadarCue.Blocked : audible ? RadarCue.Stay : RadarCue.None;

    internal RadarCue Observe(long now, uint job, ReadOnlySpan<uint> enemies, RadarCue occupied,
        RadarCue enabled, bool independent) =>
        ObserveTimed(now, job, enemies, occupied, enabled, independent, [], new(0, 0, 1000, 1000, 0));

    private static bool Ready(long now, long? last, int gap) =>
        gap <= 0 || !last.HasValue || now - last.Value >= gap;

    // Equal positive periods retain the original common beat across changes
    // of cover. Different periods start when each condition first applies.
    // Zero means once per continuous condition, with no timer to catch up.
    private bool Pulse(long now, RadarCue cue, RadarCue repeat, ref long tick, int gap, bool commonBeat, bool independent)
    {
        var audible = (repeat & cue) != 0;
        var first = (previousRepeat & cue) == 0;
        if (gap <= 0) return audible && first;
        if (commonBeat ? !occupiedBefore : first)
        {
            tick = now;
            // In priority mode the first attackable contact competes with
            // entry immediately. Independent mode keeps its old first delay.
            return audible && (!independent || cue == RadarCue.Blocked);
        }
        if (now - tick < gap) return false;
        tick += gap;
        if (now - tick >= gap) tick = now;
        return audible;
    }

    private bool LockAlert(long now, ReadOnlySpan<uint> targeting, bool enabled, int interval)
    {
        if (!enabled)
        {
            lockers.Clear();
            lastLock = null;
            return false;
        }
        nextLockers.Clear();
        var acquired = false;
        foreach (var id in targeting)
            if (id is not (0 or 0xE0000000) && nextLockers.Add(id) && !lockers.Contains(id))
                acquired = true;
        (lockers, nextLockers) = (nextLockers, lockers);
        // A positive period also limits bursts of different attackers. Recheck
        // the live set on every scan, never play queued warnings after lock loss.
        if (lockers.Count == 0 || !acquired && interval <= 0 || !Ready(now, lastLock, interval)) return false;
        lastLock = now;
        return true;
    }

    internal RadarCue ObserveTimed(long now, uint job, ReadOnlySpan<uint> enemies, RadarCue occupied,
        RadarCue enabled, bool independent, ReadOnlySpan<uint> targeting, Intervals intervals,
        ReadOnlySpan<RadarCue> order = default)
    {
        if (job == 0 || enabled == RadarCue.None)
        {
            Reset();
            return RadarCue.None;
        }
        if (previousJob != job || now < lastScan) Reset();
        previousJob = job;
        lastScan = now;
        var cues = RadarCue.None;
        current.Clear();
        foreach (var id in enemies)
        {
            if (id is 0 or 0xE0000000) continue;
            if (current.Add(id) && !previous.Contains(id)) cues |= RadarCue.Enter;
        }
        if (!previous.IsSubsetOf(current)) cues |= RadarCue.Exit;
        var repeat = occupied & enabled & (RadarCue.Stay | RadarCue.Blocked);
        if (current.Count == 0) repeat &= ~RadarCue.Stay;
        if (order.IsEmpty) order = DefaultOrder;
        if (!independent) repeat = First(repeat, order);
        var commonBeat = intervals.Stay == intervals.Blocked;
        if (Pulse(now, RadarCue.Stay, repeat, ref stayTick, intervals.Stay, commonBeat, independent)) cues |= RadarCue.Stay;
        if (Pulse(now, RadarCue.Blocked, repeat, ref blockedTick, intervals.Blocked, commonBeat, independent)) cues |= RadarCue.Blocked;
        occupiedBefore = current.Count > 0 || repeat != RadarCue.None;
        previousRepeat = repeat;
        (previous, current) = (current, previous);

        if ((enabled & RadarCue.Enter) == 0) lastEnter = null;
        if ((enabled & RadarCue.Exit) == 0) lastExit = null;
        if (LockAlert(now, targeting, (enabled & RadarCue.Locked) != 0, intervals.Locked))
            cues |= RadarCue.Locked;
        cues &= enabled;
        if (!Ready(now, lastEnter, intervals.Enter)) cues &= ~RadarCue.Enter;
        if (!Ready(now, lastExit, intervals.Exit)) cues &= ~RadarCue.Exit;
        if (!independent)
        {
            // A sustained warning suppresses *lower* movement notifications
            // between beats. A promoted entry/exit is never discarded here.
            var moves = RadarCue.Enter | RadarCue.Exit;
            var movement = First((cues & moves) | repeat, order) & moves;
            cues = First((cues & ~moves) | movement, order);
        }
        if ((cues & RadarCue.Enter) != 0) lastEnter = now;
        if ((cues & RadarCue.Exit) != 0) lastExit = now;
        return cues;
    }
}
