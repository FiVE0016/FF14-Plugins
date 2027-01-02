using static LocalToolkit.PvpHealerSupport;

internal static class HealerSupportTests
{
    internal static void Run(Action<bool, string> check)
    {
        static bool Can(uint id, int hp = 85, int target = 45, bool me = false, int hurt = 1,
            int enemies = 1, float range = 8, ReadOnlySpan<uint> self = default, ReadOnlySpan<uint> ally = default) =>
            Allow(id, hp, me ? hp : target, me, hurt, enemies, me ? 0 : range, self, ally);

        // Friendly support excludes manual-only dashes.
        foreach (var (job, id) in new (uint Job, uint Action)[]
        {
            (23, 29400), (24, 29224), (24, 29225), (24, 29227),
            (27, 29670), (28, 29232), (28, 29234), (30, 29508), (32, 29093),
            (33, 29243), (33, 29247), (37, 41443), (38, 29431), (40, 29264),
        })
            check(Actions(job).Contains(id), $"friendly support {job}/{id}");

        foreach (var job in new uint[] { 19, 20, 21, 22, 23, 24, 25, 27, 28, 30, 31, 32, 33, 34, 35, 37, 38, 39, 40, 41, 42 })
        {
            var ids = Actions(job);
            var healer = job is 24 or 28 or 33 or 40;
            check(ids.Contains(43255u) == healer && ids.Contains(43256u) == healer &&
                ids.Contains(43250u) == (job is 23 or 31 or 38), $"role eligibility {job}");
            check(ids.Length == ids.ToArray().Distinct().Count(), $"unique support actions {job}");
            foreach (var id in ids)
                check(id is not (29240 or 29265 or 41498 or 41502) && !Can(id, hp: 0) && !Can(id, target: 0) &&
                    !Can(id, range: float.NaN) && !Can(id, range: 30.01f), $"invalid support target {id}");
        }
        check(Actions(0).IsEmpty && Actions(36).IsEmpty && !Can(123456), "unknown job or action");

        foreach (var (job, id) in new (uint, uint)[] { (19, 29066), (20, 29484), (25, 29660), (40, 29261), (41, 39184) })
            check(!Actions(job).Contains(id) && !Can(id, 30, 80, range: 15) &&
                !Allow(id, 85, 20, false, 2, 3, 8, [1302], [], preferred: true),
                $"no automatic ally dash for escape or selected ally rescue {id}");
        check(Can(29224, self: [1345]), "bind still allows a stationary heal");

        foreach (var status in new uint[] { 1343, 1344, 1345, 1347, 3219, 3085 })
            check(Can(29400, target: 100, ally: [status]) && Can(29227, target: 100, ally: [status]) &&
                Can(29508, target: 100, self: [1317], ally: [status]), $"CN Purify effects {status}");
        check(!Can(29400, target: 100, ally: [3024]) && !Can(29508) && !Can(29508, self: [1317], ally: [3189]),
            "ignore non-cleansable control and unavailable Meisui");

        check(Can(29224, range: 30) && !Can(29225) && !Can(29224, self: [3083]) &&
            Can(29225, self: [3083]) && !Can(29225, target: 100, self: [3083]), "Cure II and III exclusive");
        check(Can(29232) && !Can(29232, ally: [3087]) && !Can(29234, hurt: 2) &&
            Can(29234, hurt: 2, ally: [3087]) && Can(29234, me: true, hurt: 2, self: [3087]),
            "spread existing Galvanize only");
        check(Can(41501, me: true, self: [4327]) && !Can(41501, me: true) &&
            !Can(41501, self: [4327]), "Seraphism group heal requires transformation and self");
        check(Can(29247, ally: [3099]) && !Can(29247, ally: [3100]) &&
            !Can(29243, ally: [3099]) && Can(29243, target: 30, ally: [3099]), "Aspected Benefic day and night");
        check(Can(41504, me: true, self: [4328]) && !Can(41504, me: true, self: [4329]) &&
            !Can(29254, me: true, hurt: 2) && !Can(29254, me: true, hurt: 2, self: [3104]) &&
            Allow(29254, 85, 85, true, 2, 1, 0, [3104], [], new() { Release = true }),
            "AST transformed heals require our own qualified Macrocosmos recipients");

        foreach (var (id, buff) in new (uint, uint)[]
            { (29227, 3086), (29670, 3224), (29093, 1308), (41443, 4296) })
            check(Can(id) && !Can(id, ally: [buff]) && Can(id, hp: 45, me: true) &&
                !Can(id, hp: 45, me: true, self: [buff]), $"avoid overwriting shield {id}");
        check(Can(29431, target: 90) && !Can(29431, me: true) && !Can(29431, target: 90, self: [2026]) &&
            !Can(29431, target: 90, ally: [2027]), "stable dance partner");
        check(Can(29264) && Can(29264, self: [2871, 2872]) && !Can(29264, ally: [2872]) &&
            !Can(29264, me: true, self: [2871, 2872]) && !Can(29264, self: [2871, 1343]),
            "Kardia owner can retarget without overriding existing Kardion or control");
        check(Can(43255, target: 55) && !Can(43255, hp: 55, me: true) && Can(43255, hp: 35, me: true) &&
            !Can(43256, hurt: 3) && Can(43256, me: true, hurt: 3) && !Can(43256, me: true, hurt: 3, self: [4481]),
            "healer role targets and potency");
        check(Can(41494, me: true) && !Can(41494, me: true, self: [4322]) &&
            !Can(39212, me: true, hurt: 2) && Can(39212, me: true, hurt: 2, self: [4114]) &&
            !Can(39212, hp: 30, me: true, hurt: 2, self: [4114]), "self group support and shield conversion");
    }
}
