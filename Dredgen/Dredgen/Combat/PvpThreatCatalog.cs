namespace LocalToolkit;

// CN PvP Action / ActionTransient and Status. A key is one observed, non-charge
// job action, never an LB recast (the latter is not a gauge recharge time).
internal static class PvpThreatCatalog
{
    internal const int GuardSeconds = 30, PurifySeconds = 4;
    internal readonly record struct Key(uint Action, string Name, int Seconds);
    internal readonly record struct Threat(string Name, int Rank);

    internal static Key Skill(uint job) => job switch
    {
        19 => new(29066, "卫护", 30),
        20 => new(41509, "绝空拳", 16),
        21 => new(29084, "蛮荒崩裂", 20),
        22 => new(29491, "武神枪", 20),
        23 => new(29395, "夜曲", 20),
        24 => new(29228, "自然奇迹", 24),
        25 => new(29657, "磁暴", 20),
        27 => new(29671, "山崩", 20),
        28 => new(29716, "连环计", 20),
        30 => new(41451, "介毒", 24),
        31 => new(29409, "野火", 24),
        32 => new(29094, "腐秽大地", 28),
        33 => new(29253, "大宇宙", 30),
        34 => new(29533, "地天", 24),
        35 => new(41494, "鼓励", 24),
        37 => new(41443, "刚玉之心", 20),
        38 => new(29422, "刃舞", 20),
        39 => new(29549, "斩首令", 24),
        40 => new(29259, "发炎Ⅲ", 15),
        // 飞蛇之魂 resets 蛇鳞术 and its own timer shortens on kills/assists.
        41 => new(39166, "血宴灵蛇", 10),
        42 => new(39210, "速涂", 15),
        _ => default,
    };

    // Fast prefilter in the effect callback. Match the source's job again in Skill.
    internal static bool IsKey(uint action) => action is
        29066 or 41509 or 29084 or 29491 or 29395 or 29228 or 29657 or
        29671 or 29716 or 41451 or 29409 or 29094 or 29253 or 29533 or
        41494 or 41443 or 29422 or 29549 or 29259 or 39166 or 39210;

    // 1 = notable offensive window, 2 = strong active burst or finisher.
    // Match effects on the enemy actor, not debuffs on the victim, party-wide
    // buffs, or the historical use of a limit break. A ready effect is lost
    // as soon as its actual status disappears.
    internal static Threat Burst(uint job, uint status) => status switch
    {
        3250 when job == 19 => new("信念之剑", 1),
        3170 when job == 20 => new("红莲神髓", 1),
        1303 when job == 21 => new("原初解放", 2),
        3177 when job == 22 => new("红莲龙血", 2),
        3180 when job == 22 => new("冲天", 2),
        3144 when job == 23 => new("幻想曲", 1),
        4312 when job == 23 => new("返场余音", 1),
        4326 when job == 24 => new("闪飒", 1),
        3222 when job == 25 => new("灵魂共鸣", 2),
        4317 when job == 25 => new("元素之星", 1),
        3228 when job == 27 => new("龙神附体", 2),
        3229 when job == 27 => new("不死鸟", 1),
        4327 when job == 28 => new("炽天附体", 1),
        3192 when job == 30 => new("天诛预备", 2),
        2010 when job == 30 => new("分身", 1),
        2018 when job == 31 => new("野火", 2),
        3149 when job == 31 => new("过热", 1),
        3033 when job == 32 => new("暗血", 2),
        4290 when job == 32 => new("掠影蔑视", 2),
        4332 when job == 33 => new("神谕", 2),
        3203 when job == 34 => new("雪月花", 1),
        4321 when job == 35 => new("荆棘环绕", 1),
        4322 when job == 35 => new("光芒四射", 1),
        3052 when job == 37 => new("连续剑", 2),
        3162 when job == 38 => new("刃舞", 2),
        2863 when job == 39 => new("夜游魂", 2),
        4309 when job == 39 => new("完人预备", 2),
        3115 when job == 40 => new("蛇刺", 1),
        4094 when job == 41 => new("祖灵降临", 2),
        4118 when job == 42 => new("天星棱光", 2),
        _ => default,
    };

    // Only live cast bars. An instant attack already seen in the effect feed
    // cannot prove another shot is about to follow.
    internal static Threat Cast(uint job, uint action) => action switch
    {
        41480 when job == 25 => new("耀星", 2),
        29651 when job == 25 => new("核爆", 2),
        41473 when job == 25 => new("高烈炎", 1),
        29669 when job == 27 => new("螺旋气流", 1),
        29530 when job == 34 => new("奥义斩浪", 1),
        41454 when job == 34 => new("雪月花", 2),
        29554 when job == 39 => new("团契", 2),
        29260 when job == 40 => new("魂灵风息", 1),
        43252 when job is 25 or 27 or 35 or 42 => new("彗星", 2),
        _ => default,
    };
}
