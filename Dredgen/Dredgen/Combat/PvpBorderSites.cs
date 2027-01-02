using System.Numerics;
using Site = LocalToolkit.PvpWorqorSites.Site;

namespace LocalToolkit;

// CN 1273 only. Map label anchors are offset from the actual rings. These are
// the nine LVD_gimmick_01 EventRange centers in l1p3/level/planmap.lgb.
internal sealed class PvpBorderSites
{
    private static readonly Vector2[] Positions =
    [
        new(0, -139.99f), new(128.99f, 74.47f), new(-126.65f, 73.12f),
        new(134.44f, -134.82f), new(184.44f, -48.22f),
        new(49.53f, 183.79f), new(-50.47f, 183.79f),
        new(-183.93f, -48.98f), new(-133.93f, -135.58f)
    ];

    // -2 means not observed yet (e.g. a mid-game join). Never grant a team
    // its namesake outpost until a capture has actually been announced.
    private readonly int[] owners = Enumerable.Repeat(-2, Positions.Length).ToArray();
    // Permanent outposts have no depletion period. Only show elapsed control.
    private readonly long[] ownedSince = new long[Positions.Length];
    private Site[]? snapshot;

    // Only exact CN game notices from the system channel, never player text.
    internal bool Notice(string text)
    {
        const string neutral = "恢复成了中立状态！";
        ReadOnlySpan<char> place;
        uint company = 0;
        if (text.EndsWith(neutral, StringComparison.Ordinal))
            place = text.AsSpan(0, text.Length - neutral.Length);
        else
        {
            if (text.Length <= 7 || text[^1] != '！' || !text.AsSpan(3, 3).SequenceEqual("占领了")) return false;
            company = text.AsSpan(0, 3) switch { "黑涡团" => 1u, "双蛇党" => 2u, "恒辉队" => 3u, _ => 0u };
            if (company == 0) return false;
            place = text.AsSpan(6, text.Length - 7);
        }
        uint key = place switch
        {
            "双蛇党前哨" => 1367, "恒辉队前哨" => 1368, "黑涡团前哨" => 1369,
            "亚拉戈市场遗迹北侧" => 2578, "亚拉戈市场遗迹南侧" => 2579,
            "亚拉戈太阳神殿东侧" => 2580, "亚拉戈太阳神殿西侧" => 2581,
            "亚拉戈庄园遗迹南侧" => 2582, "亚拉戈庄园遗迹北侧" => 2583, _ => 0
        };
        return company == 0 ? Message(4421, key, 0, 0) : Message(4420, company, key, 0);
    }

    internal bool Message(uint id, uint p1, uint p2, uint p3)
    {
        if (id != 4421 && (id != 4420 || p1 is < 1 or > 3)) return false;
        var key = id == 4421 ? p1 : p2;
        var slot = key switch
        {
            >= 1367 and <= 1369 => (int)key - 1367,
            >= 2578 and <= 2583 => (int)key - 2578 + 3,
            _ => -1
        };
        var team = id == 4421 ? -1 : (int)p1 - 1;
        if (slot < 0 || owners[slot] == team) return false;
        owners[slot] = team;
        ownedSince[slot] = team >= 0 ? Environment.TickCount64 : 0;
        snapshot = null;
        return true;
    }

    internal Site[] Snapshot() => snapshot ??= Positions.Select((p, i) =>
        new Site(i + 1, p, owners[i], false, ' ') { OwnedSince = ownedSince[i] }).ToArray();

    internal void Clear()
    {
        Array.Fill(owners, -2);
        Array.Clear(ownedSince);
        snapshot = null;
    }
}
