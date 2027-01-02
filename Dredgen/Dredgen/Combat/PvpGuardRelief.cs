namespace LocalToolkit;

// The original burst rule remains in force for direct player presses and for
// independent spenders. Classify the resolved action, never its base button.
internal static class PvpGuardRelief
{
    internal enum Reason { None, Combo, Core, Recovery, ElementalStar }

    internal static bool IsStar(uint action) =>
        action is PvpBlackMagePolicy.FlareStar or PvpBlackMagePolicy.FrostStar;

    // The gauge was spent on Soul Resonance. Its stacks and Elemental Star
    // expire independently, so verify the latter and the actual element.
    internal static bool MatchesStar(uint action, uint job, ReadOnlySpan<uint> self)
    {
        if (job != PvpBlackMagePolicy.Job || !IsStar(action) || !self.Contains(4317u)) return false;
        var fire = self.Contains(3212u) || self.Contains(3213u) || self.Contains(3381u);
        var ice = self.Contains(3214u) || self.Contains(3215u) || self.Contains(3382u);
        return fire != ice && (action == PvpBlackMagePolicy.FlareStar ? fire : ice);
    }

    internal static Reason Classify(uint action, uint job, int hp, ReadOnlySpan<uint> self)
    {
        if (PvpRecoveryPolicy.RecoveryAction(PvpRecoveryPolicy.RecoveryButton(job, hp, self), action))
            return Reason.Recovery;

        return action switch
        {
            // Locked or timed stages. Starting a new burst and cashing out a
            // previously started one must not require two separate openings.
            42194 or 29071 or 29072 or 29073 => Reason.Combo, // 悔罪、列阵后三剑
            29077 or 29736 or 41432 or 41433 => Reason.Combo, // 战士四项预备
            29088 or 41437 => Reason.Combo,                   // 暗血、掠影的蔑视
            29103 or 29104 or 29469 => Reason.Combo,          // 烈牙后两段、终结击
            29492 or 29495 or 29499 => Reason.Combo,          // 死者之岸、天龙点睛、天穹破碎
            29504 or 29506 => Reason.Combo,                   // 三印自在
            29531 or 41454 or 41455 => Reason.Combo,          // 回返斩浪、天道两段
            29554 or 41458 => Reason.Combo,                   // 团契、完人
            39167 or 39173 or 39186 => Reason.Combo,          // 血宴第二段、祖灵大蛇牙、蛇鳞击
            29394 or 41467 => Reason.Combo,                   // 爆破箭、英雄的返场余音
            29420 or 41472 or >= 29423 and <= 29427 or 29470 => Reason.Combo, // 剑舞、拂晓舞、刃舞·终
            29668 or 41484 or 41485 => Reason.Combo,          // 深红强袭、召唤附体追击
            41495 or 41508 or 39216 => Reason.Combo,          // 光芒四射、神谕、天星棱光

            // Repeatable ranged fillers, the party song that starts the arrow
            // chain, and the four motifs which unlock the next sketch.
            29505 or 41448 or 39168 or 29393 or >= 39205 and <= 39208 => Reason.Core,
            _ => Reason.None,
        };
    }
}
