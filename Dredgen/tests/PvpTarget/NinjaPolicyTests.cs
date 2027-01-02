using static LocalToolkit.PvpNinjaPolicy;

internal static class NinjaPolicyTests
{
    internal static void Run(Action<bool, string> check)
    {
        var normal = new Buttons(Spinning, Shuriken, Mudra, Dokumori, Bunshin, Shukuchi);
        var signed = new Buttons(Raiju, Hyosho, Meisui, Katon, Huton, Doton);
        var far = new Window(100, false, false, true, true, true, true, 1);
        var close = far with { InMelee = true };
        uint[] Plan(Buttons b, Window w, params uint[] effects)
        {
            Span<uint> output = stackalloc uint[12];
            var count = Order(output, effects, w, b);
            return output[..count].ToArray();
        }
        foreach (var (spell, status, parent) in new (uint, uint, uint)[]
        {
            (Katon, 3193, Dokumori), (Hyosho, 3194, Shuriken), (Raiju, 3195, 0),
            (Huton, 3196, Bunshin), (Doton, 3197, Shukuchi), (Meisui, 3198, Mudra)
        })
        {
            check(Button(spell) == parent && Lockout(spell) == status &&
                !Available(spell, []) && Available(spell, [ThreeMudra]) &&
                !Available(spell, [ThreeMudra, status]), $"NIN live replacement and lockout {spell}");
        }
        check(!Available(Mudra, [ThreeMudra]) && !Available(Shuriken, [ThreeMudra]) &&
            !Available(Dokumori, [ThreeMudra]) && !Available(Bunshin, [ThreeMudra]) &&
            !Available(Huton, [ThreeMudra, HutonShield]) && !Available(Doton, [ThreeMudra, DotonField]),
            "NIN never starts again inside a mudra or refreshes an existing shield or area");
        check(ResolveCombo(Gust, Gust, Raiju, [ThreeMudra]) == Raiju &&
            ResolveCombo(Gust, Gust, Fleeting, [FleetingReady]) == Fleeting &&
            ResolveCombo(Gust, Gust, Zesho, [ZeshoReady]) == Zesho &&
            ResolveCombo(Aeolian, Assassinate, Spinning, [Hidden]) == Assassinate &&
            ResolveCombo(Gust, Gust, Spinning, []) == Gust &&
            ResolveCombo(Aeolian, Aeolian, Raiju, [ThreeMudra, 3195]) == 0 &&
            ResolveCombo(Spinning, Spinning, Spinning, [ThreeMudra]) == 0 &&
            ResolveCombo(Spinning, Zesho, Zesho, []) == 0, "NIN resolve actual combo and opener without inventing transformations");

        // Both matches saw more than ten casts of Raiju, but just one Hyosho.
        // The ranged single target still needs a legal cast after the group check.
        var ranged = Plan(signed, far, ThreeMudra);
        check(ranged.SequenceEqual(new[] { Katon, Hyosho, Raiju }) && !Area(Katon, 1, false) &&
            ranged.First(id => id != Katon) == Hyosho &&
            Plan(signed, far with { Charges = 0, Dash = false }, ThreeMudra, 3193).SequenceEqual(new[] { Hyosho }),
            "NIN Hyosho before gap closer on one target independent of base shuriken charges");
        check(Plan(signed, far, ThreeMudra, 3194).SequenceEqual(new[] { Katon, Raiju }) &&
            Plan(signed, far, ThreeMudra, 3195).SequenceEqual(new[] { Katon, Hyosho }) &&
            Plan(signed with { Combo = Fleeting }, far, ThreeMudra, FleetingReady, 3195)[0] == Fleeting,
            "NIN blocked spell falls back, already unlocked Raiju follow-up remains usable");
        check(Plan(signed with { Throw = Shuriken }, far with { Dash = false }, ThreeMudra, 3193).Length == 0 &&
            Plan(normal, far, ThreeMudra).Length == 0 && !Plan(signed, close, ThreeMudra).Contains(Meisui),
            "NIN stale hotbars do not force spells, move or route a party heal as an attack");
        check(Shield(55, false) && !Shield(56, false) && Shield(70, true) && !Shield(71, true) &&
            !Shield(0, true) && Plan(signed, close with { Hp = 55 }, ThreeMudra)[0] == Huton &&
            Plan(signed, close with { Focused = true, Hp = 68 }, ThreeMudra, 3196)[0] == Doton &&
            !Plan(signed, close, ThreeMudra, 3197).Contains(Doton) &&
            Area(Doton, 2, false) && !Area(Doton, 1, false) && !Area(Katon, 4, true) && Area(Katon, 2, false),
            "NIN pressure recovery, real area contacts and no fresh DoT overwrite");
        check(Plan(normal, far, 3194).Contains(Mudra) == false &&
            Plan(normal, far with { Alternate = true }, 3194).Contains(Mudra) &&
            !Plan(normal, far with { InReach = false }).Contains(Mudra) &&
            !Plan(normal, far with { CanWeave = false }).Contains(Mudra) &&
            !Plan(normal, far with { Abilities = false }).Contains(Mudra),
            "NIN do not spend mudra with no alternate, no target, late weave or abilities disabled");
        var basic = close with { Abilities = false };
        check(Plan(normal, basic).SequenceEqual(new[] { Spinning, Shuriken }) &&
            Plan(normal, basic with { Charges = 3 })[0] == Shuriken &&
            Plan(normal with { Combo = Gust }, basic with { Charges = 3 })[0] == Gust &&
            Plan(normal with { Combo = Aeolian }, basic)[0] == Aeolian &&
            Plan(normal, basic with { InMelee = false }).SequenceEqual(new[] { Shuriken }),
            "NIN preserve melee chain with an available ranged fallback and spend capped throws");
        check(Plan(normal with { Combo = Assassinate }, close, Hidden)[0] == Assassinate &&
            Plan(normal with { Combo = Zesho }, close, ZeshoReady)[0] == Zesho &&
            !Plan(normal with { Combo = Fleeting }, far, FleetingReady).Contains(Mudra) &&
            !Plan(normal with { Combo = Fleeting }, far with { Dash = false }, FleetingReady).Contains(Fleeting) &&
            !Plan(normal, close, 2010).Contains(Bunshin),
            "NIN keep unlocked skills and respect disabled gap closers and active clones");
    }
}
