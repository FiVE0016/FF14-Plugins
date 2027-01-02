using System.Numerics;
using Contact = LocalToolkit.PvpAwareness.Contact;
using Probe = LocalToolkit.PvpFrontlineProbe;
using static LocalToolkit.PvpBattlefield;

namespace LocalToolkit;

internal static unsafe partial class Program
{
    private static void CheckMovingDots()
    {
        static PvpFieldMarker Dot(float x, uint icon = 60358, uint second = 0) =>
            new(new(x, 7), icon, second, 0, PvpRadarTeam.Unknown, 0, false) { Published = true };
        static PvpFieldMarker Member(uint id, float x) =>
            new(new(x, 7), 0, 0, 0, PvpRadarTeam.Unknown, id, false) { Person = true };
        var dots = new PvpMapDots();
        // Different positions in the two source lists during one slow map update.
        dots.Begin(1313, 1, 1000, Vector3.Zero, [new(2, 10, 7), new(3, 20, 7, true)]);
        dots.Move(1050, new(10, 0, 5), [new(2, .475f, 2), new(3, 10.5f, 2, true)]);
        dots.Begin(1313, 1, 1150, Vector3.Zero, [new(2, 12, 7), new(3, 22, 7, true)]);
        var rows = Merge([], [], [], [Dot(10), Dot(20.5f, 60360)], [Dot(10.4375f), Dot(20, 60359)],
            out _, dots);
        Check(rows.Length == 0 && dots.Suppressed == 4, "新旧大小图圆点只引用已实测的绝对位置，移动中不跟画旧点");
        rows = Merge([], [], [], [Dot(10), Dot(10), Dot(21, 60360), Dot(20.5f), Dot(10, 60474),
            Dot(20, 60360, 60931)], [], out _, dots);
        Check(rows.Length == 5 && rows.Contains(Dot(10)) && rows.Contains(Dot(21, 60360)) &&
            rows.Contains(Dot(20.5f)) && rows.Contains(Dot(10, 60474)) && rows.Contains(Dot(20, 60931)),
            "不能吞同位第二人、未采样的中途点、不同方人员点、主副标记");
        rows = Merge([], [], [], [Dot(12.125f), Dot(12) with { Radius = 3 }, Member(4, 12)],
            [], out _, dots);
        Check(rows.Length == 3, "相差两格的另一人、范围事件以及独立身份不能合并");
        rows = Merge([], [], [], [Dot(10), Dot(12)], [Dot(20, 60474, 60360)], out _, dots);
        Check(rows.Length == 2 && rows.Contains(Dot(10)) && rows.Contains(Dot(20, 60474)),
            "优先核销当前坐标，保留尾部独立人员和副圆点前的主事件");
        dots.SourcePosition(2, new(-19, 7));
        rows = Merge([], [], [Member(4, -28)], [Dot(-19, 60421), Dot(-28)], [Dot(-28)], out _, dots);
        Check(rows is [{ Person: true, EntityId: 4 }], "组队位置与对象不同步，仍保留独立远处成员");
        dots.Begin(1313, 1, 1300, Vector3.Zero, [new(2, 25, 7), new(3, 32, 7, true)]);
        rows = Merge([], [], [Member(4, -29)], [Dot(-28), Dot(19)], [], out _, dots);
        Check(rows.Length == 2 && rows.Contains(Dot(19)), "远处人员更新后保留一个新点，未知人员仍显示");
        rows = Merge([new(new(20, 7), 60360, 3)], [new(3, 3, 0)], [],
            [Dot(20, 60360), Dot(20, 60360)], [], out _, dots);
        Check(rows.Length == 2 && rows[0] is { FromSlot: true, EntityId: 3 } && rows.Contains(Dot(20, 60360)),
            "优先保留槽位精确匹配，每张图不能用同一角色再抵销第二人");
        var slots = Enumerable.Range(1, 48).Select(i => new Probe.Marker(new(20, 7), 60360, (ulong)i)).ToArray();
        var extra = Enumerable.Repeat(Dot(20, 60360), 49).ToArray();
        rows = Merge(slots, [new(3, 3, 0)], [], extra, extra, out var stats, dots);
        Check(rows.Length == 49 && stats.Slots == 48 && rows.Count(r => r.FromSlot) == 48,
            "48 槽及原图额外同位第 49 人都保留");
        Merge([new(new(77, 7), 60360, 3)], [new(3, 3, 0)], [], [], [], out _, dots);
        dots.Begin(1313, 1, 1320, Vector3.Zero, [new(2, 25, 7), new(3, 32, 7, true)]);
        rows = Merge([new(new(79, 7), 60360, 3)], [new(3, 3, 0)], [],
            [Dot(77, 60360)], [], out _, dots);
        Check(rows is [{ FromSlot: true, EntityId: 3, World.X: 79 }],
            "前线槽位和角色不同时刷新时保留当前槽位，消除上次已核实的旧坐标");
        dots.Begin(1313, 1, 1350, Vector3.Zero, [new(2, 25, 7)]);
        rows = Merge([], [], [], [Dot(10), Dot(20, 60360), Dot(-28)], [], out _, dots);
        Check(rows.Length == 3, "超过 350 毫秒或已离开实时列表的成员不再覆盖任何点");
        dots.Begin(1313, 1, 1400, Vector3.Zero, [new(2, 25, 7, true)]);
        rows = Merge([], [], [], [Dot(25), Dot(25, 60360)], [], out _, dots);
        Check(rows is [{ IconId: 60358 }], "切换敌我时不混淆图层");
        dots.Begin(888, 1, 1450, Vector3.Zero, [new(2, 26, 7, true)]);
        Check(Merge([], [], [], [Dot(25, 60360)], [], out _, dots).Length == 1, "区域切换清除之前采样");
        dots.Begin(888, 8, 1500, Vector3.Zero, [new(2, 27, 7, true)]);
        Check(Merge([], [], [], [Dot(26, 60360)], [], out _, dots).Length == 1, "角色切换清除之前采样");
        dots.Begin(888, 8, 1650, Vector3.Zero, [new(2, 27, 7, true, 0)]);
        Check(Merge([], [], [], [Dot(27, 60360)], [], out _, dots).Length == 1, "已死亡且没有显示实心标记时保留原图点");
        var crowd = Enumerable.Range(1, 23).Select(i => new Contact((uint)i + 1, 0, 7)).ToArray();
        dots.Begin(1313, 1, 2000, Vector3.Zero, crowd);
        var icons = Enumerable.Repeat(Dot(0, 60421), 23).ToArray();
        rows = Merge([], [], [], icons, icons, out _, dots);
        Check(rows.Length == 0 && dots.Suppressed == 46, "23 名同位队友的大小图各 23 枚多余圆点均不重绘");
    }
}
