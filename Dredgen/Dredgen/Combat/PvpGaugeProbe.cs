namespace LocalToolkit;

// An experiment with the named CC HUD number array. A match with the local bar
// is a hypothesis about a UI column, never evidence of another player's readiness.
// This class deliberately returns only diagnostic text to the combat module.
internal sealed class PvpGaugeProbe
{
    internal const int SizeLimit = 4096;
    private const int Radius = 48, Required = 6, FreshMs = 750;
    private readonly byte[] scores = new byte[(Radius * 2 + 1) * 4];
    private readonly Reading[] readings = new Reading[5];
    private readonly record struct Reading(uint Entity, uint Job, int Percent, long At, long LastEvent,
        int Before, int Slot);
    private readonly Dictionary<uint, int> slots = new(5);
    private readonly record struct Presence(uint Job, bool Visible, bool Dead, int Percent);
    private readonly Presence[] presence = new Presence[11];
    private int transitions;
    private long nextSnapshot;
    private int snapshots;
    private int size, capacity, previousBucket = -1, samples, localRows, enemyRows, learned, events, drops;
    private long lastSample;
    private (int Delta, int Scale) lastColumn;

    internal string Summary => samples == 0 ? "敌方极限槽未知（未取得水晶冲突界面数据）" :
        $"水晶冲突敌方极限槽未知（仅校对候选）　采样 {samples}，本人唯一定位 {localRows}，敌方最多定位 {enemyRows} 人，" +
        $"本人变化校对通过 {learned} 次，极限技前后可对照 {events} 次，其中候选由高到低 {drops} 次";

    internal string Describe(uint entity, long now)
    {
        foreach (var r in readings)
            if (r.Entity != 0 && r.Entity == entity && now - r.At is >= 0 and <= FreshMs)
                return $"界面候选约 {r.Percent}%（未核实）";
        return "未知";
    }

    internal string Snapshot(long now, Func<uint, string> job)
    {
        if (now - lastSample is < 0 or > FreshMs || readings[0].Entity == 0) return "";
        return "极限槽候选（未核实）　" + string.Join("　", readings.Where(r => r.Entity != 0)
            .Select(r => $"对手{r.Slot} {job(r.Job)} 约{r.Percent}%"));
    }

    internal string? Periodic(long now, Func<uint, string> job)
    {
        if (now < nextSnapshot || snapshots >= 48 || readings[0].Entity == 0) return null;
        nextSnapshot = now + 15000;
        ++snapshots;
        return Snapshot(now, job);
    }

    // A missing contact alone does not prove death. The next reading has to
    // come from the new sample, never from the last known value.
    internal string? TrackPresence(long now, ReadOnlySpan<PvpAwareness.Contact> contacts,
        Func<uint, bool> dead, Func<uint, string> job)
    {
        if (transitions >= 48) return null;
        foreach (ref readonly var c in contacts)
            if (c.Enemy && c.Id is not (0 or 0xE0000000) && slots.Count < 10)
                slots.TryAdd(c.Id, slots.Count + 1);
        string? message = null;
        foreach (var (entity, slot) in slots)
        {
            var old = presence[slot];
            uint currentJob = 0;
            foreach (ref readonly var c in contacts)
                if (c.Id == entity && c.Enemy) { currentJob = c.Job; break; }
            var value = -1;
            foreach (var r in readings)
                if (r.Entity == entity && r.Job == currentJob && now - r.At is >= 0 and <= FreshMs)
                    value = r.Percent;
            string? change = null;
            if (currentJob == 0)
            {
                if (!old.Visible) continue;
                var died = dead(entity);
                presence[slot] = new(old.Job, false, died, -1);
                currentJob = old.Job;
                change = (died ? "观察到倒地" : "离开观察") + $"，上次{Candidate(old.Percent)}";
            }
            else
            {
                presence[slot] = new(currentJob, true, false, value);
                if (old.Job != currentJob) change = "进入观察，" + Candidate(value);
                else if (!old.Visible) change = (old.Dead ? "倒地后再次存活" : "重新进入观察") + "，" + Candidate(value);
                else if (value == 100 && old.Percent != 100) change = "候选达到量表上限（未核实）";
            }
            if (change != null && transitions < 48)
            {
                ++transitions;
                message += $"对手{slot} {job(currentJob)} {change}。";
            }
        }
        return message;
        static string Candidate(int value) => value < 0 ? "极限槽未知" : $"候选约{value}%（未核实）";
    }

    internal void Invalidate()
    {
        Array.Clear(readings);
        Array.Clear(scores);
        Array.Clear(presence);
        previousBucket = -1;
    }

    private static int UniqueIndex(ReadOnlySpan<int> values, uint entity)
    {
        if (entity is 0 or 0xE0000000 or uint.MaxValue) return -1;
        var index = values.IndexOf(unchecked((int)entity));
        return index < 0 || values[(index + 1)..].Contains(unchecked((int)entity)) ? -1 : index;
    }

