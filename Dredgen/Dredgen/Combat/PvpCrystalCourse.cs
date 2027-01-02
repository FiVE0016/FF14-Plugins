using System.Numerics;

namespace LocalToolkit;

// Ordered by signed progress (director 0x16). Checkpoints are at +/-500,
// the two goals at +/-1000. CN 60 replays, 7 layouts. The unsampled end
// of the positive Red Sands branch is mirrored about the start.
internal sealed record PvpCrystalCourse(uint Director, Vector2 LeftSpawn, Vector2 RightSpawn, Vector2[] Points)
{
    internal const float Radius = 5;
    internal const uint Base = 14470, Name = 11350;
    internal enum Side : byte { Empty, Friendly, Hostile, Contested }
    internal readonly record struct Sample(Vector2 Center, Side State);
    internal static PvpCrystalCourse? Find(uint zone) => zone switch
    {
        1032 or 1058 => Courses[0], 1033 or 1059 => Courses[1], 1034 or 1060 => Courses[2],
        1116 or 1117 => Courses[3], 1138 or 1139 => Courses[4], 1293 or 1294 => Courses[5],
        1357 or 1358 => Courses[6], _ => null
    };
    private static readonly PvpCrystalCourse[] Courses =
    [
        new(0x80039C5B, new(-94,10), new(94,-10), [new(-50,-10), new(-30,-10), new(-30,30),
            new(-10,30), new(-10,0), new(0,0), new(10,0), new(10,-30), new(30,-30), new(30,10), new(50,10)]),
        new(0x80039C5C, new(-75,-20), new(75,-20), [new(-60,25), new(-45,25), new(-45,-5),
            new(-30,-5), new(-15,-5), new(-15,-35), new(0,-35), new(15,-35), new(15,-5), new(30,-5),
            new(45,-5), new(45,25), new(60,25)]),
        new(0x80039C5D, new(-90,90), new(90,-90), [new(-90,30), new(-60,30), new(-60,0),
            new(0,0), new(60,0), new(60,-30), new(90,-30)]),
        new(0x80039C64, new(-87,-30), new(87,30), [new(-60,0), new(-60,30), new(-30,30),
            new(0,30), new(0,0), new(0,-30), new(30,-30), new(60,-30), new(60,0)]),
        new(0x80039C67, new(-117.5f,-50), new(117.5f,50), [new(-60,-60), new(-60,-20), new(-40,-20),
            new(-40,0), new(0,0), new(40,0), new(40,20), new(60,20), new(60,60)]),
        new(0x80039C6A, new(0,100), new(200,100), [new(50,70), new(50,50), new(90,50), new(90,100),
            new(100,100), new(110,100), new(110,150), new(150,150), new(150,130)]),
        new(0x80039C6D, new(11.5f,117.5f), new(188.5f,82.5f), [new(40,160), new(100,160),
            new(100,100), new(100,40), new(160,40)])
    ];

    internal static bool KnownDirector(uint id) => id is 0x80039C5B or 0x80039C5C or 0x80039C5D or
        0x80039C64 or 0x80039C67 or 0x80039C6A or 0x80039C6D;

    internal bool Checkpoint(int index)
    {
        var step = Director switch { 0x80039C5B => 3, 0x80039C5C => 3, 0x80039C5D or 0x80039C6D => 1, _ => 2 };
        return Math.Abs(index - Points.Length / 2) == step;
    }

    // Never assign sides from a mid-match player position.
    internal int Spawn(Vector2 p) => Vector2.DistanceSquared(p, LeftSpawn) <= 64 ? 1 :
        Vector2.DistanceSquared(p, RightSpawn) <= 64 ? 2 : 0;

    internal static bool Inside(Vector2 p, Vector2 crystal) => Vector2.DistanceSquared(p, crystal) <= Radius * Radius;

    internal static Side Occupancy(int signal, int home, bool friend, bool enemy)
    {
        if (signal == 3) return Side.Contested;
        if (signal == 0) return Side.Empty;
        if (signal is 1 or 2 && home is 1 or 2) return signal == home ? Side.Friendly : Side.Hostile;
        return friend ? enemy ? Side.Contested : Side.Friendly : enemy ? Side.Hostile : Side.Empty;
    }
}
