using System.Numerics;

namespace LocalToolkit;

// Positions come from the existing 100 ms world scan. Never extrapolate across
// a zone change, a long frame, a jump or implausible horizontal displacement.
internal sealed class PvpMovingSight
{
    internal enum Verdict { Unknown, Still, Clear, Edge, Closing }
    internal readonly record struct Forecast(Verdict Result, float SelfShift, float TargetShift)
    {
        internal bool Risk => Result is Verdict.Edge or Verdict.Closing;
    }
    private sealed class Track
    {
        internal long Previous, Last;
        internal Vector3 Before, Position;
        internal long Checked;
        internal Vector3 Origin, Target;
        internal Forecast Cached;

        internal bool Project(long now, Vector3 current, out Vector3 shift)
        {
            shift = default;
            if (Last == 0 || now - Last is < 0 or > 185) return false;
            var recent = now - Last >= 45;
            var at = recent ? Last : Previous;
            if (at == 0 || now - at is < 45 or > 240) return false;
            var delta = current - (recent ? Position : Before);
            if (!float.IsFinite(delta.LengthSquared()) || MathF.Abs(delta.Y) > 1.4f ||
                !recent && Vector3.DistanceSquared(current, Position) > 1.5f * 1.5f) return false;
            delta.Y = 0;
            var length = delta.Length();
            if (length < .06f) return true;
            var speed = length * 1000 / (now - at);
            if (speed > 21) return false;
            shift = delta * (MathF.Min(1.5f, speed * .12f) / length);
            return true;
        }
    }

    private readonly Dictionary<ulong, Track> tracks = new();
    internal int TrackCount => tracks.Count;
    private readonly Dictionary<(ulong, uint), long> deferred = new();
    private long budgetStart;
    private int probes;

    internal void Clear()
    {
        tracks.Clear();
        deferred.Clear();
        budgetStart = probes = 0;
    }

    internal void Sample(long now, ulong id, Vector3 point)
    {
        if (!tracks.TryGetValue(id, out var track)) tracks.Add(id, track = new());
        if (now == track.Last) return;
        track.Previous = now - track.Last is > 0 and <= 185 ? track.Last : 0;
        track.Before = track.Position;
        track.Position = point;
        track.Last = now;
        track.Checked = 0;
    }

    internal void Prune(long now)
    {
        foreach (var pair in tracks)
            if (now != pair.Value.Last) tracks.Remove(pair.Key);
        foreach (var pair in deferred)
            if (now - pair.Value is < 0 or >= 800 || !tracks.ContainsKey(pair.Key.Item1)) deferred.Remove(pair.Key);
    }

    // A short, strictly bounded trend, with the same freshness and warp checks
    // as LOS. It never authorizes an out-of-range spell.
    internal bool OpeningGap(long now, ulong owner, ulong target, Vector3 from, Vector3 to) =>
        tracks.TryGetValue(owner, out var a) && tracks.TryGetValue(target, out var b) &&
        a.Project(now, from, out var self) && b.Project(now, to, out var enemy) &&
        Vector3.Distance(from + self, to + enemy) - Vector3.Distance(from, to) >= .30f;

    internal Forecast Check(long now, ulong owner, ulong target, Vector3 from, Vector3 to,
        bool final, Func<Vector3, Vector3, bool> obstructed)
    {
        if (!tracks.TryGetValue(owner, out var a) || !tracks.TryGetValue(target, out var b)) return default;
        if (b.Checked != 0 && now - b.Checked is >= 0 and <= 40 &&
            Vector3.DistanceSquared(from, b.Origin) < .01f && Vector3.DistanceSquared(to, b.Target) < .01f)
            return b.Cached;
        if (!a.Project(now, from, out var self) || !b.Project(now, to, out var enemy)) return default;
        var mine = self.Length();
        var theirs = enemy.Length();
        var result = Verdict.Still;
        if (MathF.Max(mine, theirs) >= .14f)
        {
            // Cap candidate work in Frontline. The actual submission always gets
            // its check, even if earlier probes spent the candidate budget.
            if (now - budgetStart is < 0 or >= 60) { budgetStart = now; probes = 0; }
            if (!final && probes >= 4) return default;
            ++probes;
            result = !obstructed(from + self, to + enemy) ? Verdict.Clear :
                obstructed(from + self * .625f, to + enemy * .625f) ? Verdict.Closing : Verdict.Edge;
        }
        b.Origin = from;
        b.Target = to;
        b.Checked = now;
        return b.Cached = new(result, mine, theirs);
    }

    // A forecast alone may never stop a walking shot, or renew its own hold
    // on every tick. Current native sight and range are still checked normally.
    internal bool Defer(long now, ulong target, uint action, Forecast forecast)
    {
        if (forecast.Result != Verdict.Closing || PvpCastSafety.Mobile(action)) return false;
        var key = (target, action);
        if (deferred.TryGetValue(key, out var at) && now - at is >= 0 and < 800)
            return now - at < 95;
        deferred[key] = now;
        return true;
    }
}
