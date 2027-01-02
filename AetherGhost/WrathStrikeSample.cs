namespace LocalToolkit;

// A recommendation from ExecuteST, never evidence of a submitted or landed hit.
// Store only scalar IDs. No Wrath objects or game pointers survive this frame.
internal readonly record struct WrathStrikeSample(long At, ulong Target, ulong Player, uint Territory, uint Job,
    uint Base, uint Action)
{
    internal (uint Base, uint Action) Next(long now, ulong target, ulong player, uint territory, uint job)
    {
        if (now - At is < 0 or > 900 || Target != target || Player != player || Territory != territory || Job != job ||
            territory == 0 || job == 0 || target == player || !Valid(target) || !Valid(player) ||
            Base is <= 8 or > 1_000_000 || Action is <= 8 or >= 1_000_000) return default;
        // Wrath's SingleTargetDPS remaps the button to 1_000_000. Never send
        // the synthetic button to ActionManager or treat it as a real action.
        return (Base == 1_000_000 ? 0u : Base, Action);
    }

    private static bool Valid(ulong id) => id is > 0 and < uint.MaxValue and not 0xE0000000;
}
