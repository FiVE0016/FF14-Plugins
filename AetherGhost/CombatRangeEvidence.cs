namespace LocalToolkit;

// Read-only evidence for movement. A new player, duty, job or battle detaches
// the old receiver, including any callback still completing on another thread.
internal sealed class CombatRangeEvidence
{
    internal readonly record struct Sample(ulong Target, uint Action, long At, bool Confirmed);
    private volatile Session? active;

    internal Session? Watch(uint source) => active is { } s && source == s.Player ? s : null;
    internal void Reset() => active = null;
    internal void SetScope(uint player, uint territory, uint job)
    {
        if (!ValidId(player) || territory == 0 || job == 0) Reset();
        else if (active is not { } s || !s.Matches(player, territory, job))
            active = new(player, territory, job);
    }

    internal Sample Read(uint player, uint territory, uint job, long now, bool pursuit = false) =>
        active is { } s && s.Matches(player, territory, job) ? s.Read(now, pursuit) : default;

    private static bool ValidId(ulong id) => id is > 0 and < uint.MaxValue and not 0xE0000000;
    // Only an accepted, targeted damaging GCD can bridge the short wait for
    // an effect. CN non-damaging debuffs can also have a magic attack type.
    internal static bool DirectGcd(uint action, uint category, int cast, uint attackType) =>
        action is > 8 and < 1_000_000 && category is 2 or 3 && cast == 1 && attackType != 0 &&
        action is not (164 or 178 or 7424 or 17864 or 17865 or 16540 or 3599 or 3608 or 16554 or
            24293 or 24308 or 24314);

    internal sealed class Session(uint player, uint territory, uint job)
    {
        internal uint Player => player;
        private readonly Lock gate = new();
        private Sample last;
        private uint sequence;
        internal bool Matches(uint id, uint zone, uint role) => id == player && zone == territory && role == job;

        internal void Accepted(long now, uint action, ulong target)
        {
            if (!ValidId(target) || target == player || action is <= 8 or >= 1_000_000) return;
            lock (gate)
            {
                if (now < last.At || last.Confirmed && last.Target == target && now - last.At <= 2000) return;
                last = new(target, action, now, false);
            }
        }

        internal void Effect(long now, uint action, uint sourceSequence, uint globalSequence, ulong primary,
            ReadOnlySpan<(ulong Id, int Damage)> hits)
        {
            // Reject periodic ticks, passive auto-attacks, self-centred AoEs,
            // immune hits and secondary targets. A target selection alone
            // never reaches either recorder.
            if (sourceSequence == 0 || action is <= 8 or >= 1_000_000 || !ValidId(primary) || primary == player) return;
            foreach (var hit in hits)
            {
                if (hit.Id != primary || hit.Damage <= 0) continue;
                lock (gate)
                {
                    if (now < last.At || globalSequence != 0 && sequence == globalSequence) return;
                    sequence = globalSequence;
                    last = new(primary, action, now, true);
                }
                return;
            }
        }

        internal Sample Read(long now, bool pursuit = false)
        {
            lock (gate)
            {
                var age = now - last.At;
                return age >= 0 && age <= (last.Confirmed ? (pursuit ? 8000 : 3500) : 1200) ? last : default;
            }
        }
    }
}
