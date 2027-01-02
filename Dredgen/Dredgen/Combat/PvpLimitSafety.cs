namespace LocalToolkit;

// Only the first bar-consuming offensive action. Defensive, control, healing,
// drain, party support and free follow-ups must still be able to save a life.
internal sealed class PvpLimitSafety
{
    internal static bool Offensive(uint action, bool enemy) =>
        action is 29415 or 29515 or 29537 or 29662 or 29673 || enemy && action == 41498;

    internal enum Reason { Clear, Pending, Critical, Focused, Collapse }

    private readonly Queue<(long At, uint Hp)> samples = new(32);
    private uint maxHp, lastHp;
    private long lastSample, lastDrop;
    internal uint Loss { get; private set; }
    private long period;

    internal void Reset()
    {
        samples.Clear();
        maxHp = lastHp = Loss = 0;
        lastSample = lastDrop = period = 0;
    }

    // Retain the previous 1.6 s even if the final half second was quiet.
    // A substantial heal starts a fresh trajectory. Use the most recent
    // occurrence of the peak to avoid diluting a fast drop after a plateau.
    internal void Sample(long now, uint hp, uint max)
    {
        if (max == 0 || hp == 0 || hp > max) { Reset(); return; }
        if (max != maxHp || now < lastSample || now - lastSample > 550 ||
            hp > lastHp && (hp - lastHp) * 10UL >= max) Reset();
        maxHp = max;
        if (hp < lastHp) lastDrop = now;
        lastHp = hp;
        lastSample = now;
        while (samples.TryPeek(out var head) && now - head.At > 1600) samples.Dequeue();
        if (samples.Count >= 48) samples.Dequeue();
        samples.Enqueue((now, hp));
        uint peak = hp;
        period = 0;
        foreach (var s in samples)
            if (s.Hp >= peak) (peak, period) = (s.Hp, now - s.At);
        Loss = peak - hp;
    }

    internal Reason Assess(long now, uint hp, uint max, int shield, long pending, int delay,
        int attackers, int aimed, bool burst, bool smart = false)
    {
        if (max == 0 || hp == 0 || hp > max || shield is < 0 or > 100) return Reason.Clear;
        var effective = hp + (long)max * shield / 100;
        if (pending >= effective) return Reason.Pending;
        var remaining = effective - Math.Max(0, pending);
        var recent = max == maxHp && hp == lastHp && now - lastSample is >= 0 and <= 300 &&
            now - lastDrop is >= 0 and <= 1450 && Loss * 100UL >= 5UL * max;
        // Being low, or merely appearing on opponents' target bars, is
        // insufficient on its own. The next decision uses live HP and shields.
        if (remaining * 5 <= max && (recent || attackers > 0 || pending > 0))
            return Reason.Critical;
        // A slow spender may fail even above half HP during a sudden focus.
        // Require recent actual HP loss, not target bars alone. Never scale
        // the measured drop by the attacker count.
        if (smart && recent && delay >= 1100 && now - lastDrop <= 350 && period <= 800 &&
            remaining * 2 > max && remaining * 10 <= max * 7L && attackers >= 3 &&
            Loss * 100L >= max * 25L && Loss * (long)Math.Min(delay, 1600) >= remaining * 950)
            return Reason.Collapse;
        if (!recent || remaining * 2 > max || now - lastDrop > 750 ||
            !(burst || attackers >= 2 || attackers >= 1 && aimed >= 2))
            return Reason.Clear;
        var projected = Loss * (long)Math.Clamp(delay, 600, 1800) / Math.Max(800, period);
        return projected >= remaining ? Reason.Focused : Reason.Clear;
    }

    // Short window from the damage effect to HP application. Match by
    // (global sequence, target index). Also expire without a BMR subscription.
    // Generation prevents a delayed network callback crossing a match reset.
    internal sealed class DamageWindow
    {
        private readonly record struct Hit(long At, uint Global, int Index, long Amount, bool Applied = false);
        private readonly Hit[] hits = new Hit[16];
        private int head, generation;
        private volatile uint owner;
        internal uint Owner => owner;
        internal int Generation => Volatile.Read(ref generation);

        internal void Bind(uint id)
        {
            lock (hits)
            {
                owner = 0;
                Interlocked.Increment(ref generation);
                head = 0;
                Array.Clear(hits);
                owner = id;
            }
        }

        internal void Observe(int stamp, uint target, long now, uint global, int index, long amount)
        {
            if (target == 0 || global == 0 || index is < 0 or >= 32 || amount <= 0) return;
            lock (hits)
            {
                if (stamp != generation || target != owner) return;
                foreach (var h in hits)
                    if (h.Global == global && h.Index == index && now - h.At is >= 0 and <= 200) return;
                hits[head] = new(now, global, index, amount);
                head = (head + 1) % hits.Length;
            }
        }

        internal void Applied(uint target, uint global, int index)
        {
            if (target == 0 || target != owner || global == 0) return;
            lock (hits)
                for (var i = 0; i < hits.Length; ++i)
                    if (target == owner && hits[i].Global == global && hits[i].Index == index)
                        hits[i] = hits[i] with { Applied = true };
        }

        // Consume the measured HP/shield loss once, first against acknowledged
        // hits and then oldest-first without callbacks. A small loss must not
        // erase other incoming hits in the same frame.
        internal void Sync(long now, long loss)
        {
            if (loss <= 0) return;
            lock (hits)
            {
                for (int pass = 0; pass < 2 && loss > 0; ++pass)
                    for (int i = 0; i < hits.Length && loss > 0; ++i)
                    {
                        ref var h = ref hits[(head + i) % hits.Length];
                        if (h.Applied != (pass == 0) || h.Amount == 0 || now - h.At is < 0 or > 200) continue;
                        var spent = Math.Min(loss, h.Amount);
                        h = h with { Amount = h.Amount - spent };
                        loss -= spent;
                    }
            }
        }

        internal long Pending(long now)
        {
            long sum = 0;
            lock (hits)
                foreach (var h in hits)
                    if (!h.Applied && now - h.At is >= 0 and <= 200) sum += h.Amount;
            return sum;
        }
    }
}
