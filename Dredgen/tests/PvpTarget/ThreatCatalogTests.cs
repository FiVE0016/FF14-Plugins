using LocalToolkit;
using Catalog = LocalToolkit.PvpThreatCatalog;

internal static class ThreatCatalogTests
{
    internal static void Run(Action<bool, string> check)
    {
        // Independently pinned CN Action rows, Recast100ms / 10, and at least one
        // status carried by the bursting job (not the victim) per PvP job.
        (uint Job, uint Action, int Cooldown, uint Status, int Rank)[] cases =
        [
            (19, 29066, 30, 3250, 1), (20, 41509, 16, 3170, 1), (21, 29084, 20, 1303, 2),
            (22, 29491, 20, 3177, 2), (23, 29395, 20, 3144, 1), (24, 29228, 24, 4326, 1),
            (25, 29657, 20, 3222, 2), (27, 29671, 20, 3228, 2), (28, 29716, 20, 4327, 1),
            (30, 41451, 24, 3192, 2), (31, 29409, 24, 2018, 2), (32, 29094, 28, 4290, 2),
            (33, 29253, 30, 4332, 2), (34, 29533, 24, 3203, 1), (35, 41494, 24, 4322, 1),
            (37, 41443, 20, 3052, 2), (38, 29422, 20, 3162, 2), (39, 29549, 24, 4309, 2),
            (40, 29259, 15, 3115, 1), (41, 39166, 10, 4094, 2), (42, 39210, 15, 4118, 2),
        ];
        var tracked = new HashSet<uint>();
        foreach (var (job, id, cooldown, status, rank) in cases)
        {
            var key = Catalog.Skill(job);
            var burst = Catalog.Burst(job, status);
            check(key.Action == id && key.Seconds == cooldown && key.Name is { Length: > 0 and <= 4 }
                && Catalog.IsKey(id) && tracked.Add(id), $"CN fixed recast {job}");
            check(burst.Rank == rank && burst.Name is { Length: > 0 and <= 4 }
                && Catalog.Burst(job == 19 ? 20u : 19u, status) == default, $"job-bound burst {job}");
        }
        check(tracked.Count == 21 && Catalog.GuardSeconds == 30 && Catalog.PurifySeconds == 4,
            "current CN common timers and distinct keys");
        var exact = true;
        for (uint i = 0; i <= 50000; i++)
            if (tracked.Contains(i) != Catalog.IsKey(i)) { exact = false; break; }
        check(exact, "no extra key events from charges, resets, common skills or limit breaks");
        check(Catalog.Skill(0) == default && Catalog.Skill(26) == default && Catalog.Skill(36) == default &&
            Catalog.Skill(uint.MaxValue) == default && !Catalog.IsKey(uint.MaxValue), "unsupported actors");
        check(Catalog.Burst(25, 3222).Name == "灵魂共鸣" && Catalog.Burst(25, 4317).Rank == 1 &&
            Catalog.Cast(25, 41480).Rank == 2 && Catalog.Cast(25, 29651).Rank == 2,
            "black mage active resonance and live casts");
        check(Catalog.Burst(31, 1323) == default && Catalog.Burst(30, 3191) == default &&
            Catalog.Burst(34, 3202) == default && Catalog.Burst(37, 3053) == default &&
            Catalog.Burst(41, 4099) == default, "victim debuffs do not flag the victim");
        check(Catalog.Burst(34, 1240) == default && Catalog.Burst(24, 2037) == default &&
            Catalog.Burst(23, 3145) == default && Catalog.Burst(33, 3105) == default,
            "counter stance, healing and shared aura do not grant burst priority");
        check(Catalog.Cast(31, 29415) == default && Catalog.Cast(34, 29537) == default &&
            Catalog.Cast(30, 29515) == default && Catalog.Cast(30, 29516) == default &&
            Catalog.Cast(25, 41481) == default && Catalog.Cast(25, 29662) == default,
            "instant actions must not be projected into the future as cast bars");
        check(Catalog.Cast(25, 43252).Rank == 2 && Catalog.Cast(27, 43252).Rank == 2 &&
            Catalog.Cast(35, 43252).Rank == 2 && Catalog.Cast(42, 43252).Rank == 2 &&
            Catalog.Cast(31, 43252) == default && Catalog.Cast(0, 43252) == default &&
            Catalog.Cast(24, 41480) == default, "role and job cast filters");
    }
}
