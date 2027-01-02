using System.Numerics;

namespace LocalToolkit;

// A marker copied from the native HUD can be several frames older than the
// corresponding contact. Only reconcile the *drawing* of known dot symbols.
// No identity is assigned to an anonymous marker, or used to create a contact.
internal sealed class PvpMapDots
{
    internal static bool Friendly(uint icon) => icon is 60358 or 60421;
    internal static bool IsDot(uint icon) => Friendly(icon) || icon is 60359 or 60360 or 60361;

    // The UI encodes X and Z in sixteenths of a metre. Require an actual
    // sampled position in that tolerance; do not join by a movement radius,
    // interpolate a dash or predict the next position.
    private const float QuantizedSquared = .01f;
    private const int ExpiryMs = 350;
    private sealed class Track(bool enemy)
    {
        internal readonly bool Enemy = enemy;
        internal bool Used;
        internal long Active;
        private readonly (long Time, Vector2 World)[] samples = new (long, Vector2)[64];
        private int count, head;

        internal void Record(long now, Vector2 at)
        {
            if (count != 0 && samples[head].World == at)
                samples[head].Time = now;
            else
            {
                head = (head + 1) % samples.Length;
                samples[head] = (now, at);
                count = Math.Min(count + 1, samples.Length);
            }
        }

        internal long LastSeen(long now, Vector2 at)
        {
            for (var j = 0; j < count; ++j)
            {
                var sample = samples[(head - j + samples.Length) % samples.Length];
                if (now - sample.Time is < 0 or >= ExpiryMs) break;
                if (Vector2.DistanceSquared(at, sample.World) <= QuantizedSquared) return sample.Time;
            }
            return long.MinValue;
        }
    }

    private readonly Dictionary<uint, Track> tracks = new(72);
    internal int TrackCount => tracks.Count;
    private uint territory, owner;
    private long tick;
    internal int Suppressed { get; private set; }

    internal void Reset()
    {
        tracks.Clear();
        tick = 0;
        owner = territory = 0;
        Suppressed = 0;
    }

    // Only refresh the poses of already known contacts between full scans.
    internal void Move(long now, Vector3 origin, ReadOnlySpan<PvpAwareness.Contact> actors)
    {
        if (tracks.Count == 0 || now - tick is < 0 or >= ExpiryMs) return;
        foreach (ref readonly var a in actors)
            if (a.Hp > 0 && tracks.TryGetValue(a.Id, out var track) && track.Enemy == a.Enemy)
                track.Record(now, new(origin.X + a.X, origin.Z + a.Z));
    }

    internal void Begin(uint zone, uint self, long now, Vector3 origin, ReadOnlySpan<PvpAwareness.Contact> actors)
    {
        if (zone != territory || self != owner || now - tick is <= 0 or >= ExpiryMs) Reset();
        territory = zone;
        owner = self;
        tick = now;
        Suppressed = 0;
        foreach (ref readonly var a in actors)
            if (a.Id != 0 && a.Hp > 0) Add(a.Id, a.Enemy, new(origin.X + a.X, origin.Z + a.Z));
    }

    private void Add(uint id, bool enemy, Vector2 at)
    {
        if (!tracks.TryGetValue(id, out var track) || track.Enemy != enemy)
            tracks[id] = track = new(enemy);
        track.Active = tick;
        track.Record(tick, at);
    }

    // The group position can lag even when a member is already in the object
    // table. It is a second reference position for the same friendly dot.
    internal void SourcePosition(uint id, Vector2 at, bool enemy = false)
    {
        if (tracks.TryGetValue(id, out var track) && track.Enemy == enemy && track.Active == tick)
            track.Record(tick, at);
    }

    internal void Complete(ReadOnlySpan<PvpFieldMarker> field)
    {
        foreach (ref readonly var member in field)
            if (member is { Person: true, EntityId: > 0, IconId: 0 })
                Add(member.EntityId, false, member.World);
        // Removing current entries while enumerating is supported on .NET 10.
        foreach (var pair in tracks)
            if (pair.Value.Active != tick) tracks.Remove(pair.Key);
    }

    internal void StartLayer()
    {
        foreach (var t in tracks.Values) t.Used = false;
    }

    internal void Reserve(uint id)
    {
        if (tracks.TryGetValue(id, out var t)) t.Used = true;
    }

    // After exact slot joins, each live or group actor can stand in for just
    // one anonymous dot from this source. Other icons at the same point survive.
    internal void RemoveMirrors(List<PvpFieldMarker> rows, int start)
    {
        var count = rows.Count - start;
        if (count == 0 || tracks.Count == 0) return;
        Span<bool> mirrors = count <= 512 ? stackalloc bool[count] : new bool[count];
        mirrors.Clear();
        foreach (var t in tracks.Values)
        {
            if (t.Used) continue;
            // Match the newest actual sample first, regardless of UI order.
            // A second dot at the previous position may be a different player.
            var latest = long.MinValue;
            var best = -1;
            for (var i = start; i < rows.Count; ++i)
            {
                var row = rows[i];
                if (mirrors[i - start] || row.Person || row.EntityId != 0 || row.Radius != 0) continue;
                var icon = IsDot(row.IconId) ? row.IconId : row.SecondaryIconId;
                if (!IsDot(icon) || t.Enemy == Friendly(icon)) continue;
                var seen = t.LastSeen(tick, row.World);
                if (seen <= latest) continue;
                latest = seen;
                best = i;
                if (latest == tick) break;
            }
            if (best >= 0) mirrors[best - start] = true;
        }
        var dest = start;
        for (var i = start; i < rows.Count; ++i)
        {
            var m = rows[i];
            if (mirrors[i - start])
            {
                ++Suppressed;
                var icon = IsDot(m.IconId) ? m.SecondaryIconId : m.IconId;
                if (icon == 0 || IsDot(icon)) continue;
                m = m with { IconId = icon, SecondaryIconId = 0 };
            }
            rows[dest++] = m;
        }
        if (dest < rows.Count) rows.RemoveRange(dest, rows.Count - dest);
    }

}
