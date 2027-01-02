namespace LocalToolkit;

internal static class CombatRangePolicy
{
    internal readonly record struct Strike(uint Id, float Reach)
    {
        internal bool Known => Id > 8 && Reach is > 0 and <= 30;
        internal float Inside => Known ? Reach - Math.Min(Reach * .12f, .5f) : 0;
    }

    // Low-level single-target weaponskills/spells from the CN Action sheet. These
    // are range probes only. Do not call a combo hook or use them as positionals.
    internal static uint Primary(uint job) => job switch
    {
        1 or 19 => 9, 3 or 21 => 31, 32 => 3617, 37 => 16137,
        6 or 24 => 119, 28 => 163, 33 => 3596, 40 => 24283,
        2 or 20 => 53, 4 or 22 => 75, 29 or 30 => 2240, 34 => 7477, 39 => 24373, 41 => 34606,
        5 or 23 => 97, 31 => 2866, 38 => 15989,
        7 or 25 => 142, 26 or 27 => 163, 35 => 7503, 42 => 34650, _ => 0
    };

    internal static bool MayResume(bool duty, bool rotation, bool liveStrike, bool enmity,
        bool confirmed, long age) => duty && rotation &&
        (liveStrike || enmity || (confirmed && age is >= 0 and <= 8000));

    // A ranged fallback is evidence of an attack, not the preferred distance.
    // Use the observed base button, or an actual job action only for a known
    // fallback. Ordinary ranged burst, magic phases and gap closers are distinct.
    internal static uint ReturnAction(uint job, uint filler) => (job, filler) switch
    {
        (1 or 19, 24) => 9, (3 or 21, 46) => 31, (32, 3624) => 3617, (37, 16143) => 16137,
        (4 or 22, 90) => 75, (29 or 30, 2247) => 2240, (34, 7486) => 7477,
        (39, 24386) => 24373, (41, 34632) => 34606, _ => 0
    };

    internal static Strike Choose(uint job, Strike button, Strike resolved, Strike recovery)
    {
        if (resolved.Known && ReturnAction(job, resolved.Id) == 0) return resolved;
        if (button.Known && ReturnAction(job, button.Id) == 0 &&
            (!recovery.Known || button.Reach <= recovery.Reach)) return button;
        return recovery.Known ? recovery : default;
    }

    // CN ActionTransient, 22 positional actions. Use action ID, as several
    // actions have upgraded versions with separate IDs.
    internal static MeleeSide? Side(uint action) => action switch
    {
        56 or 3554 or 3563 or 7482 or 24382 or 34610 or 34611 or 34621 or 36947 or 36970 => MeleeSide.Flank,
        66 or 88 or 2255 or 2258 or 3556 or 7481 or 24383 or 25772 or
            34612 or 34613 or 34622 or 36971 => MeleeSide.Rear,
        _ => null
    };

    internal static bool CanPrepare(Strike next, MeleeHint hint)
    {
        if (!next.Known || Side(hint.Action) != hint.Side) return false;
        if (hint.Lead == 1) return next.Id == hint.Action;
        // Never abandon a current positional or a ranged phase to pre-position.
        return hint.Lead is 2 or 3 && Side(next.Id) == null && next.Reach <= 3;
    }

    // A selected player can remain selected while a targeted attack lands on
    // an enemy. Only actual, recent damage authorizes this walking exception.
    internal static bool CanTrackThroughAlly(ulong hard, ulong locked, ulong proposal,
        CombatRangeEvidence.Sample hit, long now) =>
        hard is > 0 and < uint.MaxValue and not 0xE0000000 && hit.Target != hard &&
        hit.Confirmed && now - hit.At is >= 0 and <= 3500 &&
        Matches(hit.Target, proposal, locked == hard ? 0 : locked);

    internal static bool PreferMelee(uint job, Strike next, float gap, uint native) =>
        MeleeHint.EnabledJob(job, 0x3f) && next.Known && next.Reach <= 3 && float.IsFinite(gap) &&
        (native == 0 ? gap <= next.Reach + .5f : Approach(next, gap, native));

    internal static bool Matches(ulong attack, ulong hard, ulong locked) =>
        attack is > 0 and < uint.MaxValue and not 0xE0000000 &&
        (hard is 0 or 0xE0000000 || hard == attack) && (locked == 0 || locked == attack);

    // Facing, bad targets and blocked sight are not range failures. Native
    // success wins over geometric estimates (large bosses, inclines).
    internal static bool Approach(Strike skill, float gap, uint native) =>
        skill.Known && gap is > 0 and <= 30 && native is 565 or 566 && gap > skill.Reach;
}
