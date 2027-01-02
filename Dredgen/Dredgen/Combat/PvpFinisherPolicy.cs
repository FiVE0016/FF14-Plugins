namespace LocalToolkit;

// One short history per visible player. Track actual HP changes, not changes
// in mitigation, shield expiry or how often the same target was queried.
internal sealed class PvpFinisherPolicy
{
    internal const int ImpactMs = 1500;
    private readonly Queue<(long At, long Delta)> changes = new(8);
    private uint hp, max;
    private int shield = -1;
    private long barrierAt = -1;
    private long lastGain = -1, healAt = -1;
    private int observedHeal;

    // A healing effect is not the resulting HP increase. Keep the strongest
    // recent receipt only until HP catches up, without stacking duplicates.
    internal void ObserveHeal(long at, int value)
    {
        if (value <= 0 || hp == 0 || hp >= max || at < 0 || at <= lastGain || at < healAt ||
            at < LastSample - 240) return;
        if (at - healAt <= 240 && value <= observedHeal) return;
        healAt = at;
        observedHeal = value;
    }

    internal int PendingHeal(long now) =>
        healAt >= 0 && now - healAt is >= 0 and <= 240 ? Math.Min((int)(max - hp), observedHeal) : 0;
    // Positive damage effects identify distinct other players, including a
    // third Frontline team. Only observed HP changes provide the loss rate.
    private readonly (uint Id, long At)[] pressure = new (uint, long)[4];
    internal void ObservePressure(long at, uint source)
    {
        if (source is 0 or 0xE0000000 || hp == 0 || at < LastSample - ImpactMs) return;
        var slot = 0;
        for (int i = 0; i < pressure.Length; ++i)
        {
            if (pressure[i].Id == source)
            {
                if (pressure[i].At < at) pressure[i] = (source, at);
                return;
            }
            if (pressure[i].At < pressure[slot].At) slot = i;
        }
        if (at >= pressure[slot].At) pressure[slot] = (source, at);
    }

    // Actual net HP change is a corroborating signal only. It must not be
    // added to future damage or credited a second time after a hit arrives.
    internal long RecentLoss(long now)
    {
        long loss = 0;
        foreach (var (at, delta) in changes)
            if (now - at is >= 0 and <= 800) loss -= delta;
        return Math.Max(0, loss);
    }

    internal int Sources(long now, int window = ImpactMs)
    {
        var n = 0;
        foreach (var (id, at) in pressure)
            if (id != 0 && now >= at && now - at <= window) ++n;
        return n;
    }

    internal enum Risk { Clear, Watch, InFlight, LowAndFalling, Crossfire }

    internal static bool DelaySpender(Risk risk) =>
        risk is Risk.InFlight or Risk.LowAndFalling or Risk.Crossfire;

    // Use actual short bursts even before two distinct waves can be measured.
    // RecentLoss and the pressure records can represent the same attacks as
    // pending. Never add them or project the observed HP drop a second time.
    internal Risk ShortRisk(long now, int shieldPercent, int delayMs, bool large,
        PvpArrivalPolicy.Forecast pending)
    {
        if (hp == 0 || shieldPercent is < 0 or > 100 || delayMs < 950 ||
            now - LastSample is < 0 or > 350) return Risk.Clear;
        if (pending.Strong) return Risk.InFlight;
        var raw = hp + (max * (long)shieldPercent + 99) / 100;
        var sources = Sources(now);
        if (sources < 2) return Risk.Clear;
        var loss = RecentLoss(now);
        if (pending.Sources > 0 && pending.Estimated * 10L >= raw * 8 &&
            loss * 4 >= raw && raw * 2 <= max) return Risk.InFlight;
        // Only the large battles have enough simultaneous damage sources to
        // justify a hold from recent pressure without a known incoming attack.
        if (!large || delayMs < 1100 || raw * 2 > max) return Risk.Clear;
        if (raw * 100 <= max * 15L && loss * 2 >= raw && Sources(now, 750) > 0)
            return Risk.LowAndFalling;
        if (sources >= 4 && Sources(now, 900) >= 2)
        {
            // Several weak splashes on a player who just left Guard can
            // otherwise cost a genuine kill. Keep a lone viable target unless
            // three independent attacks overlap in half a second.
            if (Sources(now, 500) >= 3) return Risk.Crossfire;
            if (raw * 5 <= max * 2L || loss * 4 >= raw) return Risk.Watch;
        }
        return Risk.Clear;
    }

    // Soft ranking only. A fresh barrier is already in effectiveHp, never add
    // it twice. Observed MP is an opportunity for a heal, not a guaranteed cast.
    internal bool RecoveryRisk(long now, int delay, uint mp, double effectiveHp, int limit)
    {
        if (hp == 0 || delay < 950 || now - LastSample is < 0 or > 350 ||
            !(effectiveHp > 0 && effectiveHp <= limit)) return false;
        var raw = hp + max * (Math.Max(0, shield) / 100.0);
        var margin = raw * (limit / effectiveHp - 1);
        if (shield > 0 && barrierAt >= 0 && now - barrierAt is >= 0 and <= 500 &&
            margin < max * .1) return true;
        if (mp < 2000 || margin >= Math.Min(16000, max - hp)) return false;
        if (mp >= 4000 && delay >= 1300 && margin < 8000) return true;
        foreach (var (at, delta) in changes)
            if (delta >= 4000 && now - at is >= 0 and <= 800) return true;
        return false;
    }

