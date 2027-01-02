using System.Numerics;

namespace LocalToolkit;

// CN 1313. The director publishes strategic objectives separately from AgentMap's
// ordinary markers. Accept each published state independently (including late joins).
internal sealed class PvpWorqorSites
{
    internal const uint DirectorId = 0x8003A02F;
    internal const uint SiteUpdate = 0x1B;

    // Index follows the director, not the translated display name. PlaceName 5434
    // and 5435 have reversed display numbers on the CN client. Positions are X/Z
    // from y6p1/level/planmap.lgb, LVD_gimmick_A1..A3, B1..B6, C1..C3.
    private static readonly Vector2[] Positions =
    [
        new(-60.99f, 16.93f), new(-17.86f, -60.02f), new(52.21f, 34.08f),
        new(-78.04f, 131.91f), new(104.06f, 146.01f), new(112.20f, 35.04f),
        new(93.04f, -106.10f), new(-70.06f, -163.95f), new(-120.03f, 1.93f),
        new(-165.91f, 125.08f), new(192.54f, 75.00f), new(80.05f, -224.06f)
    ];

    // Match only measured objective anchors, never assign a nearby character to a pad.
    internal static ReadOnlySpan<Vector2> Anchors => Positions;
    internal static int IndexAt(Vector2 world)
    {
        for (var i = 0; i < Positions.Length; ++i)
            if (Vector2.DistanceSquared(Positions[i], world) <= 4) return i + 1;
        return 0;
    }

    // Team is the director's zero-based GrandCompany index (Maelstrom, Adder,
    // Flames). A preview is unowned, regardless of the local team.
    internal readonly record struct Site(int Index, Vector2 Position, int Team, bool Pending, char Rank)
    {
        internal bool Owned => Team >= 0;
        internal bool Large => Rank is 'A' or 'S';

        // These clocks affect only the map. Only actual game events change ownership.
        internal long OwnedSince { get; init; }
        private long ActivatedAt { get; init; }
        private int PriorMs { get; init; }
        private int LifetimeMs { get; init; }
        internal float? ResourceHealth { get; init; }
        internal static float? Remaining(uint hp, uint maximum) =>
            hp > 0 && hp <= maximum ? (float)hp / maximum : null;
        private long HeldAt(long now) => Owned && OwnedSince > 0 ? Math.Max(0, now - OwnedSince) : 0;
        internal long OwnershipDurationMs => HeldAt(Environment.TickCount64);
        internal float? RingProgress => ProgressAt(Environment.TickCount64);
        internal float? ProgressAt(long now) => ResourceHealth ??
            (LifetimeMs > 0 ? Math.Min(1f, (PriorMs + HeldAt(now)) / (float)LifetimeMs) : null);

        // CN 888 and 1313: all three grades last 30s from actual capture.
        // The preview has its own clock. A late join can lack the capture edge.
        internal Site Contract(Site? previous, long now)
        {
            if (!Owned || previous is not { } old || old.Rank != Rank) return this;
            if (old.Team == Team) return old;
            return old.Owned ? this : this with { OwnedSince = now, LifetimeMs = 30_000 };
        }

        // CN 431: 40 three-second scoring intervals. On neutralization only
        // completed intervals persist. A new owner continues that balance.
        internal Site Seal(Site? previous, bool activation, long now)
        {
            if (activation)
            {
                if (previous is { Owned: false, LifetimeMs: 120_000, PriorMs: 0 } open && open.Rank == Rank)
                    return open;
                return this with { LifetimeMs = 120_000, ActivatedAt = now };
            }
            if (previous is not { } old || old.Rank != Rank) return this;
            if (old.Team == Team) return old;
            // The server counts whole seconds from 4429. An interval can
            // finish before 3000 ms elapse after a mid-second capture.
            var seconds = old.Owned && old.OwnedSince > 0 && now >= old.OwnedSince
                ? (now - old.ActivatedAt) / 1000 - (old.OwnedSince - old.ActivatedAt) / 1000 : 0;
            var banked = old.PriorMs + seconds / 3 * 3000;
            return this with
            {
                OwnedSince = Owned ? now : 0,
                ActivatedAt = old.ActivatedAt,
                LifetimeMs = old.LifetimeMs,
                PriorMs = (int)Math.Min(old.LifetimeMs, banked)
            };
        }

        // CN 0x1B Param3 has one six-bit group per pad, in LGB order.
        // The low three bits are transient pressure. Keep just the high
        // three, which persist after the capturer moves away. 2/3/4 map
        // to Maelstrom/Adder/Flames. A full capture supersedes this field.
        internal uint PadOwners { get; init; }
        internal int PadTeam(int index)
        {
            if (Pending || Team != -1 || (uint)index >= 5) return Team;
            var owner = (int)((PadOwners >> (index * 6 + 3)) & 7);
            return owner switch { 0 => -1, >= 2 and <= 4 => owner - 2, _ => -2 };
        }
    }

