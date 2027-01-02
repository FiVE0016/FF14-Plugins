namespace LocalToolkit;

// PvP gathering objectives are a separate last-resort target set. They never
// enter player ranking, Guard tracking, focus counts, LB selection or radar.
internal static class PvpResourcePolicy
{
    internal static bool Zone(uint zone) => zone is 1273 or 554;

    internal static bool Objective(uint zone, uint baseId, uint nameId, uint owner, uint maximumHp) =>
        owner is 0 or 0xE0000000 && maximumHp > 100 && (zone, baseId) switch
        {
            // CN ACT also shows 100 HP controller objects sharing a display name.
            (1273, 3096) => nameId == 2884,  // 截击系统
            (1273, 3097) => nameId == 2885,  // 截击无人机
            (1273, 18365) => nameId == 13776, // 截击无人机α
            // Territory 554, Level type 9: four A and eighteen B stones.
            (554, 5607) => nameId is >= 4822 and <= 4825,
            (554, 5608) => nameId is >= 4826 and <= 4837 or >= 4840 and <= 4845,
            _ => false,
        };

    internal static bool AcceptsSelection(ulong visible, ulong player, ulong objective) =>
        objective is not (0 or 0xE0000000) && (visible is 0 or 0xE0000000 || visible == player || visible == objective);

    // The nearby-player test chooses a ceiling, not a target. A new contact
    // can downgrade an existing plan but never promote it mid-submission.
    internal static bool Allowed(uint job, uint id, bool clearAtScan, bool clearAtSend) =>
        id is > 0 and < PvpTargetPolicy.SingleTarget && !PvpAllLimits.IsLimit(id) &&
        !PvpAllLimits.IsLimit(PvpFullRotation.Parent(id)) && !PvpDisplacementCatalog.Get(id).IsMovement &&
        !PvpFullRotation.Retreat(id) && (clearAtScan && clearAtSend || Routine(job, id));

    // Only offensive preparations with a real follow-up in reach. Keep
    // shields, party support, escape buttons and unrelated self actions out.
    internal static int SetupRange(uint id) => id switch
    {
        29507 or 29511 => 20, // Ninja
        29536 => 5,           // Samurai
        39189 => 20,          // Viper
        29258 or 29414 or 41494 or 41476 or 41478 or >= 39200 and <= 39203 or 39213 => 25,
        _ => 0,
    };

    internal static bool Damaging(uint id) =>
        // DoTs, delayed damage and offensive marks are not direct execute hits.
        id is 29233 or 29257 or 29409 or 29549 or 29716 or 29514 ||
        PvpExecution.GuardEstimate(id, 1, 1, default, 0) > 0;

    // Nearby players leave only the ordinary live combo available.
    internal static bool Routine(uint job, uint id) =>
        id is > 0 and < PvpTargetPolicy.SingleTarget && !PvpGuardImpact.Reserve(id) &&
        !PvpAllLimits.IsLimit(id) && !PvpDisplacementCatalog.Get(id).IsMovement &&
        (id == PvpTargetPolicy.BasicAttack(job) || PvpFullRotation.Chain(job).Contains(id) || job switch
        {
            25 => PvpBlackMagePolicy.Parent(id) is PvpBlackMagePolicy.Fire or PvpBlackMagePolicy.Blizzard,
            31 => id == 29403,
            35 => id == 41487,
            38 => id is 29418 or 29419,
            42 => id is >= 39192 and <= 39196,
            _ => false,
        });
}
