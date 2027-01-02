using System.Text;

namespace LocalToolkit;

// Framework thread only. One first direct hit per request. A skill confirmation
// can carry no damage at all. A later hit may have lost its source sequence.
internal sealed class PvpImpactTiming
{
    internal readonly record struct Outcome(uint Target, int Index, bool Positive);
    internal readonly record struct Applied(long At, uint Target, uint Global, int Index);
    private sealed class Request(long sent, uint action, uint sequence, uint target)
    {
        internal readonly long Sent = sent;
        internal readonly uint Action = action, Sequence = sequence, Target = target;
        internal long Ack;
        internal bool Ambiguous, Automatic;
    }

    private sealed class Hit(Request request, long at, uint global, int index, bool inferred)
    {
        internal readonly Request Request = request;
        internal readonly uint Global = global;
        internal readonly int Index = index;
        internal readonly long At = at;
        internal readonly bool Inferred = inferred;
        internal long AppliedAt;
        internal int Delay => (int)(Math.Max(At, AppliedAt) - Request.Sent);
    }

    private sealed class History
    {
        internal readonly List<Hit> Hits = new(7);
        internal int Typical, Conservative;
        internal void Update()
        {
            Span<int> values = stackalloc int[7];
            for (var i = 0; i < Hits.Count; ++i) values[i] = Hits[i].Delay;
            values = values[..Hits.Count];
            values.Sort();
            // Upper median for choices, upper quartile for protection. Never
            // reduce the old safety margin, even when casting became instant.
            Typical = values[values.Length / 2];
            Conservative = values[values.Length * 3 / 4];
        }
    }

    private const int MaxMs = 6000;
    private readonly List<Request> pending = new(32);
    private readonly Dictionary<uint, History> skills = new();
    private readonly List<Hit> applying = new(16);
    private readonly Queue<uint> recent = new(64);
    internal bool HasHits => skills.Count > 0;
    internal int PendingCount => pending.Count + applying.Count;
    internal int Samples(uint action) => skills.TryGetValue(action, out var h) ? h.Hits.Count : 0;
    internal int Safety(uint action) => skills.TryGetValue(action, out var h) ? h.Conservative : 0;
    internal int Typical(uint action) => skills.TryGetValue(action, out var h) && h.Hits.Count >= 2 ? h.Typical : 0;

    internal readonly record struct RecentHit(long At, uint Target, uint Action, uint Sequence, bool Inferred, bool Applied);
    internal RecentHit LastHit { get; private set; }

    internal void Track(long now, uint action, uint sequence, uint target, bool automatic = false)
    {
        if (now <= 0 || sequence == 0 || action == 0 || target is 0 or 0xE0000000) return;
        for (var i = pending.Count - 1; i >= 0; --i)
        {
            var r = pending[i];
            if (now - r.Sent > MaxMs) pending.RemoveAt(i);
            else if (r.Sequence == sequence) return;
        }
        if (pending.Count >= 32) pending.RemoveAt(0);
        pending.Add(new(now, action, sequence, target) { Automatic = automatic });
    }