    // Reject ambiguous anchors and do not cross another known player's row.
    private static int Percent(ReadOnlySpan<int> values, ReadOnlySpan<int> anchors, int row, int delta, int scale)
    {
        var index = row + delta;
        if (row < 0 || (uint)index >= values.Length || values[index] < 0 || values[index] > scale) return -1;
        foreach (var other in anchors)
            if (other >= 0 && other != row && other >= Math.Min(row, index) && other <= Math.Max(row, index)) return -1;
        return values[index] == scale ? 100 : Math.Min(99, (int)((values[index] * 100L + scale / 2) / scale));
    }

    // Multiple scales, duplicate fields, static zeros and a full bar alone must
    // never create a match. Require six distinct increasing 2% buckets.
    private (int Delta, int Scale) Calibrate(ReadOnlySpan<int> values, ReadOnlySpan<int> anchors, int current, int max)
    {
        var own = (int)((current * 100L + max / 2) / max);
        var bucket = own / 2;
        var advance = own is >= 4 and <= 96 && bucket != previousBucket;
        if (advance && bucket < previousBucket) Array.Clear(scores);
        if (advance) previousBucket = bucket;
        Span<int> scales = stackalloc int[] { 100, 1000, 10000, max };
        var matches = 0;
        (int Delta, int Scale) candidate = default;
        for (var s = 0; s < scales.Length; ++s)
        {
            if (s == 3 && scales[..3].Contains(max)) continue;
            for (var delta = -Radius; delta <= Radius; ++delta)
            {
                if (delta == 0) continue;
                var value = Percent(values, anchors, anchors[0], delta, scales[s]);
                ref var score = ref scores[(delta + Radius) * 4 + s];
                if (value < 0 || Math.Abs(value - own) > 1)
                {
                    if (advance) score = 0;
                    continue;
                }
                if (advance && score < Required) ++score;
                if (score < Required) continue;
                ++matches;
                candidate = (delta, scales[s]);
            }
        }
        return matches == 1 ? candidate : default;
    }

    // Consume the live span synchronously. Keep only anonymous counters and up
    // to five short-lived associations for diagnostics, never the UI buffer.
    internal string? Sample(long now, uint self, int current, int max, ReadOnlySpan<int> values,
        ReadOnlySpan<PvpAwareness.Contact> contacts, long contactTime = 0)
    {
        if (contactTime == 0) contactTime = now;
        if (values.Length is 0 or > SizeLimit || max <= 0 || current < 0 || current > max || contacts.Length > 9 ||
            now - contactTime is < 0 or > FreshMs)
        {
            Invalidate();
            return null;
        }
        if (size != values.Length || capacity != max || now - lastSample is < 0 or > FreshMs) Invalidate();
        size = values.Length;
        capacity = max;
        lastSample = now;
        ++samples;
        Span<int> anchors = stackalloc int[contacts.Length + 1];
        anchors[0] = UniqueIndex(values, self);
        var enemies = 0;
        for (var i = 0; i < contacts.Length; i++)
        {
            anchors[i + 1] = UniqueIndex(values, contacts[i].Id);
            if (contacts[i].Enemy && anchors[i + 1] >= 0) ++enemies;
        }
        enemyRows = Math.Max(enemyRows, enemies);
        if (anchors[0] < 0 || enemies > readings.Length)
        {
            Invalidate();
            return null;
        }
        ++localRows;
        var (delta, scale) = Calibrate(values, anchors, current, max);
        if (scale == 0)
        {
            Array.Clear(readings);
            return null;
        }
        ++learned;
        if (lastColumn != (delta, scale)) Array.Clear(readings);
        lastColumn = (delta, scale);
        Span<Reading> next = stackalloc Reading[5];
        var count = 0;
        string? observation = null;
        for (var i = 0; i < contacts.Length; ++i)
        {
            ref readonly var c = ref contacts[i];
            if (!c.Enemy || c.Id == self) continue;
            var percent = Percent(values, anchors, anchors[i + 1], delta, scale);
            if (percent < 0) continue;
            if (!slots.TryGetValue(c.Id, out var slot))
            {
                if (slots.Count >= 10) continue;
                slots[c.Id] = slot = slots.Count + 1;
            }
            long lastEvent = 0;
            var before = -1;
            foreach (var old in readings)
            {
                if (old.Entity != c.Id || old.Job != c.Job || now - old.At is < 0 or > FreshMs) continue;
                lastEvent = old.LastEvent;
                before = old.Before;
                var eventAt = contactTime - (long)Math.Round(c.LimitAgo * 1000d);
                if (c.LimitAgo is >= 0 and <= 0.75f && (lastEvent == 0 || eventAt - lastEvent > 2000) &&
                    old.At < eventAt && eventAt <= now)
                {
                    lastEvent = eventAt;
                    before = old.Percent;
                }
                // The visible gauge may lag the action by one or more HUD updates.
                if (before >= 0 && (percent <= 10 || now - lastEvent >= FreshMs))
                {
                    ++events;
                    if (before >= 90 && percent <= 10) ++drops;
                    if (events <= 8)
                        observation += $"对手{slot} 职业 {c.Job} 观察到极限技，界面候选约 {before}% → {percent}%（+{now - lastEvent}ms，未核实）";
                    before = -1;
                }
                break;
            }
            next[count++] = new(c.Id, c.Job, percent, now, lastEvent, before, slot);
        }
        Array.Clear(readings);
        next[..count].CopyTo(readings);
        return observation;
    }
}
