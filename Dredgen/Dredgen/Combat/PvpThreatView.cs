namespace LocalToolkit;

// Ephemeral framework snapshot. No addresses, player names, map-only dots or guessed LB charge.
// Two preallocated buffers let us carry an observation only across consecutive sightings
// of the same live character, job and faction. Rows and edges have hard display budgets.
internal sealed class PvpThreatView
{
    internal readonly record struct Options(bool Cooldowns, bool Bursts, bool Locks, bool Focus, bool Priority)
    {
        internal bool Enabled => Cooldowns || Bursts || Locks || Focus || Priority;
        internal bool Evaluate => Bursts || Priority;
    }

    internal readonly record struct Link(uint Source, uint Target, bool Hostile, bool Hit);
    internal readonly record struct Readout(uint Id, uint Job, string? Burst, int Rank, int Guard, int Purify, int Key,
        bool Selected, int Locks, int Hits)
    {
        internal bool Timed => Guard + Purify + Key > 0;
    }

    private struct Timer
    {
        internal long At;
        private ulong stamp;
        internal void Mark(long at, ulong sequence, int debounce)
        {
            if (at <= 0 || sequence != 0 && stamp == sequence || At > 0 && at - At < debounce) return;
            At = at;
            stamp = sequence;
        }
        internal readonly int Left(long now, int seconds) =>
            At > 0 && now >= At ? Math.Max(0, seconds - (int)((now - At) / 1000)) : 0;
    }

    private struct Actor
    {
        internal uint Id, Job, Aim, Hit;
        internal bool Enemy, Guarding, Protected;
        internal float Distance2;
        internal int Aiming, Striking;
        internal long LastHit;
        internal Timer Guard, Purify, Key;
        internal PvpThreatCatalog.Threat Window;
    }

    private const int Capacity = 129, PerSide = 3;
    private Actor[] players = new Actor[Capacity], previous = new Actor[Capacity];
    private Dictionary<uint, int> indices = new(Capacity), last = new(Capacity);
    private readonly Link[] links = new Link[PerSide * 2];
    private readonly uint[] bursts = new uint[3];
    private int count, linkCount, burstCount;
    private long sample;
    private uint owner, selected;
    private bool ready;
    private Options options;
    internal ReadOnlySpan<Link> Links => links.AsSpan(0, linkCount);
    internal ReadOnlySpan<uint> Bursts => bursts.AsSpan(0, burstCount);
    internal Readout Summary { get; private set; }
    internal int CooldownCount { get; private set; }
    internal int ObservedBursts { get; private set; }
    internal int LockCount { get; private set; }
    internal int FocusCount { get; private set; }
    internal int IncomingGroups { get; private set; }
    internal bool HasFrame => ready;
    internal PvpThreatCatalog.Threat Window(uint id) =>
        indices.TryGetValue(id, out var index) ? players[index].Window : default;

    internal bool Fresh(long now) => ready && now - sample is >= 0 and <= PvpTeamPolicy.StaleMs;

    internal void Reset()
    {
        ready = false;
        sample = owner = selected = 0;
        indices.Clear();
        last.Clear();
        options = default;
        ClearFrame();
    }

    private void ClearFrame()
    {
        count = linkCount = burstCount = 0;
        CooldownCount = ObservedBursts = LockCount = FocusCount = IncomingGroups = 0;
        Summary = default;
    }

    internal void Begin(long now, uint self, uint job, uint current, Options flags)
    {
        if (!Fresh(now) || owner != self || players[0].Job != job) Reset();
        ready = false;
        (players, previous) = (previous, players);
        (indices, last) = (last, indices);
        indices.Clear();
        ClearFrame();
        sample = now;
        owner = self;
        selected = current;
        options = flags;
        Add(self, job, false, current, 0, false, false, default, 0);
    }