    internal void Receive(long at, uint action, uint sequence, uint error, uint global, ReadOnlySpan<Outcome> effects)
    {
        Request? accepted = null;
        for (var i = pending.Count - 1; i >= 0; --i)
        {
            var r = pending[i];
            if (at - r.Sent > MaxMs) { pending.RemoveAt(i); continue; }
            if (r.Action != action || at < r.Sent || sequence == 0 || sequence != r.Sequence) continue;
            if (error != 0) { pending.RemoveAt(i); return; }
            if (r.Ack == 0) r.Ack = at;
            accepted = r;
        }
        if (error != 0) return;
        if (sequence != 0 && accepted == null)
        {
            // An untracked use (manual input, queue, etc.) makes a subsequent
            // unnumbered hit ambiguous. Do not assign it to an older request.
            foreach (var r in pending)
                if (r.Action == action && r.Sent <= at) r.Ambiguous = true;
            return;
        }
        if (global != 0 && recent.Contains(global)) return;
        if (sequence == 0 && (global == 0 || !PvpProtectionLog.CanInferFirstHit(action))) return;
        foreach (var outcome in effects)
        {
            if (outcome.Target is 0 or 0xE0000000 || (uint)outcome.Index >= 32) continue;
            var match = accepted;
            if (sequence == 0)
            {
                foreach (var candidate in pending)
                {
                    if (candidate.Action != action || candidate.Target != outcome.Target || candidate.Sent > at) continue;
                    if (match != null || candidate.Ambiguous || candidate.Ack == 0 ||
                        at - candidate.Ack is < 0 or > PvpProtectionLog.InferenceWindowMs)
                    {
                        // A later impact must not inherit this unresolved ambiguity.
                        foreach (var r in pending)
                            if (r.Action == action && r.Target == outcome.Target && r.Sent <= at)
                                r.Ambiguous = true;
                        return;
                    }
                    match = candidate;
                }
            }
            if (match == null || match.Target != outcome.Target) continue;
            pending.Remove(match);
            if (global != 0)
            {
                if (recent.Count == 64) recent.Dequeue();
                recent.Enqueue(global);
            }
            if (!outcome.Positive || at <= match.Sent) return;
            if (!skills.TryGetValue(action, out var history)) skills[action] = history = new();
            if (match.Automatic && at >= LastHit.At)
                LastHit = new(at, match.Target, action, match.Sequence, sequence == 0, false);
            var hit = new Hit(match, at, global, outcome.Index, sequence == 0);
            if (history.Hits.Count == 7) history.Hits.RemoveAt(0);
            history.Hits.Add(hit);
            history.Update();
            if (global != 0)
            {
                if (applying.Count == 32) applying.RemoveAt(0);
                applying.Add(hit);
            }
            return;
        }
    }

    internal void Confirm(Applied effect)
    {
        for (var i = applying.Count - 1; i >= 0; --i)
        {
            var h = applying[i];
            if (effect.At - h.Request.Sent > MaxMs || effect.At - h.At > 2000)
            { applying.RemoveAt(i); continue; }
            if (effect.Global != h.Global || effect.Index != h.Index ||
                effect.Target != h.Request.Target || effect.At < h.At) continue;
            applying.RemoveAt(i);
            h.AppliedAt = effect.At;
            if (h.Request.Automatic && LastHit.Sequence == h.Request.Sequence && LastHit.At == h.At)
                LastHit = LastHit with { Applied = true };
            skills[h.Request.Action].Update();
            return;
        }
    }

    // Keep one teammate vote worth more than every timing bonus combined.
    // Before sufficient observations, use a cast + impact estimate.
    internal int SpeedBonus(uint action, int castMs)
    {
        var observed = Typical(action);
        var delay = observed > 0 ? observed : PvpGuardImpact.EstimateMs(action, castMs);
        return Math.Clamp((MaxMs - delay) / 100, 0, 60);
    }

    internal string Describe(Func<uint, string> name, bool bound, bool enabled)
    {
        var text = new StringBuilder(enabled ? "结算预测开启" : "结算预测关闭，仅记录");
        text.Append(bound ? "　已接入目标效果确认" : "　目标效果确认不可用，参考伤害事件");
        if (skills.Count == 0) return text.Append("　暂无匹配首伤").ToString();
        text.AppendLine().Append("从自动请求起算（毫秒）　最近一次确认 / 首伤 / 目标确认　近7次典型值");
        foreach (var (id, history) in skills.OrderByDescending(p => p.Value.Typical))
        {
            var h = history.Hits[^1];
            var applied = h.AppliedAt > 0 ? (h.AppliedAt - h.Request.Sent).ToString() : "—";
            var estimate = history.Hits.Count > 1 ? history.Typical.ToString() : "待采样";
            var contact = PvpProtectionLog.ReferenceEnemy(id) ? "（参考敌人）" : "";
            text.AppendLine().Append($"{name(id)}{contact}　{h.Request.Ack - h.Request.Sent} / {h.At - h.Request.Sent}{(h.Inferred ? "*" : "")} / {applied}　{estimate}（{history.Hits.Count}次）");
        }
        return text.AppendLine().Append("* 无请求序号的首伤按已确认的同招、同目标唯一匹配推定。目标确认不等于净掉血。").ToString();
    }
}
