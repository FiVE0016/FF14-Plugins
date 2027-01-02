namespace LocalToolkit;

// This policy has no job, target, distance or attack-rotation dependency.
// Being in a PvP territory is not enough: the caller must have a live match or duel.
internal static class PvpSelfHeal
{
    internal enum Decision { Disabled, Healthy, Mana, Rest, Regular, Early, Urgent }
    internal const int CheckMs = 50;
    internal const int ReserveMs = 250;

    internal static Decision Decide(bool enabled, uint hp, uint max, uint mp, int threshold,
        bool combat, bool moving, bool early)
    {
        if (!enabled) return Decision.Disabled;
        if (hp == 0 || max == 0 || hp >= max ||
            !early && !PvpAbilityPolicy.Low(hp, max, Math.Clamp(threshold, 10, 90))) return Decision.Healthy;
        if (mp < 2000) return Decision.Mana;
        if (PvpAbilityPolicy.Low(hp, max, 50)) return Decision.Urgent;
        if (early) return Decision.Early;
        return combat || moving ? Decision.Regular : Decision.Rest;
    }

    internal static string? Blocked(bool weaponReady, bool casting, bool input, bool queued, bool locked, bool settled)
        => !weaponReady ? "收刀暂停" : casting ? "咏唱中" : input ? "输入保护" :
            queued ? "技能队列" : locked ? "动作锁" : !settled ? "等待回执" : null;

    // Reserve at most the last fraction of a real recast, never an assumed MP tick.
    internal static bool Reserve(bool urgent, long localMs, float recast)
        => urgent && localMs <= ReserveMs && float.IsFinite(recast) && recast >= 0 &&
            recast <= ReserveMs / 1000f && (recast > 0 || localMs > 0);

    internal static long Effect(byte type, ushort value, byte high, byte flags, bool self)
        => type == 4 && (self || (flags & 0x80) != 0)
            ? value + ((flags & 0x40) != 0 ? high << 16 : 0) : 0;
}
