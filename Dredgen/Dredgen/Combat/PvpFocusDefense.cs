namespace LocalToolkit;

// Only the automatic survival pass consumes these decisions. Damage already
// reflected in HP or shield is removed by the shared Pending() window.
internal static class PvpFocusDefense
{
    internal enum Risk { None, Watch, High, Critical }
    internal enum Save { None, ReserveLast, LowYield, RecentHeal }

    internal readonly record struct Sample(
        uint Hp, uint Max, uint Mp, int Shield, long Pending, int Loss, int SpanMs,
        int Attackers, int Aimed, bool Fresh, bool Safe, bool Marked, bool RecentlyHealed);

    internal readonly record struct Plan(
        Risk Level, bool EarlyGuard, bool EarlyHeal, bool Retreat, bool StopDrink,
        Save SaveMp, long Forecast, bool Marked)
    {
        internal bool Critical => Level == Risk.Critical;
    }

    internal static Plan Decide(in Sample s, bool defend, bool budget)
    {
        if (!defend && !budget || s.Hp == 0 || s.Hp > s.Max || s.Shield is < 0 or > 100) return default;
        var hp = (long)s.Hp;
        var max = (long)s.Max;
        var shield = max * s.Shield / 100;
        var pending = Math.Clamp(s.Pending, 0, max * 2);
        var loss = Math.Clamp((long)s.Loss, 0, max);
        var hits = s.Fresh ? s.Attackers : 0;
        var locks = s.Fresh ? s.Aimed : 0;
        var marked = s.Marked && s.Fresh;
        var contact = hits > 0 || pending > 0 || loss > 0;
        var group = hits >= 2 || hits > 0 && locks >= 2 || locks >= 3 && contact;
        // Never extrapolate a lone HP tick as sustained damage. Forecast at
        // most half a second and cap the speculative portion at 30% of max.
        var falling = s.SpanMs is > 0 and <= 850 && loss * 100 >= max * 9;
        var pressure = group && falling ?
            Math.Min(max * 30 / 100, loss * 500 / Math.Max(500, s.SpanMs)) : 0;
        var left = Math.Max(0, hp + shield - pending - pressure);
        var critical = contact && (pending >= hp + shield ||
            left * 100 <= max * 30 && (group || pending > 0 || falling));
        var high = critical || marked || group && (falling || pending > 0 || hits >= 2) ||
            pending * 100 >= max * 18;
        var level = critical ? Risk.Critical : high ? Risk.High :
            contact || locks > 0 ? Risk.Watch : Risk.None;
        // Zantetsuken ignores Guard. The mark by itself only promotes a
        // retreat. Do not waste Guard or MP solely because it is present.
        // A full-bar effect already observed during Kuzushi is not a new
        // opportunity to intercept the hit. Keep ordinary survival available.
        var canAdvance = defend && !(marked && pending >= max);
        var guard = canAdvance && (critical || group && (falling || pending > 0) && left * 100 <= max * 63);
        var missing = max - hp;
        var heal = canAdvance && s.Mp >= 2000 && missing > 0 && high &&
            (group || pending > 0 || critical) && left * 100 <= max * 78 &&
            (missing >= 8000 || critical || pending > shield + 8000);
        var retreat = defend && (critical || marked || group && high && left * 100 <= max * 48);
        var drink = marked || hits > 0 || locks > 0 || loss > 0 || pending > 0;
        var save = Save.None;
        if (budget && s.Fresh && s.Mp >= 2000 && missing > 0 && !high && !contact && !marked)
        {
            if (s.Safe && locks == 0 && s.Mp < 4000 && hp * 100 > max * 60) save = Save.ReserveLast;
            else if (locks == 0 && s.RecentlyHealed && missing < 8000) save = Save.RecentHeal;
            else if (locks == 0 && s.Safe && missing < 10400) save = Save.LowYield;
        }
        return new(level, guard, heal, retreat, drink, save, left, marked);
    }

    // A second Ninja warning can arrive just after the pre-heal succeeded.
    // Use the live HP (not a promised +16000) and exempt all real pressure.
    internal static bool SkipRepeatNinja(in Sample s, bool ninja) =>
        ninja && s.RecentlyHealed && s.Fresh && s.Hp < s.Max && s.Max - s.Hp < 4800 &&
        s.Hp * 100UL > s.Max * 90UL && !s.Marked && s.Pending == 0 && s.Loss == 0 &&
        s.Aimed <= 1 && s.Attackers <= 1;

    internal static bool Wait(bool critical, bool affordable, float remaining) =>
        critical && affordable && remaining is > 0 and <= .21f;

    // A fixed ring is sampled alongside LimitSafety, even during animation
    // locks. A heal wipes old pressure rather than projecting it twice.
    internal sealed class Window
    {
        private readonly (long At, uint Hp)[] samples = new (long, uint)[32];
        private int next, count;
        private long lastDrop, last;
        private uint previous, max;
        internal int Loss { get; private set; }
        internal int SpanMs { get; private set; }

        internal void Reset()
        {
            next = count = Loss = SpanMs = 0;
            lastDrop = last = previous = max = 0;
        }

        internal void Observe(long now, uint hp, uint maximum)
        {
            if (hp == 0 || hp > maximum) { Reset(); return; }
            if (now - last is < 0 or > 550 || max != maximum ||
                hp > previous && hp - previous >= maximum / 10) Reset();
            if (previous > hp) lastDrop = now;
            previous = hp;
            max = maximum;
            last = now;
            uint peak = hp;
            SpanMs = 0;
            if (now - lastDrop is >= 0 and <= 450)
                for (var i = 0; i < count; i++)
                {
                    var item = samples[i];
                    if (now - item.At is < 0 or > 850 || item.Hp <= hp) continue;
                    if (item.Hp > peak || item.Hp == peak && now - item.At < SpanMs)
                    {
                        peak = item.Hp;
                        SpanMs = (int)(now - item.At);
                    }
                }
            Loss = (int)(peak - hp);
            samples[next] = (now, hp);
            next = (next + 1) % samples.Length;
            count = Math.Min(count + 1, samples.Length);
        }
    }
}