    internal bool LikelyGone(long now, int delayMs, int shieldPercent, out int sources)
    {
        sources = Sources(now);
        if (hp == 0 || delayMs <= 0 || sources < 2 || now - LastSample is < 0 or > 500) return false;
        long first = long.MaxValue, last = long.MinValue, loss = 0;
        foreach (var (at, delta) in changes)
        {
            if (now - at is < 0 or > ImpactMs) continue;
            if (delta > 0) loss -= delta;
            else if (-delta >= max * .02)
            {
                loss -= delta;
                first = Math.Min(first, at);
                last = Math.Max(last, at);
            }
        }
        if (loss <= 0 || first >= last || now - last > 450 ||
            last - first < (sources >= 4 ? 150 : 250)) return false;
        var raw = hp + max * (Math.Max(0, shieldPercent) / 100.0);
        // No multiplier per attacker. Require a safety margin for a small
        // coordinated focus, and never extrapolate beyond the sample window.
        return loss * (double)Math.Min(ImpactMs, delayMs) / Math.Max(750, now - first) >=
            raw * (sources >= 4 ? 1.05 : 1.35);
    }
    internal long LastSample { get; private set; }
    internal PvpArrivalPolicy? Arrival { get; set; }

    internal void Sample(long now, uint current, uint maximum, int shieldPercent = -1)
    {
        if (current == 0 || current > maximum || maximum != max || hp == 0 ||
            now < LastSample || now - LastSample > 500)
        {
            changes.Clear();
            Array.Clear(pressure);
            Arrival = null;
            shield = -1;
            barrierAt = -1;
            lastGain = healAt = -1;
            observedHeal = 0;
        }
        else if (current != hp)
        {
            changes.Enqueue((now, (long)current - hp));
            if (current > hp)
            {
                lastGain = now;
                healAt = -1;
                observedHeal = 0;
            }
        }
        while (changes.TryPeek(out var first) && now - first.At > ImpactMs) changes.Dequeue();
        if (shieldPercent is >= 0 and <= 100)
        {
            if (shield >= 0 && shieldPercent > shield) barrierAt = now;
            shield = shieldPercent;
        }
        hp = current <= maximum ? current : 0;
        max = maximum;
        LastSample = now;
    }

    internal bool CanFinish(long now, int shieldPercent, double effectiveHp, int allies, int delayMs = ImpactMs) =>
        CanLand(now, shieldPercent, effectiveHp, allies, 40000, Math.Max(ImpactMs, delayMs), true);

    internal bool CanLand(long now, int shieldPercent, double effectiveHp, int allies, int limit, int delayMs,
        bool reserveTick = false, bool observedRecovery = false)
    {
        // Never use speculative allied damage to meet the current threshold.
        if (hp == 0 || !(effectiveHp > 0 && effectiveHp <= limit) || delayMs <= 0) return false;
        var forecast = Math.Min(6000, delayMs);
        var raw = hp + max * (Math.Max(0, shieldPercent) / 100.0);
        var regen = reserveTick ? max * .02 : 0;
        double healing = 0, damage = 0;
        long oldest = 0, newest = long.MaxValue;
        foreach (var (at, delta) in changes)
        {
            var age = now - at;
            if (age < 0 || age > ImpactMs) continue;
            if (delta > 0)
            {
                // A recent natural tick is unlikely to repeat before impact.
                if (Math.Abs(delta - max * .02) < 1) regen = 0;
                else if (delta > max * .02) healing += delta * (1 - age / (double)ImpactMs);
            }
            else if (allies > 0 && -delta >= max * .02)
            {
                oldest = Math.Max(oldest, age);
                newest = Math.Min(newest, age);
                damage -= delta;
            }
        }

        // One possible natural tick and at most one Recuperate. The measured
        // losses already include allied hits, so never multiply by vote count.
        // Look back over the same recent 1.5 seconds. Only the forward
        // projection changes with the skill's arrival time.
        var recovery = Math.Min(max - hp, regen + Math.Min(16000, healing * forecast / ImpactMs));
        if (observedRecovery) recovery = Math.Max(recovery, PendingHeal(now));
        double incoming = 0;
        if (newest <= ImpactMs / 2 && oldest - newest >= 250)
        {
            // Require distinct waves, not a single hit or simultaneous packets.
            // Use the interval between hits (at least 600 ms for the estimate)
            // so another poll alone cannot immediately reverse the decision.
            incoming = damage * forecast / Math.Max(600, oldest - newest);
        }
        // Check both ends independently. Do not count on allies to offset a
        // heal, or on a possible heal to save a target already dying to focus.
        return incoming < raw && (raw + recovery) * (effectiveHp / raw) <= limit;
    }
}
