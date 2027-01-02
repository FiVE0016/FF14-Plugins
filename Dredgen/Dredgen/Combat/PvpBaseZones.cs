using System.Numerics;

namespace LocalToolkit;

// Horizontal projections of the CN planmap.lgb EventRanges. Radius is the
// cylinder radius or the half extent of an axis-aligned square. The zone
// does not predict current immunity, including its timed grace after exit.
internal readonly record struct PvpBaseZone(Vector2 Center, float Radius)
{
    internal bool Square { get; init; }
    internal bool Contains(Vector2 world)
    {
        var d = Vector2.Abs(world - Center);
        return Square ? MathF.Max(d.X, d.Y) <= Radius : d.LengthSquared() <= Radius * Radius;
    }
}

internal static class PvpBaseZones
{
    // 各范围按场景文件顺序存放，数组下标不代表本局阵营。
    private static readonly PvpBaseZone[] Worqor =
    [
        new(new(-250, -145), 13), new(new(250, -145), 13), new(new(0, 286), 13),
    ];

    private static readonly PvpBaseZone[] Onsal =
    [
        new(new(-260, -70), 18), new(new(190.997f, -191.028f), 18), new(new(69.993f, 260.975f), 16),
    ];

    private static readonly PvpBaseZone[] SealRock =
    [
        new(new(180.258f, 256.897f), 28.853f), new(new(48.953f, -249.154f), 15.546f),
        new(new(-315.541f, 133.524f), 31.180f),
    ];

    private static readonly PvpBaseZone[] Shatter =
    [
        new(new(-238.222f, -139.206f), 30.600f), new(new(.062f, 265.354f), 21),
        new(new(233.098f, -139.663f), 34),
    ];

    private static readonly PvpBaseZone[] Borderland =
    [
        new(new(.218f, -297.353f), 50), new(new(256.836f, 146.070f), 50),
        new(new(-257.378f, 149.339f), 50),
    ];

    private static readonly PvpBaseZone[] HiddenGorge =
    [
        new(new(210.011f, -10.059f), 9.5f), new(new(-209.978f, 9.974f), 9.5f),
    ];

    private static readonly PvpBaseZone[] Astragalos =
    [
        new(new(-280.498f, -4.060f), 10), new(new(286.395f, 51.399f), 10),
    ];

    // Both duty variants use the same EventRanges. Order follows the left
    // and right spawn slots of PvpCrystalCourse, not the player's team.
    private static PvpBaseZone[] Arena(Vector2 left, Vector2 right, bool square = false) =>
        [new(left, 7.5f) { Square = square }, new(right, 7.5f) { Square = square }];

    private static readonly PvpBaseZone[] Palaistra = Arena(new(-94, 10), new(94, -10));
    private static readonly PvpBaseZone[] Volcanic = Arena(new(-75, -20), new(75, -20));
    private static readonly PvpBaseZone[] CloudNine = Arena(new(-90, 90), new(90, -90));
    private static readonly PvpBaseZone[] Clockwork = Arena(new(-87, -30), new(87, 30), square: true);
    private static readonly PvpBaseZone[] RedSands = Arena(new(-117.5f, -50), new(117.5f, 50));
    private static readonly PvpBaseZone[] Bayside = Arena(new(0, 100), new(200, 100));
    private static readonly PvpBaseZone[] Library = Arena(new(11.5f, 117.5f), new(188.5f, 82.5f));

    internal static ReadOnlySpan<PvpBaseZone> For(uint territory) => territory switch
    {
        1313 => Worqor,
        888 => Onsal,
        431 => SealRock,
        554 => Shatter,
        376 or 1273 => Borderland,
        791 => HiddenGorge,
        729 => Astragalos,
        1032 or 1058 => Palaistra,
        1033 or 1059 => Volcanic,
        1034 or 1060 => CloudNine,
        1116 or 1117 => Clockwork,
        1138 or 1139 => RedSands,
        1293 or 1294 => Bayside,
        1357 or 1358 => Library,
        _ => [],
    };

    // 仅接受前线战场基地分支生成的两套徽章。玩家、据点和机动战设施一律保留。
    // 基地徽章在部分场地落在出生点而非触发范围正中心。
    internal static bool IsBaseIcon(uint territory, uint iconId, Vector2 world)
    {
        if (iconId is not (>= 60572 and <= 60574 or >= 60597 and <= 60599)) return false;
        return InBase(territory, world);
    }

    internal static bool InBase(uint territory, Vector2 world)
    {
        var zones = For(territory);
        if (zones.Length != 3) return false;
        foreach (ref readonly var zone in zones)
            if (zone.Contains(world)) return true;
        return false;
    }

    // 我方基地会额外生成 60549 六边形图层。只能在同一帧有对应的我方徽章时识别。
    // 位置按十六分之一米量化，容许 X/Z 各相差一个量化单位。
    internal static bool IsHomeZone(uint territory, uint iconId, Vector2 world, uint crestId, Vector2 crestWorld) =>
        iconId == 60549 && crestId is >= 60597 and <= 60599 &&
        Vector2.DistanceSquared(world, crestWorld) <= .1f * .1f &&
        IsBaseIcon(territory, crestId, crestWorld);
}
