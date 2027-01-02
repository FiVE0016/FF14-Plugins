namespace LocalToolkit;

internal enum EvadeKind { Friendly, Enemy, Backstep, Forward, Backward, Ground }

// Range is targeting range, except for untargeted facing actions where it is
// travel distance. The length of a target-relative backstep comes from CliffDash.
// MaxCharges includes traits at level cap. Use ChargesAt after level sync.
internal readonly record struct EvadeSkill(uint Id, EvadeKind Kind, byte Level, byte Range, byte MaxCharges);

internal static class EvadeJobs
{
    // CN Action, ActionTransient, Trait and TraitTransient. An empty list is an
    // explicitly supported Sprint-only job. Never spend a spell, weaponskill,
    // pack-damaging leap or party cooldown to move. Enemy/Backstep entries
    // require the current engaged enemy, including dashes that add enmity.
    private static readonly Dictionary<uint, EvadeSkill[]> Jobs = new()
    {
        [19] = [new(16461, EvadeKind.Enemy, 66, 20, 2)], // 骑士·调停
        [20] = [new(25762, EvadeKind.Friendly, 35, 20, 3), // 武僧·轻身步法
                new(25762, EvadeKind.Enemy, 35, 20, 3)],
        [21] = [new(7386, EvadeKind.Enemy, 62, 20, 3)], // 战士·猛攻，不用蛮荒崩裂
        [22] = [new(94, EvadeKind.Backward, 35, 15, 1), // 龙骑士·回避跳跃、龙翼滑翔
                new(36951, EvadeKind.Enemy, 45, 20, 2)],
        [23] = [new(112, EvadeKind.Backstep, 15, 15, 1)], // 吟游诗人·后跃射击，实际后跳 10 米
        [24] = [new(37008, EvadeKind.Forward, 40, 15, 1)], // 白魔法师·以太变移
        [25] = [new(155, EvadeKind.Friendly, 50, 25, 1)], // 黑魔法师·以太步，不猜魔纹中心
        [27] = [], // 召唤师·深红旋风占用公共冷却，要求特定召唤阶段，且有范围伤害
        [28] = [], // 学者·疾风怒涛之计是团队减伤，营救移动的是队友
        [30] = [new(2262, EvadeKind.Ground, 40, 20, 2)], // 忍者·缩地，不用月影雷兽爪
        [31] = [], // 机工士·速行在战斗中无效
        [32] = [new(36926, EvadeKind.Enemy, 54, 20, 2)], // 暗黑骑士·暗影步
        [33] = [], // 占星术士·光速不改变位置，不使用营救
        [34] = [new(7493, EvadeKind.Backstep, 56, 5, 1), // 武士·夜天、晓天，各需 10 剑气
                new(7492, EvadeKind.Enemy, 54, 20, 1)],
        [35] = [new(7515, EvadeKind.Backstep, 40, 5, 2), // 赤魔法师·移转、短兵相接
                new(7506, EvadeKind.Enemy, 6, 25, 2)],
        [37] = [new(36934, EvadeKind.Enemy, 56, 20, 2)], // 绝枪战士·弹道
        [38] = [new(16010, EvadeKind.Forward, 50, 10, 3)], // 舞者·前冲步
        [39] = [new(24401, EvadeKind.Forward, 20, 15, 1), // 钐镰客·地狱入境、地狱出境
                new(24402, EvadeKind.Backward, 20, 15, 1)], // 变为回退后不可沿用原落点
        [40] = [new(24295, EvadeKind.Friendly, 40, 25, 1), // 贤者·神翼
                new(24295, EvadeKind.Enemy, 40, 25, 1)],
        [41] = [new(34646, EvadeKind.Friendly, 40, 20, 3), // 蝰蛇剑士·蛇行
                new(34646, EvadeKind.Enemy, 40, 20, 3)],
        [42] = [new(34684, EvadeKind.Forward, 20, 15, 1)], // 绘灵法师·速涂
    };

    internal static bool Supported(uint job) => Jobs.ContainsKey(job);

    internal static ReadOnlySpan<EvadeSkill> For(uint job) => Jobs.GetValueOrDefault(job);

    private static readonly Dictionary<uint, EvadeSkill> ByAction = IndexActions();

    private static Dictionary<uint, EvadeSkill> IndexActions()
    {
        var actions = new Dictionary<uint, EvadeSkill>();
        foreach (var list in Jobs.Values)
            foreach (var skill in list) actions.TryAdd(skill.Id, skill);
        return actions;
    }

    // CN trait IDs 254, 256, 279, 421, 431, 529, 580. The game status check
    // remains authoritative for actual availability and unlocks.
    internal static int ChargesAt(uint action, int level)
    {
        if (action == 16527) action = 7515; // 交剑 shares 移转's cooldown, never a dash candidate.
        if (!ByAction.TryGetValue(action, out var skill) || level < skill.Level) return 0;
        return action switch
        {
            16010 when level < 68 => 1,
            16010 when level < 78 => 2,
            2262 when level < 74 => 1,
            7386 when level < 88 => 2,
            25762 or 34646 when level < 84 => 2,
            36951 when level < 84 => 1,
            _ => skill.MaxCharges,
        };
    }

    // The reserve only governs routine automatic spending. A manual action or
    // an emergency is allowed to consume the last charge.
    internal static bool CanSpend(int current, int maximum, bool reserve) =>
        maximum > 0 && current > 0 && current <= maximum && (!reserve || maximum == 1 || current > 1);
}
