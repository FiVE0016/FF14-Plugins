using LocalToolkit;
using Reason = LocalToolkit.PvpGuardRelief.Reason;

internal static class GuardReliefTests
{
    internal static void Run(Action<bool, string> check)
    {
        const uint enemy = 55;
        const long now = 10000;
        var watch = new PvpGuardWatch();
        watch.Observe(enemy, 31, now, false);
        uint[] combos =
        [
            42194, 29071, 29072, 29073, 29077, 29736, 41432, 41433, 29088, 41437,
            29103, 29104, 29469, 29492, 29495, 29499, 29504, 29506, 29531, 41454, 41455,
            29554, 41458, 39167, 39173, 39186, 29394, 41467, 29420, 41472,
            29423, 29424, 29425, 29426, 29427, 29470, 29668, 41484, 41485, 41495, 41508, 39216,
        ];
        uint[] core = [29505, 41448, 39168, 29393, 39205, 39206, 39207, 39208];
        uint[] bursts = [29084, 29097, 29128, 29130, 29226, 29230, 29404, 29409, 29412, 29415,
            29422, 29497, 29530, 29549, 29662, 29673, 39190, 41464, 41465, 41466, 41469,
            41480, 41481, 41498, 41964, 43252];
        foreach (var action in combos.Concat(core))
        {
            var expected = combos.Contains(action) ? Reason.Combo : Reason.Core;
            check(PvpGuardImpact.Reserve(action) &&
                watch.CheckWindow(enemy, now, 800, action, [], [], true, 19, 90, out var why) &&
                why == expected, $"自动限时变招和核心循环免等历史交防 {action}");
            check(!watch.CanSpend(enemy, now, 800, action, [], []) &&
                !watch.CheckWindow(enemy, now, 800, action, [], [], false, 19, 90, out _),
                $"手动与关闭选项保留旧交防检查 {action}");
            foreach (var effect in new uint[] { 3054, 3673, 3180, 1301, 1302, 3039, 3119, 1420 })
                check(!watch.CheckWindow(enemy, now, 800, action, [effect], [], true, 19, 90, out _),
                    $"候选免等交防仍须通过保护检查 {action}/{effect}");
        }
        foreach (var action in bursts)
            check(!watch.CheckWindow(enemy, now, 800, action, [], [], true, 19, 10, out _),
                $"独立爆发未获放宽 {action}");

        (uint Job, uint Action, uint Spent)[] recovery =
            [(19, 29062, 0), (32, 41438, 3039), (39, 29545, 2863), (41, 39166, 4094), (42, 39198, 0)];
        foreach (var (job, action, spent) in recovery)
        {
            check(watch.CheckWindow(enemy, now, 800, action, [], [], true, job, 40, out var why) &&
                why == Reason.Recovery &&
                !watch.CheckWindow(enemy, now, 800, action, [], [], true, job, 41, out _) &&
                !watch.CheckWindow(enemy, now, 800, action, [], [], true, job, 0, out _) &&
                !watch.CheckWindow(enemy, now, 800, action, [3054], [], true, job, 30, out _) &&
                !watch.CheckWindow(enemy, now, 800, action, [], [], false, job, 30, out _) &&
                (spent == 0 || !watch.CheckWindow(enemy, now, 800, action, [], [spent], true, job, 30, out _)),
                $"低血量回血攻击沿用职业和状态限制 {action}");
        }
        check(watch.Priority(enemy, now, 800) == 0 &&
            !watch.CheckWindow(enemy, now, 0, 42194, [], [], true, 19, 80, out _) &&
            watch.CheckWindow(enemy, now, 800, 42194, [3119], [3120], true, 19, 80, out _),
            "放宽不伪造交防历史，保留命中时间和贤者结界判定");
        watch.Used(enemy, now, 1);
        check(!watch.CheckWindow(enemy, now + 500, 800, 42194, [], [], true, 19, 80, out _) &&
            !watch.CheckWindow(enemy, now + 500, 800, 41438, [], [], true, 32, 30, out _),
            "防御动作已确认但状态尚未出现时连段与自救都不放行");
        watch.Observe(enemy, 31, now + 550, true);
        watch.Observe(enemy, 31, now + 1500, false);
        check(watch.CheckWindow(enemy, now + 1520, 800, 42194, [], [], true, 19, 80, out var opened) &&
            opened == Reason.None && watch.CanSpend(enemy, now + 1520, 800, 29415, [], []),
            "真实交防窗口优先，独立爆发继续可用且日志不误报放宽");
    }
}