    private readonly Site?[] sites = new Site?[Positions.Length];
    private Site[]? snapshot = [];

    // Only a confirmed change in site or pad ownership updates an open site.
    // Never infer ownership from elapsed time, nearby players or contest pressure.
    internal bool Apply(uint director, uint update, uint p1, uint p2, uint p3, uint p4)
    {
        if (director != DirectorId) return false;
        if (update is 0x40000001 or 0x40000002) return Reset();
        if (update != SiteUpdate) return false;

        var index = (int)(p1 >> 28);
        if (index < 1 || index > Positions.Length || (p1 & 0x7FFFFF) != ((5432u + index) << 7))
            return false;

        // Replayed alongside LogMessage 11301 (preview), 11302 (open), 11303
        // (controlled) and 11304 (removed). p2 is milliseconds for a preview,
        // 3 for a neutral site, and the team only after control is confirmed.
        var state = (p1 >> 23) & 31;
        var phase = state & 7;
        var grade = state >> 3;
        Site? site = null;
        if (state != 29)
        {
            if (grade > 2 || !(phase switch
                {
                    2 => p2 <= 30000,
                    3 => p2 == 3,
                    4 => p2 <= 2,
                    _ => false
                }))
                return false;

            var padMask = grade switch { 0 => 0x38E38u, 1 => 0xE38E38u, _ => 0x38E38E38u };
            site = new(index, Positions[index - 1], phase == 4 ? (int)p2 : -1, phase == 2, "BAS"[(int)grade])
            {
                PadOwners = phase == 3 ? p3 & padMask : 0
            };
        }

        lock (sites)
        {
            if (site is { Owned: true } owned)
                site = owned.Contract(sites[index - 1], Environment.TickCount64);
            if (sites[index - 1] == site) return false;
            sites[index - 1] = site;
            snapshot = null;
            return true;
        }
    }

    // Lumina LogMessage 11301..4 use 1-based switch values. Only use this
    // path when the direct battlefield event source is unavailable.
    internal bool Message(uint id, uint p1, uint p2, uint p3)
    {
        if (id is < 11301 or > 11304) return false;
        var place = id switch { 11304 => p1, 11302 => p2, _ => p3 };
        if (place is < 5433 or > 5444) return false;
        var rank = id switch { 11303 => p2, 11304 => 1u, _ => p1 };
        if (rank is < 1 or > 3 || id == 11303 && p1 is < 1 or > 3 ||
            id == 11301 && p2 is 0 or > 30) return false;
        var state = id == 11304 ? 29u : (rank - 1) * 8 + (id - 11301) + 2;
        var word = ((place - 5432) << 28) | (state << 23) | (place << 7);
        var value = id switch { 11301 => p2 * 1000, 11302 => 3u, 11303 => p1 - 1, _ => 0u };
        return Apply(DirectorId, SiteUpdate, word, value, 0, 0);
    }

    // The returned array is read-only to callers. Publish a new one on changes so
    // that a reader never draws a mixture of two different director updates.
    internal Site[] Snapshot()
    {
        lock (sites)
            return snapshot ??= sites.OfType<Site>().ToArray();
    }

    internal void Clear() => Reset();

    private bool Reset()
    {
        lock (sites)
        {
            if (!sites.Any(s => s.HasValue)) return false;
            Array.Clear(sites);
            snapshot = [];
            return true;
        }
    }
}
