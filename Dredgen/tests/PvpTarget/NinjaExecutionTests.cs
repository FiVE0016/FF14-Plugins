using LocalToolkit;
using N = LocalToolkit.PvpNinjaExecution;
using Signal = LocalToolkit.PvpArrivalPolicy.Signal;

internal static class NinjaExecutionTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(N.InExecuteRange(27620, 55500) && !N.InExecuteRange(43620, 55500) &&
            !N.InExecuteRange(27750, 55500) && !N.InExecuteRange(0, 55500),
            "天诛提交前回满半血或已死亡时取消，保留半血以下的合法目标");
        check(N.Expiring(29516, .07f) && N.Expiring(29516, .22f) && N.Expiring(29516, 0) &&
            N.Expiring(29516, float.NaN) && !N.Expiring(29516, .25f) && !N.Expiring(29515, .07f) &&
            !N.Expiring(29505, 0), "追击 3222 仅剩约 70 毫秒，预留请求时间，不误卡首发或普通技能");
        check(N.SourceCombo(29415, 0x1B, 0x80, 0x72E7) && N.SourceCombo(29405, 0x1B, 0x80, 0x72DD) &&
            !N.SourceCombo(29415, 0x1B, 0, 0x72E7) && !N.SourceCombo(29415, 3, 0x80, 0x72E7) &&
            !N.SourceCombo(29405, 0x1B, 0x80, 0x72E7), "只接收与动作相符的来源方连击信息");

        const uint victim = 3;
        var n = new N();
        var shot = new Signal(501, 2, victim, 29415, 111, true, true);
        n.Observe(shot);
        n.Observe(shot with { At = 888 });
        var danger = n.Assess(1000, victim, 25120, 60000, 0, [], 1034, 0);
        check(danger is { Sniper: true, Strong: true, Late: true, Delay: 1500, Sources: 1, LastImpact: 851 },
            "3344 提交前 499 毫秒已有魔弹首包，重复首包不叠加或续期");
        check(!n.Assess(1000, victim, 25120, 60000, 0, [3054], 1034, 0).Late &&
            !n.Assess(1000, victim, 25120, 60000, 0, [1301], 1034, 0).Late &&
            !n.Assess(1000, victim, 25120, 60000, 30, [], 1034, 0).Strong &&
            !n.Assess(1000, victim, 25120, 60000, 0, [], 1313, 0).Strong &&
            !n.Assess(1000, victim, 30000, 60000, 0, [], 1034, 0).Late &&
            !n.Assess(1000, victim, 0, 60000, 0, [], 1034, 0).Late,
            "防御、无敌、盾量、大战场余量和严格半血门槛分别生效");
        check(!n.Assess(1000, 9, 1000, 60000, 0, [], 1034, 0).Late &&
            !n.Assess(500, victim, 1000, 60000, 0, [], 1034, 0).Late &&
            !n.Assess(2000, victim, 1000, 60000, 0, [], 1034, 0).Late &&
            !n.Assess(520, victim, 1000, 60000, 0, [], 1034, 1050).Late,
            "同目标且尚未超时，落地晚于本人的动作不参与");
        check(!n.Hold(1000, N.Opener, true, false, danger) && !n.Hold(1000, N.Opener, false, true, danger) &&
            !n.Hold(1000, N.Chain, false, false, danger) && n.Hold(1000, N.Opener, false, false, danger) &&
            !n.Hold(1020, N.Chain, false, false, danger) && !n.Hold(1020, 29505, false, false, danger) &&
            !n.Hold(1020, N.Opener, true, false, danger) && !n.Hold(1020, N.Opener, false, true, danger) &&
            n.Hold(1800, N.Opener, false, false, danger) && !n.Hold(1980, N.Opener, false, false, danger),
            "高危信号仅短暂观察同一目标的自动首发，连续检测不续期，保留手选、圣灵药和追击");
        n.Observe(new(1100, 2, victim, 29415, 112, true));
        check(n.Assess(1110, victim, 25120, 60000, 0, [], 1034, 0).Strong, "无关编号不能清除魔弹");
        n.Observe(new(1861, 2, victim, 29415, 0, true));
        check(!n.Assess(1870, victim, 25120, 60000, 0, [], 1034, 0).Late, "无序号目标效果回执立即移除待结算");
        check(n.Watching(1870, N.Opener) && !n.Watching(1870, N.Chain) && !n.Watching(1980, N.Opener) &&
            !n.Hold(1980, N.Opener, false, false, danger with { FirstAt = 1700 }),
            "效果与体力同步间继续优先比较其他候选，观察期新增信号也不延长本轮等待");

        var group = new N();
        group.Observe(new(476, 2, victim, 29405, 41, true, true));
        group.Observe(new(661, 9, victim, 29103, 2934, false));
        group.Observe(new(718, 5, victim, 29230, 281, false));
        group.Observe(new(892, 7, victim, 29248, 1356, true, true));
        group.Observe(new(913, 5, victim, 41499, 285, false));
        var overlap = group.Assess(1000, victim, 13263, 60000, 26, [], 1034, 0);
        check(overlap is { Sources: 4, Estimate: 39600, Strong: true, Late: true } &&
            !group.Assess(1000, victim, 13263, 60000, 26, [3054], 1034, 0).Strong,
            "3214 钻头、猛兽爪、涤罪之心与中重力分来源，同人多技能不重复累计");
        var chain = new N();
        chain.Observe(new(880, 7, victim, N.Chain, 324, false));
        var race = chain.Assess(1000, victim, 27000, 60000, 20, [], 1034, 0);
        check(race is { Late: true, Execution: true, Strong: false } &&
            !chain.Hold(1000, N.Opener, false, false, race), "单个天诛未得知判定时体力，只降低同级目标排序");

        var invalid = new N();
        invalid.Observe(shot with { Sequence = 0 });
        invalid.Observe(shot with { Source = victim });
        invalid.Observe(shot with { Source = 0 });
        invalid.Observe(shot with { Action = 29711 });
        invalid.Observe(shot with { SourceComboOnly = false });
        check(!invalid.Assess(1000, victim, 1000, 60000, 0, [], 1034, 0).Late,
            "缺少序号、来源无效、已确认目标效果或非攻击不计为待结算");
        var normal = new PvpArrivalPolicy();
        normal.Observe(shot);
        normal.Observe(new(501, 9, victim, 29405, 123, false));
        check(!normal.AtRisk(1000, victim, 10000, 60000, 0, 1500, out var sources, out _) && sources == 1,
            "来源方连击信息仅供忍者专用预测，普通技能仍按原口径处理");
    }
}