    internal void Add(uint id, uint job, bool enemy, uint aim, float distance2, bool guarding, bool protectedTarget,
        ReadOnlySpan<uint> statuses, uint casting)
    {
        if (count == Capacity || id is 0 or 0xE0000000 || job == 0 || !float.IsFinite(distance2) ||
            !indices.TryAdd(id, count)) return;
        ref var a = ref players[count++];
        a = new Actor { Id = id, Job = job, Enemy = enemy, Aim = aim, Distance2 = distance2,
            Guarding = guarding, Protected = protectedTarget };
        if (last.TryGetValue(id, out var index))
        {
            ref readonly var old = ref previous[index];
            if (old.Job == job && old.Enemy == enemy)
            {
                if (options.Focus && old.LastHit > 0 && sample - old.LastHit <= PvpTeamPolicy.RecentMs)
                {
                    a.Hit = old.Hit;
                    a.LastHit = old.LastHit;
                }
                if (enemy && options.Cooldowns)
                {
                    a.Guard = old.Guard;
                    a.Purify = old.Purify;
                    a.Key = old.Key;
                    if (guarding && !old.Guarding) a.Guard.Mark(sample, 0, 5000);
                }
            }
        }
        if (!enemy || !options.Evaluate) return;
        var best = PvpThreatCatalog.Cast(job, casting);
        foreach (var status in statuses)
        {
            if (best.Rank == 2) break;
            var offer = PvpThreatCatalog.Burst(job, status);
            if (offer.Rank > best.Rank) best = offer;
        }
        a.Window = best;
    }

    // A target-directed area action may have just one victim. If the packet
    // names a different primary, that victim is still splash damage.
    internal static bool Primary(uint id, uint requested, int count) =>
        id is not (0 or 0xE0000000) && (requested is not (0 or 0xE0000000)
            ? id == requested : count == 1);

    internal static ulong Receipt(uint action, ushort source, uint global, bool targets)
    {
        if (action is not (PvpAbilityPolicy.Guard or PvpAbilityPolicy.Purify) && !PvpThreatCatalog.IsKey(action)) return 0;
        return source != 0 ? source : targets && global != 0 ? (1UL << 32) | global : 0;
    }

    internal void Effect(long at, uint source, uint action, ulong sequence, uint victim)
    {
        if (at <= 0 || at > sample || sample - at > PvpTeamPolicy.StaleMs ||
            !indices.TryGetValue(source, out var from)) return;
        ref var a = ref players[from];
        if (options.Focus && victim != 0 && at >= a.LastHit && indices.TryGetValue(victim, out var to) &&
            players[to].Enemy != a.Enemy)
        {
            a.Hit = victim;
            a.LastHit = at;
        }
        if (sequence == 0 || !a.Enemy || !options.Cooldowns) return;
        if (action == PvpAbilityPolicy.Guard) a.Guard.Mark(at, sequence, 5000);
        else if (action == PvpAbilityPolicy.Purify) a.Purify.Mark(at, sequence, 3000);
        else if (action != 0 && action == PvpThreatCatalog.Skill(a.Job).Action) a.Key.Mark(at, sequence, 1500);
    }

