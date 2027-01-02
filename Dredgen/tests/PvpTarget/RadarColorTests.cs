using LocalToolkit;

internal static class RadarColorTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(PvpRadarColors.TeamFor(true, 0) == PvpRadarTeam.Maelstrom &&
            PvpRadarColors.TeamFor(true, 1) == PvpRadarTeam.Adder &&
            PvpRadarColors.TeamFor(true, 2) == PvpRadarTeam.Flames &&
            PvpRadarColors.TeamFor(true, 4) == PvpRadarTeam.Unknown &&
            PvpRadarColors.TeamFor(false, 0) == PvpRadarTeam.Unknown &&
            PvpRadarColors.TeamFor(false, 2) == PvpRadarTeam.Unknown, "battalions only represent companies in Frontline");
        // Distinct custom values expose any hard-coded colors or swapped ring settings.
        var colors = new PvpRadarColors
        {
            Flames = 0xFF010101, Maelstrom = 0xFF020202, Adder = 0xFF030303,
            InRange = 0xFF040404, Threat = 0xFF050505, Enemy = 0xFF060606, Ally = 0xFF070707,
            ProtectedOutline = 0xFF121212, GuardOutline = 0xFF131313, ElixirOutline = 0xFF141414,
            InnerClear = 0xFF080808, InnerAlert = 0xFF090909, OuterClear = 0xFF101010, OuterAlert = 0xFF111111,
        };
        var defaults = new PvpRadarColors();
        check(defaults.GuardOutline == 0xFFEBCE87 && defaults.ProtectedOutline == 0xFF2091FF &&
            defaults.ProtectedOutline == defaults.InnerAlert && defaults.ProtectedOutline == defaults.OuterAlert &&
            (defaults with { InnerAlert = 0, GuardOutline = 0 }).ProtectedOutline == defaults.ProtectedOutline,
            "Guard and other protection start sky blue and orange, independent of each other and the rings");
        check(PvpGuardPolicy.Guarded([3054]) && PvpGuardPolicy.Guarded([3673]) && !PvpGuardPolicy.Guarded([3248]),
            "both ordinary and weakened Guard qualify, control immunity does not");
        foreach (uint status in new uint[] { 1301, 1302, 3039, 3180 })
            check(PvpRadarSight.Protected([status], true, true), $"effective protection {status} overrides normal color");
        check(PvpRadarSight.Protected([], false, false) && PvpRadarSight.Protected([3119], true, false) &&
            !PvpRadarSight.Protected([3119], true, true) && PvpRadarSight.Protected([3119, 1302], true, true) &&
            !PvpRadarSight.Protected([3248, 3210, 3118, 1420], true, false),
            "untargetable enemies and Sage protection respect Pain, mitigation and control immunity do not qualify");
        var flat = PvpAttackRange.Measure(new(20, 0, 0), 1);
        check(PvpRadarSight.From(flat.Resolve(25, 562, true)) is { TerrainBlocked: true, Reachable: false } &&
            PvpRadarSight.From(flat.Resolve(25, 0, false)) == new PvpRadarSight(true, false) &&
            PvpRadarSight.From(flat.Resolve(25, 563)) == new PvpRadarSight(false, true),
            "native line of sight, success and invalid target are distinct");
        foreach (uint? result in new uint?[] { null, 565 })
            check(PvpRadarSight.From(flat.Resolve(25, result, null)) == default &&
                PvpRadarSight.From(flat.Resolve(25, result, false)).TerrainBlocked &&
                !PvpRadarSight.From(flat.Resolve(25, result, true)).Reachable,
                $"unknown and turn-only statuses cannot authorize a stay cue ({result})");
        check(PvpRadarSight.From(flat.Resolve(25, 566, false)) is
            { RangeBlocked: true, TerrainBlocked: false, Reachable: false }, "566 is never presented as cover");
        var view = new PvpAwareness();
        void Add(uint id, float x, float z, PvpRadarTeam team, bool enemy = true, bool aimed = false) =>
            view.Add(id, 21, x, z, 90, enemy, aimed, false, false, team);
        (uint Color, bool Threat) Marker(int index, int range)
        {
            var (color, threat, _) = colors.Marker(view.Contacts[index], range);
            return (color, threat);
        }
        uint? Outline(int index, int range) => colors.Marker(view.Contacts[index], range).Outline;

        view.Begin(1000, 0);
        Add(2, -3, -4, PvpRadarTeam.Adder, enemy: false, aimed: true);
        Add(3, 1, 0, PvpRadarTeam.Unknown, enemy: false);
        Add(4, 100.01f, 0, PvpRadarTeam.Maelstrom);
        view.Complete(100);
        check(view.Contacts.Length == 2 && colors.Rings(view, 5) == (colors.InnerClear, colors.OuterClear),
            "allies and enemies beyond 100 m cannot light either ring");
        check(Marker(0, 5) == (colors.Adder, false) && Marker(1, 5) == (colors.Ally, false),
            "allies keep their faction or fallback even inside reach and aiming at the player");

        view.Begin(2000, 0);
        Add(5, 60, -80, PvpRadarTeam.Flames);
        Add(6, 0, -40, PvpRadarTeam.Maelstrom);
        Add(7, -40, 0, PvpRadarTeam.Adder);
        Add(8, 40, 0, PvpRadarTeam.Unknown);
        view.Complete(100);
        check(colors.Rings(view, 25) == (colors.InnerClear, colors.OuterAlert) &&
            colors.Rings(view, 100) == (colors.InnerAlert, colors.OuterAlert),
            "only outer ring warns until enemies enter the selected range");
        check(Marker(0, 25) == (colors.Flames, false) && Marker(1, 25) == (colors.Maelstrom, false) &&
            Marker(2, 25) == (colors.Adder, false) && Marker(3, 25) == (colors.Enemy, false),
            "each faction and the unknown hostile fallback have independent colors");
        check(Marker(0, 99) == (colors.Flames, false) && Marker(0, 100) == (colors.InRange, false) &&
            Marker(3, 40) == (colors.InRange, false), "range takes priority over faction and fallback at the exact edge");

        view.Begin(3000, 0);
        Add(5, -3, 4, PvpRadarTeam.Flames);
        view.Complete(100);
        check(colors.Rings(view, 5) == (colors.InnerAlert, colors.OuterAlert) &&
            colors.Rings(view, 4) == (colors.InnerClear, colors.OuterAlert) &&
            Marker(0, 5) == (colors.InRange, false), "a single close enemy lights both rings without being a threat");

        view.Begin(4000, 0);
        Add(5, 20, 0, PvpRadarTeam.Flames, aimed: true);
        Add(6, 30, 40, PvpRadarTeam.Maelstrom, aimed: true);
        Add(7, 0, 30, PvpRadarTeam.Adder, aimed: true);
        view.Complete(100);
        check(!view.ShouldGuard && view.Targeting == 2 && view.Attackers == 0 &&
            Marker(0, 20) == (colors.Threat, true) && Marker(2, 30) == (colors.Threat, true),
            "aiming is highlighted without an automatic Guard recommendation");
        check(Marker(0, 5) == (colors.Flames, false) && Marker(1, 49) == (colors.Maelstrom, false) &&
            Marker(1, 50) == (colors.Threat, true) && view.Targeting == 2,
            "custom reach can show a distant lock without widening the 30 m tactical count");

        const long hit = 5000;
        void Scan(long now)
        {
            view.Begin(now, 0);
            Add(8, 0, 10, PvpRadarTeam.Unknown);
            if (now == hit) view.Hit(hit, 8, 1, 1, false);
            view.Complete(100);
        }
        Scan(hit);
        check(!view.ShouldGuard && view.Targeting == 0 && Marker(0, 10) == (colors.Threat, true) &&
            Marker(0, 9) == (colors.Enemy, false), "a recent hit alone highlights only in-range attackers");
        Scan(hit + PvpAwareness.ThreatMs);
        check(Marker(0, 10) == (colors.Threat, true), "incoming threat includes the last millisecond");
        Scan(hit + PvpAwareness.ThreatMs + 1);
        check(Marker(0, 10) == (colors.InRange, false), "expired attacker returns to ordinary in-range color");
        view.Reset();
        check(colors.Rings(view, 100) == (colors.InnerClear, colors.OuterClear), "clearing contacts resets both rings");

        foreach (var meters in new[] { 27.99f, 28f, 28.01f, 29f, 30f })
        {
            view.Begin(9000, 0);
            Add(11, meters, 0, PvpRadarTeam.Adder, aimed: true);
            view.Complete(100);
            var inside = meters <= 28;
            check(view.Targeting == 1 && colors.Rings(view, 28) ==
                (inside ? colors.InnerAlert : colors.InnerClear, colors.OuterAlert) &&
                Marker(0, 28) == (inside ? colors.Threat : colors.Adder, inside),
                $"28m MCH radar must remain independent of the guard count at {meters}m");
        }

        view.Begin(10000, 0);
        view.Add(21, 19, 28, 0, 90, true, true, true, false, PvpRadarTeam.Flames);
        view.Add(22, 32, 0, 15, 1, true, false, false, true, radarBlocked: true);
        view.Add(23, 21, 15, 0, 90, true, false, false, false, radarBlocked: true);
        view.Add(24, 21, 12, 0, 90, false, false, true, true, PvpRadarTeam.Adder, true);
        view.Add(25, 21, 11, 0, 90, true, false, false, true);
        view.Hit(10000, 23, 1, 1, false);
        view.Complete(100);
        check(Marker(0, 28) == (colors.Threat, true) && Marker(0, 27) == (colors.Flames, false) &&
            Marker(1, 28) == (colors.InRange, false) && Marker(2, 28) == (colors.Threat, true) &&
            Marker(2, 14) == (colors.Enemy, false) && Marker(3, 28) == (colors.Adder, false) &&
            Marker(4, 28) == (colors.InRange, false), "outlines preserve every fill and threat size");
        check(Outline(0, 28) == colors.GuardOutline && Outline(0, 27) == null &&
            Outline(1, 28) == colors.ProtectedOutline && Outline(2, 28) == colors.ProtectedOutline &&
            Outline(2, 14) == null && Outline(3, 28) == colors.GuardOutline &&
            Outline(3, 5) == colors.GuardOutline && Outline(4, 28) == null,
            "friendly Guard remains visible beyond attack range, hostile outlines stop at its edge");
        check(view.RadarCounts(28) == (4, 1) && view.Attackers == 1 && view.Targeting == 1 &&
            colors.Rings(view, 28) == (colors.InnerAlert, colors.OuterAlert),
            "protected and obstructed enemies still count towards the radar rings and tactical totals");
        view.Begin(10100, 0);
        view.Add(21, 19, 28, 0, 90, true, true, false, false);
        view.Add(22, 32, 0, 15, 1, true, false, false, false);
        view.Add(23, 21, 15, 0, 90, true, false, false, false);
        view.Complete(100);
        check(Marker(0, 28) == (colors.Threat, true) && Marker(1, 28) == (colors.InRange, false) &&
            Marker(2, 28) == (colors.Threat, true) && Outline(0, 28) == null && Outline(1, 28) == null &&
            Outline(2, 28) == null, "clear sight and expired protection immediately remove outlines");
        view.Begin(10200, 0);
        view.Add(31, 19, 100, 0, 90, false, false, true, false);
        view.Add(32, 32, 0, 25, 90, false, false, false, false, radarBlocked: true);
        view.Add(33, 21, 10, 0, 90, true, false, true, true, radarBlocked: true);
        view.Complete(100);
        check(Outline(0, 5) == colors.GuardOutline && Marker(0, 5) == (colors.Ally, false) &&
            Outline(1, 28) == null && Outline(2, 28) == colors.GuardOutline &&
            Marker(2, 28) == (colors.InRange, false), "Guard has priority and friendly outlines require active Guard");
        view.Begin(10300, 0);
        view.Add(31, 19, 100, 0, 90, false, false, false, false);
        view.Complete(100);
        check(Outline(0, 5) == null && colors.Rings(view, 5) == (colors.InnerClear, colors.OuterClear),
            "friendly Guard expires without alerting the hostile rings");
        CheckElixir(colors, check);
        CheckHeightAndCover(colors, check);
        CheckDistanceBars(colors, check);
    }

    private static void CheckDistanceBars(PvpRadarColors palette, Action<bool, string> check)
    {
        var colors = palette with { HeightBars = 0xFF151515, RangeBars = 0xFF161616 };
        check(PvpRadarColors.Defaults.HeightBars == 0xFFFFEA50 && PvpRadarColors.Defaults.RangeBars == 0xFF56DDFF &&
            (colors with { HeightBars = 0 }).RangeBars == 0xFF161616 && colors.GuardOutline == palette.GuardOutline,
            "两种超距标记独立取色，防御和状态描边沿用原设置");
        var view = new PvpAwareness();
        view.Begin(13000, 0);
        view.Add(61, 31, 24, 0, 80, true, true, false, false, radarBlocked: true, heightDelta: 14,
            drinkingElixir: true, heightBlocked: true, rangeBlocked: true);
        view.Add(62, 19, 25, 0, 80, true, false, false, false, rangeBlocked: true);
        view.Add(63, 19, 22, 0, 80, true, false, false, false, heightDelta: -6);
        view.Add(64, 19, 24, 0, 80, true, false, true, false, heightBlocked: true);
        view.Add(65, 19, 24, 0, 80, true, false, false, false, terrainBlocked: true, rangeBlocked: true);
        view.Add(66, 19, 24, 0, 80, false, false, false, false, heightBlocked: true);
        view.Complete(100);
        var c = view.Contacts;
        check(c[0].Elevation == 1 && c[0].RadarBlocked && c[0].DrinkingElixir && !c[0].Dashed &&
            colors.DistanceBars(c[0], 25) == new PvpRadarColors.Bars(colors.HeightBars, true) &&
            colors.Marker(c[0], 25) == (colors.Threat, true, (uint?)null),
            "高差超距保留威胁填色和圣灵药标记，上下短横线不冒充地形或状态保护");
        check(colors.DistanceBars(c[1], 25) == new PvpRadarColors.Bars(colors.RangeBars, false) &&
            colors.Marker(c[1], 25) == (colors.InRange, false, (uint?)null) &&
            colors.DistanceBars(c[1], 24) == null && colors.DistanceBars(c[0], 23) == null &&
            colors.DistanceBars(c[2], 25) == null && c[2].Elevation == -1,
            "普通超距在边界内以左右短竖线表示，高低差自身不表明超距");
        check(colors.DistanceBars(c[3], 25) == null && colors.Marker(c[3], 25).Outline == colors.GuardOutline &&
            colors.DistanceBars(c[4], 25) == null && c[4].Dashed && colors.Marker(c[4], 25).Outline == colors.ProtectedOutline &&
            colors.DistanceBars(c[5], 25) == null && !c[5].RangeBlocked && view.RadarCounts(25) == (5, 1),
            "防御与地形描边优先，友方无超距提示，水平统计不变");
        view.Begin(13100, 0);
        view.Add(61, 31, 22, 0, 80, true, false, false, false, heightDelta: 11);
        view.Complete(100);
        check(!view.Contacts[0].RangeBlocked && !view.Contacts[0].HeightBlocked &&
            colors.DistanceBars(view.Contacts[0], 25) == null, "恢复可达后移除超距标记");
    }

    private static void CheckElixir(PvpRadarColors colors, Action<bool, string> check)
    {
        check(PvpRadarColors.Defaults.ElixirOutline == 0xFF65EB39u &&
            (colors with { InnerAlert = 0, ProtectedOutline = 0, GuardOutline = 0 }).ElixirOutline == 0xFF141414,
            "elixir has its own green default and independent custom color");
        var view = new PvpAwareness();
        view.Begin(12000, 0);
        view.Add(51, 19, 4, 0, 80, true, true, true, false, drinkingElixir: true);
        view.Add(52, 21, 4, 0, 70, true, false, false, false, radarBlocked: true, terrainBlocked: true, drinkingElixir: true);
        view.Add(53, 31, 40, 0, 60, true, false, false, false, drinkingElixir: true);
        view.Add(54, 32, 4, 0, 50, false, false, true, false, drinkingElixir: true);
        check(!view.Add(55, 32, 4, 0, 0, true, false, false, false, drinkingElixir: true),
            "a defeated enemy cannot contribute an elixir marker");
        view.Complete(100);
        var contacts = view.Contacts;
        check(contacts.Length == 4 && contacts[0].DrinkingElixir && contacts[1].DrinkingElixir &&
            contacts[2].DrinkingElixir && !contacts[3].DrinkingElixir && view.RadarCounts(5) == (2, 1),
            "living enemies can drink at any radar distance, allies are never marked");
        check(colors.Marker(contacts[0], 5) == (colors.Threat, true, colors.GuardOutline) &&
            contacts[1].Dashed && colors.Marker(contacts[1], 5).Outline == colors.ProtectedOutline &&
            colors.Marker(contacts[2], 5).Outline == null && colors.Marker(contacts[3], 5).Outline == colors.GuardOutline,
            "elixir does not overwrite Guard, cover, threat or friendly marker state");
        view.Begin(12100, 0);
        view.Add(51, 19, 4, 0, 80, true, true, true, false);
        view.Complete(100);
        check(view.Contacts.Length == 1 && !view.Contacts[0].DrinkingElixir && view.Contacts[0].Guarding,
            "ending the cast or losing the actor clears the elixir marker on the next scan");
    }

    private static void CheckHeightAndCover(PvpRadarColors colors, Action<bool, string> check)
    {
        foreach (var same in new[] { 0f, -.05f, .05f, -.051f, .051f, -1f, 1f })
            check(PvpAwareness.ElevationFor(same) == 0, $"default one-metre band includes {same} m");
        foreach (var delta in new[] { MathF.BitIncrement(1f), 4f, 80f })
            check(PvpAwareness.ElevationFor(delta) == 1 && PvpAwareness.ElevationFor(-delta) == -1,
                $"opposite height offsets at {delta} m have opposite markers");
        check(PvpAwareness.ElevationFor(2.5f, 2.5f, .25f) == 0 &&
            PvpAwareness.ElevationFor(-.25f, 2.5f, .25f) == 0 &&
            PvpAwareness.ElevationFor(MathF.BitIncrement(2.5f), 2.5f, .25f) == 1 &&
            PvpAwareness.ElevationFor(MathF.BitDecrement(-.25f), 2.5f, .25f) == -1,
            "independent upper and lower thresholds retain dots exactly on each edge");
        check(PvpAwareness.ElevationFor(0, 0, 0) == 0 &&
            PvpAwareness.ElevationFor(.01f, 0, 2) == 1 && PvpAwareness.ElevationFor(-.01f, 0, 2) == 0 &&
            PvpAwareness.ElevationFor(.01f, 2, 0) == 0 && PvpAwareness.ElevationFor(-.01f, 2, 0) == -1,
            "zero tolerance applies only to the configured direction and never marks level ground");
        check(PvpAwareness.ElevationFor(.5f, -1, 110) == 1 && PvpAwareness.ElevationFor(-.5f, 110, -1) == -1 &&
            PvpAwareness.ElevationFor(100, 110, -1) == 0 && PvpAwareness.ElevationFor(-100, -1, 110) == 0 &&
            PvpAwareness.ElevationFor(100.01f, 110, -1) == 1 && PvpAwareness.ElevationFor(-100.01f, -1, 110) == -1,
            "finite threshold settings clamp independently to the zero through 100 metre range");
        foreach (var invalid in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity })
        {
            check(PvpAwareness.ElevationFor(invalid, 0, 0) == 0, $"unknown height always remains a dot ({invalid})");
            check(PvpAwareness.ElevationFor(1, invalid, 0) == 0 && PvpAwareness.ElevationFor(1.01f, invalid, 0) == 1 &&
                PvpAwareness.ElevationFor(-.5f, invalid, 0) == -1 && PvpAwareness.ElevationFor(-1, 0, invalid) == 0 &&
                PvpAwareness.ElevationFor(-1.01f, 0, invalid) == -1 && PvpAwareness.ElevationFor(.5f, 0, invalid) == 1,
                $"only the invalid threshold falls back to one metre ({invalid})");
        }

        var view = new PvpAwareness();
        view.Begin(11000, MathF.PI);
        view.Add(41, 19, 3, 4, 75, true, true, false, false,
            radarBlocked: true, heightDelta: 12, terrainBlocked: true);
        view.Add(42, 21, 3, 4, 75, true, false, false, true, radarBlocked: true, heightDelta: -12);
        view.Add(43, 31, 3, 4, 75, true, false, true, false,
            radarBlocked: true, heightDelta: -1.01f, terrainBlocked: true);
        view.Add(44, 32, 3, 4, 75, false, false, true, false,
            radarBlocked: true, heightDelta: 1.01f, terrainBlocked: true);
        view.Add(45, 25, 3, 4, 75, true, false, false, false, heightDelta: 80);
        view.Complete(100);
        var cover = view.Contacts[0];
        var protectedEnemy = view.Contacts[1];
        var guard = view.Contacts[2];
        var friendly = view.Contacts[3];
        var clear = view.Contacts[4];
        check(cover.Elevation == 1 && cover.Dashed && cover.TerrainBlocked &&
            colors.Marker(cover, 5) == (colors.Threat, true, colors.ProtectedOutline) &&
            colors.Marker(cover, 4).Outline == null, "terrain hides an elevated threat only within the outline range");
        check(protectedEnemy.Elevation == -1 && !protectedEnemy.Dashed && !protectedEnemy.TerrainBlocked &&
            colors.Marker(protectedEnemy, 5) == (colors.InRange, false, colors.ProtectedOutline),
            "status protection below the player keeps a solid outline and ordinary fill");
        check(guard.Elevation == -1 && !guard.Dashed && colors.Marker(guard, 5).Outline == colors.GuardOutline &&
            friendly.Elevation == 1 && !friendly.Dashed && colors.Marker(friendly, 4).Outline == colors.GuardOutline,
            "both Guard outlines stay solid even when terrain is blocked");
        check(clear.Elevation == 1 && !clear.Dashed && colors.Marker(clear, 5).Outline == null &&
            view.RadarCounts(5) == (4, 1) && view.RadarCounts(4) == (0, 0) &&
            view.Targeting == 1 && colors.Rings(view, 5) == (colors.InnerAlert, colors.OuterAlert),
            "height alone does not imply cover or change horizontal range, counts or threat evidence");
        view.Begin(11100, 0);
        view.Add(41, 19, 3, 4, 75, true, true, false, false);
        view.Complete(100);
        var next = view.Contacts[0];
        check(next.Elevation == 0 && !next.TerrainBlocked && !next.Dashed && !next.RadarBlocked &&
            colors.Marker(next, 5) == (colors.Threat, true, (uint?)null),
            "the next scan clears both elevation and terrain markers while preserving a live lock");
    }
}
