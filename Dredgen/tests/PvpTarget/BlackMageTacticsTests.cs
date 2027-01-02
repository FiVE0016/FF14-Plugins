using System.Numerics;
using LocalToolkit;
using static LocalToolkit.PvpBlackMageTactics;
using B = LocalToolkit.PvpBlackMagePolicy;
using Rank = LocalToolkit.PvpTargetPolicy.Rank;

internal static class BlackMageTacticsTests
{
    internal static void Run(Action<bool, string> check)
    {
        Contact[] points =
        [
            new(Vector3.Zero, true, true), new(new(3, 0, 4), false, true),
            new(new(5.01f, 0, 0), true, false), new(new(0, 6, 0), true, true),
            new(new(float.NaN, 0, 0), true, false)
        ];
        check(Count(Vector3.Zero, points) == new Group(2, 1) && Best(points) == new Group(3, 2) &&
            Best([new(Vector3.Zero, true, false)]) == default, "5 米边界、楼层、无效坐标及射程外溅射");
        foreach (var id in new uint[] { 3180, 3039, 1301, 1302, 895, 394, 3119, 3054, 3673 })
            check(!Damageable([id], [], false), "受保护的敌人不计入群攻收益");
        check(!Damageable([], [], true) && Damageable([3119], [3120], false) &&
            Damageable([3248], [], false) && !Freezable([3248]) && !Freezable([3219]) && Freezable([]),
            "待防、结界和冻结免疫分开判断");
        foreach (var id in new uint[] { HighFire, HighIce, B.Flare, B.Freeze, B.FlareStar, B.FrostStar })
            check(HasSplash(id, false), "黑魔原生 5 米范围法术");
        check(!HasSplash(B.Fire, false) && HasSplash(B.Fire, true) && HasSplash(B.Paradox, true) &&
            HasSplash(B.Xenoglossy, true) && !HasSplash(B.Lethargy, true) && !HasSplash(B.Burst, true),
            "仅烈火环能触发的攻击魔法额外评估 5 米，磁暴为自身圆");
        var cluster = new Rank(45000, false, 18, 1, Cluster: new Group(4, 2).Rank(B.FrostStar));
        var single = new Rank(20000, false, 9, 2, Focus: 4);
        check(cluster.BetterThan(single, true) && !cluster.BetterThan(single with { Current = true }, true) &&
            !cluster.BetterThan(single with { Elixir = true }, true) && !cluster.BetterThan(single with { Lethal = true }, true) &&
            !(cluster with { Late = true }).BetterThan(single, true) && !(cluster with { CoverRisk = true }).BetterThan(single, true),
            "群攻能改变普通集火选择，保留手选、圣灵药、斩杀、落点风险与遮挡");
        check(new Group(4, 2).Rank(B.FrostStar) > new Group(4, 0).Rank(B.FrostStar) &&
            new Group(4, 2).Rank(B.FlareStar) == new Group(4, 0).Rank(B.FlareStar), "仅霜星考虑控制收益");
        var sight = new PvpMovingSight();
        sight.Sample(1000, 1, Vector3.Zero);
        sight.Sample(1000, 2, new(21, 0, 0));
        check(sight.OpeningGap(1100, 1, 2, Vector3.Zero, new(21.6f, 0, 0)) &&
            !sight.OpeningGap(1100, 1, 2, Vector3.Zero, new(20, 0, 0)) &&
            !sight.OpeningGap(1100, 1, 2, Vector3.Zero, new(26, 0, 0)) &&
            !sight.OpeningGap(1400, 1, 2, Vector3.Zero, new(21.6f, 0, 0)), "追击需持续远离，排除接近、瞬移及过期采样");

        var safe = new Danger(100, 8000, 1, 0, 0, 0, false, false, false);
        check(DrainPlan(safe) == Drain.Hold && DrainPlan(safe with { Charges = 2 }) == Drain.Spend &&
            DrainPlan(safe with { FocusTarget = true }) == Drain.Spend &&
            DrainPlan(safe with { Pending = 9, FocusTarget = true }) == Drain.Hold &&
            DrainPlan(safe with { Hp = 49 }) == Drain.Recover && DrainPlan(safe with { Hp = 50 }) == Drain.Hold &&
            DrainPlan(safe with { Hp = 40, Charges = 0 }) == Drain.Normal,
            "异言留末次、充能不溢出、集火与真实半血边界");
        check(DrainPlan(safe with { Hp = 64, Pending = 15 }) == Drain.Recover &&
            DrainPlan(safe with { Hp = 64, Pending = 15, Shield = 20 }) == Drain.Hold &&
            DrainPlan(safe with { Hp = 61, Pressured = true, RecentLoss = 12 }) == Drain.Recover &&
            DrainPlan(safe with { Hp = 89, Focused = true, Mp = 1000, FocusTarget = true }) == Drain.Hold,
            "异言考虑护盾、净损失、待同步和自身受压");
        check(PvpExecution.BlackMageHit(B.Xenoglossy, 49, [], 1313) == 3600 &&
            PvpExecution.BlackMageHit(B.Xenoglossy, 50, [], 1313) == 5400 &&
            PvpExecution.BlackMageHit(B.FrostStar, 90, [], 1313) == 9000 &&
            PvpExecution.Estimate(B.FrostStar, [], 1313) == 0, "只估计本次直击，不凭额外伤或预测体力虚报斩杀");

        var pack = new Group(4, 3);
        Choice Pick(bool moving = false, bool hurt = false, bool chase = false, bool star = false,
            bool resonance = false, bool hot = false, bool cold = false, bool urgent = false) =>
            Element(moving, hurt, chase, pack, star, resonance, hot, cold, urgent);
        check(Pick() == Choice.Standard && Pick(true) == Choice.Moving && Pick(hurt: true) == Choice.Pressure &&
            Pick(chase: true) == Choice.Chase && Pick(cold: true) == Choice.IceFinish && Pick(hot: true) == Choice.FireFinish &&
            Pick(star: true, resonance: true) == Choice.FreezeGroup &&
            Pick(star: true, resonance: true, urgent: true) == Choice.Standard, "火冰策略和临期星技");
        uint[] Sequence(uint[] statuses, Choice choice, bool setup = true)
        {
            Span<uint> route = stackalloc uint[4];
            var count = Limits(route, statuses, new(choice, Drain.Normal, pack, 0, 0, setup));
            return route[..count].ToArray();
        }
        check(Sequence([], Choice.Standard).SequenceEqual([B.Resonance]) &&
            Sequence([3222], Choice.Standard).SequenceEqual([B.Flare, B.Freeze]) &&
            Sequence([4317, 3222], Choice.Moving).SequenceEqual([B.Freeze, B.Flare]) &&
            Sequence([4317, 3382], Choice.Standard).SequenceEqual([B.FrostStar]) &&
            Sequence([4317, 3381], Choice.Moving).SequenceEqual([B.FlareStar]) &&
            Sequence([4317], Choice.Standard).Length == 0, "共鸣 6 层消耗后仍可用独立元素之星，不猜测变招");
        check(Sequence([4317, 3222, 3381], Choice.FreezeGroup).SequenceEqual([B.Freeze, B.FlareStar, B.Flare]) &&
            Sequence([4317, 3222, 3381], Choice.Pressure, false).SequenceEqual([B.FlareStar, B.Freeze, B.Flare]) &&
            Sequence([4317, 3222, 3382], Choice.Pressure).SequenceEqual([B.FrostStar, B.Freeze, B.Flare]),
            "已有霜星及时打出，群体冻结有条件准备，斩杀及将过期的星技优先");
        var window = new B.Window(false, false, false, false, 95, 2, 0, false);
        Span<uint> spells = stackalloc uint[8];
        var n = B.Order(spells, [3382], window with { Tactics = new(Choice.IceFinish, Drain.Spend, pack, 0, 0, false) },
            B.Fire, HighIce, B.IceWreath);
        check(n == 3 && spells[0] == HighIce && spells[1] == B.Fire && spells[2] == B.Xenoglossy,
            "停步时先兑现冰 III 群攻，仍有后备动作");
        n = B.Order(spells, [3381], window with { Tactics = new(Choice.Pressure, Drain.Recover, pack, 14, 3, false) },
            HighFire, B.Blizzard, B.FireWreath);
        check(n == 3 && spells[0] == B.Xenoglossy && spells[1] == B.Blizzard && spells[2] == HighFire,
            "受压提前自救，冰系瞬发优先，保留可用火系");
    }
}