    // Resolve both ends after all players have been sampled. One current target and at
    // most one recent primary victim per source. A soft lock never counts as a hit.
    internal void Complete()
    {
        if (count == 0 || players[0].Id != owner) return;
        for (var i = 0; i < count; i++)
        {
            ref var a = ref players[i];
            if (options.Locks && indices.TryGetValue(a.Aim, out var aim) && players[aim].Enemy != a.Enemy)
            {
                players[aim].Aiming++;
                LockCount++;
            }
            else a.Aim = 0;
            if (options.Focus && indices.TryGetValue(a.Hit, out var hit) && players[hit].Enemy != a.Enemy)
                players[hit].Striking++;
            else a.Hit = 0;
        }

        Span<int> priority = stackalloc int[3];
        Span<int> weights = stackalloc int[6];
        Span<Link> choices = stackalloc Link[6];
        var allies = 0;
        var enemies = 0;
        var top = 0;
        Link otherGroup = default;
        var otherScore = 0;
        for (var i = 0; i < count; i++)
        {
            ref readonly var a = ref players[i];
            if (a.Striking >= 2) FocusCount++;
            if (!a.Enemy && a.Striking >= 2) IncomingGroups++;
            var focused = a.Hit != 0 && players[indices[a.Hit]].Striking >= 2;
            if (a.Enemy)
            {
                var window = a.Window.Rank;
                if (window > 0) ObservedBursts++;
                var row = Read(a);
                if (row.Timed) CooldownCount++;
                var proximity = Math.Max(0, 100 - (int)MathF.Sqrt(Math.Max(0, a.Distance2)));
                var level = window * 1000 + (focused ? a.Hit == owner ? 850 : 650 : 0) +
                    (a.Id == selected ? 400 : 0) + (a.Aim == owner ? 300 : 0) + proximity;
                if (options.Bursts && window > 0)
                {
                    var slot = Insert(priority, ref burstCount, level);
                    if (slot >= 0)
                    {
                        for (var j = burstCount - 1; j > slot; --j) bursts[j] = bursts[j - 1];
                        bursts[slot] = a.Id;
                    }
                }
                if (row.Timed || row.Rank > 0)
                {
                    // Prefer the selected opponent for timers. A confirmed strong
                    // offensive window aimed at us takes precedence over timers alone.
                    var value = 1 + proximity + (row.Selected ? 4200 : 0) + row.Rank * 1200 +
                        (row.Rank == 2 && a.Aim == owner ? 3500 : 0);
                    if (value > top) { top = value; Summary = row; }
                }
            }
            if (a.Aim == 0 && a.Hit == 0) continue;
            var target = focused ? a.Hit : a.Aim;
            if (target == 0) continue;
            ref readonly var b = ref players[indices[target]];
            var score = (focused ? 4000 : 0) + (target == owner ? 1800 : 0) +
                (a.Id == selected || target == selected ? 900 : 0) + Math.Min(10, b.Striking) * 40 +
                (a.Id == owner ? 300 : 0) + Math.Max(0, 100 - (int)MathF.Sqrt(a.Distance2));
            var offset = a.Enemy ? PerSide : 0;
            ref var size = ref (a.Enemy ? ref enemies : ref allies);
            var edge = new Link(a.Id == owner ? 0 : a.Id, target == owner ? 0 : target, a.Enemy, focused);
            if (focused && a.Enemy && target != owner && score > otherScore)
            {
                otherGroup = edge;
                otherScore = score;
            }
            var place = Insert(weights.Slice(offset, PerSide), ref size, score);
            if (place < 0) continue;
            for (var j = size - 1; j > place; --j) choices[offset + j] = choices[offset + j - 1];
            choices[offset + place] = edge;
        }
        // Focused links sort ahead of every lock. Avoid filling leftover slots
        // with unrelated locks. Keep one teammate visible even under a 3v1.
        enemies = VisibleCount(choices.Slice(PerSide, enemies), 2);
        allies = VisibleCount(choices[..allies], IncomingGroups > 0 ? 1 : 2);
        if (enemies == 3 && otherScore > 0 && choices[PerSide + 2].Target == 0)
            choices[PerSide + 2] = otherGroup;
        choices[..allies].CopyTo(links);
        choices.Slice(PerSide, enemies).CopyTo(links.AsSpan(allies));
        linkCount = enemies + allies;
        ready = true;
    }

    private static int VisibleCount(ReadOnlySpan<Link> side, int locks)
    {
        if (side.IsEmpty || !side[0].Hit) return Math.Min(side.Length, locks);
        var n = 1;
        while (n < side.Length && side[n].Hit) ++n;
        return n;
    }

    private static int Insert(Span<int> weights, ref int size, int value)
    {
        var at = 0;
        while (at < size && weights[at] >= value) at++;
        if (at == weights.Length) return -1;
        if (size < weights.Length) ++size;
        for (var i = size - 1; i > at; i--) weights[i] = weights[i - 1];
        weights[at] = value;
        return at;
    }

    private Readout Read(in Actor a) => new(a.Id, a.Job, options.Bursts ? a.Window.Name : null,
        options.Bursts ? a.Window.Rank : 0, a.Guard.Left(sample, PvpThreatCatalog.GuardSeconds),
        a.Purify.Left(sample, PvpThreatCatalog.PurifySeconds), a.Key.Left(sample, PvpThreatCatalog.Skill(a.Job).Seconds),
        a.Id == selected, a.Aiming, a.Striking);

    internal int Priority(uint id, long now)
    {
        if (!options.Priority || !Fresh(now) || !indices.TryGetValue(id, out var index)) return 0;
        ref readonly var actor = ref players[index];
        return actor.Enemy && !actor.Guarding && !actor.Protected ? actor.Window.Rank : 0;
    }

    internal string Detail(uint id, long now)
    {
        if (!Fresh(now) || !indices.TryGetValue(id, out var index)) return "";
        var row = Read(players[index]);
        var text = row.Rank > 0 ? $"爆发 {row.Burst}" : "";
        if (row.Timed)
        {
            if (text.Length > 0) text += "\n";
            text += "预计冷却";
            if (row.Guard > 0) text += $"  防御 {row.Guard}秒";
            if (row.Purify > 0) text += $"  净化 {row.Purify}秒";
            if (row.Key > 0) text += $"  {PvpThreatCatalog.Skill(row.Job).Name} {row.Key}秒";
        }
        if (row.Locks > 0 || row.Hits >= 2)
        {
            if (text.Length > 0) text += "\n";
            if (row.Locks > 0) text += $"被锁定 {row.Locks}人  ";
            if (row.Hits >= 2) text += $"被集火 {row.Hits}人";
        }
        return text;
    }
}
