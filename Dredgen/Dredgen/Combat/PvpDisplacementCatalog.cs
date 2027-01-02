namespace LocalToolkit;

internal enum PvpDisplacementKind : byte
{
    None, Enemy, Backstep, Protect, Ally, Forward, Backward, Ground, Return,
}

// Range is the target search limit. Distance is the length of a directional jump
// or the maximum ground offset. Most enemy/ally jumps end at the target itself.
internal readonly record struct PvpDisplacementSpec(PvpDisplacementKind Kind, float Range, float Distance = 0)
{
    internal bool IsMovement => Kind != PvpDisplacementKind.None;
    internal bool EnemyTargeted => Kind is PvpDisplacementKind.Enemy or PvpDisplacementKind.Backstep;
    internal bool FreeAim => Kind is PvpDisplacementKind.Forward or PvpDisplacementKind.Backward or PvpDisplacementKind.Ground;
}

internal static class PvpDisplacementCatalog
{
    // Only a prefilter. The NIN combo (ActionComboRoute 57) can become either
    // Raiju. Always classify the final adjusted ID again before a submission.
    internal static bool CanResolve(uint button) =>
        button is 57 or 29500 or 29501 or 29502 || Get(button).IsMovement;

    // CN Action + ActionTransient. 回避跳跃 lacks AffectsPosition. The two
    // return actions set TargetArea but accept only the game's saved anchor.
    internal static PvpDisplacementSpec Get(uint resolvedId) => resolvedId switch
    {
        29065 or 29079 or 29084 or 29092 or 29123 or 29229 or 29485 or 29493 or
        29510 or 29515 or 29516 or 29532 or 29537 or 29707 or 39190 => new(PvpDisplacementKind.Enemy, 20),
        29667 or 29699 => new(PvpDisplacementKind.Enemy, 25),
        29399 => new(PvpDisplacementKind.Backstep, 10, 10),  // 后跃射击
        29700 => new(PvpDisplacementKind.Backstep, 5, 15),   // 移转

        // 卫护 has Action.Range 20 but the CN description specifies ≤10m.
        29066 => new(PvpDisplacementKind.Protect, 10),
        29484 => new(PvpDisplacementKind.Protect, 20),     // 轻身步法
        29261 or 29660 => new(PvpDisplacementKind.Ally, 25), // 神翼、以太步
        39184 => new(PvpDisplacementKind.Ally, 20),        // 蛇行

        29430 => new(PvpDisplacementKind.Forward, 0, 10),  // 前冲步
        29550 or 39210 or 41506 => new(PvpDisplacementKind.Forward, 0, 15), // 地狱入境、速涂、本轮
        29494 => new(PvpDisplacementKind.Backward, 0, 15), // 回避跳跃
        29513 => new(PvpDisplacementKind.Ground, 20, 20),  // 缩地
        29551 or 41507 => new(PvpDisplacementKind.Return, 30), // 回退、逆行
        _ => default,
    };

    // These approach options are shared with ally, rescue or escape actions.
    // The caster's current resolved action decides targeting, never its root.
    internal static bool DualTarget(uint id) => id is 29484 or 29261 or 29660 or 39184;
    internal static bool CanClose(uint id) => DualTarget(id) ||
        Get(id).Kind is PvpDisplacementKind.Forward or PvpDisplacementKind.Ground;
    internal static bool CanAdvance(uint id) => Get(id).Kind == PvpDisplacementKind.Enemy || CanClose(id);

    // Additional buttons for protection, pursuit and escape. Resolve each root at
    // use time, e.g. 天龙点睛 and 土遁之术 are ordinary non-movement actions.
    internal static ReadOnlySpan<uint> ExtraButtons(uint job) => job switch
    {
        19 => [29066], 20 => [29484], 22 => [29494], 23 => [29399], 25 => [29660],
        30 => [29513], 33 => [41506], 35 => [29700], 38 => [29430], 39 => [29550],
        40 => [29261], 41 => [39184], 42 => [39210],
        _ => [],
    };
}
