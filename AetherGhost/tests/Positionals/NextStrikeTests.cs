using LocalToolkit;

internal static class NextStrikeTests
{
    internal static void Run(Action<bool, string> check)
    {
        const ulong me = 0x10000007, foe = 0x40012345;
        const uint territory = 1368, job = 19;
        var observed = new WrathStrikeSample(5000, foe, me, territory, job, 9, 24);
        check(observed.Next(5000, foe, me, territory, job) == (9u, 24u) &&
            observed.Next(5900, foe, me, territory, job) == (9u, 24u),
            "Wrath single-target keeps the melee button separate from Shield Lob");
        check(observed.Next(4999, foe, me, territory, job) == default &&
            observed.Next(5901, foe, me, territory, job) == default,
            "a stale or future Wrath decision cannot renew movement");
        check(observed.Next(5000, foe + 1, me, territory, job) == default &&
            observed.Next(5000, foe, me + 1, territory, job) == default &&
            observed.Next(5000, foe, me, territory + 1, job) == default &&
            observed.Next(5000, foe, me, territory, job + 1) == default,
            "Wrath single-target lookup requires matching enemy, player, territory and job");
        var remapped = observed with { Base = 1_000_000, Action = 7507, Job = 35 };
        check(remapped.Next(5530, foe, me, territory, 35) == (0u, 7507u),
            "Wrath SingleTargetDPS virtual key preserves resolved Veraero but never becomes the game action");
        foreach (uint fake in new uint[] {1_000_001, 1_000_002, 1_000_003, 2_000_000, uint.MaxValue})
            check((remapped with { Base = fake }).Next(5600, foe, me, territory, 35) == default &&
                (remapped with { Action = fake }).Next(5600, foe, me, territory, 35) == default,
                "no virtual area, heal or item " + fake);
        check((remapped with { Action = 1_000_000 }).Next(5600, foe, me, territory, 35) == default &&
            remapped.Next(5901, foe, me, territory, 35) == default, "unresolved or stale remaps are never used");
        foreach (var id in new ulong[] { me, 0, 0xE0000000, uint.MaxValue, 0x100000001, ulong.MaxValue })
            check((observed with { Target = id }).Next(5010, id, me, territory, job) == default,
                "Wrath single-target rejects self and invalid target IDs");
        check((observed with { Action = 2_000_001 }).Next(5020, foe, me, territory, job) == default &&
            (observed with { Base = 0 }).Next(5020, foe, me, territory, job) == default &&
            (observed with { Action = 7 }).Next(5020, foe, me, territory, job) == default,
            "items, missing buttons and passive attacks cannot become a Wrath next strike");
    }
}
