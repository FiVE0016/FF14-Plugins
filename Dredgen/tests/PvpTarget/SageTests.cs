using LocalToolkit;
using static LocalToolkit.PvpSagePolicy;

internal static class SageTests
{
    internal static void Run(Action<bool, string> check)
    {
        SageFieldTests.Run(check);
        Span<uint> route = stackalloc uint[8];
        var basic = new Window(0, 0, 0, 0, 1, false, false);
        var n = Order(route, basic, Dosis, Phlegma, Toxikon, true, true);
        check(route[..n].SequenceEqual([Phlegma, Pneuma, Eukrasia, Dosis, Toxikon]),
            "SGE normal attack order keeps a GCD and an oGCD fallback");
        n = Order(route, basic with { Charges = 2 }, Dosis, Phlegma, Toxikon, true, true);
        check(route[0] == Toxikon && n == 5, "SGE full stacks can apply vulnerability early");
        n = Order(route, basic with { Burst = true }, Dosis, Phlegma, Toxikon, true, true);
        check(route[0] == Toxikon && n == 5, "SGE can prepare an exposed target at one charge");
        n = Order(route, basic with { Pressure = true }, Dosis, Phlegma, Toxikon, true, true);
        check(route[0] == Pneuma && n == 5, "SGE defensive pressure prioritizes Pneuma");
        var both = basic with { EukrasiaLeft = 9, ComboLeft = 6, StingLeft = 10 };
        n = Order(route, both, EukrasianDosis, Psyche, ToxikonII, true, true);
        check(route[..n].SequenceEqual([ToxikonII, Psyche, EukrasianDosis, Pneuma]),
            "SGE uses charge-free Toxikon II then Psyche before regular damage");
        n = Order(route, both with { EukrasiaLeft = 1 }, EukrasianDosis, Psyche, ToxikonII, true, true);
        check(route[..n].SequenceEqual([ToxikonII, EukrasianDosis, Psyche, Pneuma]),
            "SGE expiring Eukrasia can win without recasting setup");
        n = Order(route, both with { EukrasiaLeft = 1, ComboLeft = .5f }, EukrasianDosis, Psyche, 0, false, false);
        check(route[..n].SequenceEqual([Psyche, EukrasianDosis]), "SGE earlier expiring combo wins");
        n = Order(route, both with { ComboLeft = .45f }, Dosis, Psyche, ToxikonII, false, false);
        check(route[..n].SequenceEqual([Psyche, ToxikonII]), "SGE protects the last instant of a combo before weaving");
        n = Order(route, both, Dosis, 0, Toxikon, true, false);
        check(n == 0, "SGE waits through stale base forms without inventing transformations");
        n = Order(route, basic, 1000000, 29266, 24285, false, false);
        check(n == 0, "SGE rejects unrelated, virtual and PvE returns");
        n = Order(route, basic with { Gcd = 1 }, Dosis, Phlegma, Toxikon, true, true);
        check(route[..n].SequenceEqual([Toxikon]), "SGE weaves during a real GCD window");
        n = Order(route, basic with { Gcd = .3f }, Dosis, Phlegma, Toxikon, true, true);
        check(n == 0, "SGE does not clip for ordinary Toxikon");
        n = Order(route, basic with { Gcd = .3f, StingLeft = .5f }, Dosis, Phlegma, ToxikonII, true, true);
        check(route[..n].SequenceEqual([ToxikonII]), "SGE can spend imminent Addersting before it disappears");
        check(Parent(EukrasianDosis) == Dosis && Parent(Psyche) == Phlegma &&
            Parent(ToxikonII) == Toxikon && Parent(Kardia) == Kardia, "SGE real parent recheck at submission");
        check(!Allowed(Eukrasia, true, false, true, true, true, true) &&
            !Allowed(EukrasianDosis, true, false, true, true, true, true) &&
            Allowed(Dosis, false, false, false, false, false, false), "SGE Eukrasia switch preserves the basic attack");
        check(!Allowed(Toxikon, true, true, false, true, true, true) &&
            !Allowed(ToxikonII, true, true, false, true, true, true) &&
            !Allowed(ToxikonII, false, true, true, true, true, true), "SGE Toxikon and its replacement respect both switches");
        check(!Allowed(Phlegma, true, true, true, false, true, true) &&
            !Allowed(Psyche, true, true, true, false, true, true) &&
            !Allowed(Pneuma, true, true, true, true, false, true) &&
            !Allowed(Kardia, true, true, true, true, true, false) &&
            !Allowed(Kardia, false, true, true, true, true, true), "SGE Phlegma, Pneuma and Kardia switch gates");
        check(Prepare(0, false) && Prepare(2.5f, false) && !Prepare(8, false) && Prepare(8, true),
            "SGE a healthy own DoT waits unless the linked ally needs a shield");
        check(SpendToxikon(0, false) && SpendToxikon(1, false) && !SpendToxikon(6, false) && SpendToxikon(6, true),
            "SGE no accidental second stack on a fresh debuff, preserve lethal exception");
        check(!Stable(1000, 1000) && !Stable(1119, 1000) && Stable(1120, 1000) && Stable(1, 0),
            "SGE brief stop is not a reliable hardcast window");
        KardiaTests(check);
    }

    private static void KardiaTests(Action<bool, string> check)
    {
        var self = new Recipient(1, 100, true, false, true, false, Link.None);
        var ally = new Recipient(2, 61, false, true, true, false, Link.None);
        var other = ally with { Id = 3, Hp = 50 };
        var current = self with { Mark = Link.Mine };
        var weak = ally with { Hp = 32 };
        var selected = ally with { Selected = true };
        static ulong Pick(ReadOnlySpan<Recipient> list, long age = 3000, bool linked = true,
            bool fight = true, bool duel = false) => SelectLink(list, linked, fight, duel, age).Id;

        check(KardiaRecastMs == 1000 && Source(11, 11) == Link.Mine && Source(11, 12) == Link.Other &&
            Source(11, 0) == Link.Unknown && Source(11, 0xE0000000) == Link.Unknown,
            "SGE native one-second recast and precise source matching");
        check(Pick([self, ally, other], linked: false) == other.Id &&
            Pick([current, ally, other]) == other.Id && Pick([other, current, ally]) == other.Id,
            "SGE choose lowest HP among valid party members even with 2871 and own 2872 on self");
        check(Pick([current, selected, other]) == ally.Id && Pick([current, selected with { Hp = 100 }, other]) == other.Id,
            "SGE wounded selected member wins, full selected member does not");
        check(Pick([current, selected with { Ready = false }, other]) == other.Id &&
            Pick([current, selected with { Hp = 0 }, other]) == other.Id &&
            Pick([current, selected with { Party = false }, other]) == other.Id,
            "SGE blocked, dead and alliance selections fall back to the party");
        check(Pick([current, weak with { Mark = Link.Other }, other]) == other.Id &&
            Pick([current, weak with { Mark = Link.Unknown }, other]) == other.Id &&
            Pick([current, weak with { Ready = false }]) == 0,
            "SGE skips another Sage's link, unknown sources and unreachable recipients");
        check(Pick([current, weak], 999) == 0 && Pick([current, weak], 1000) == weak.Id &&
            Pick([current, selected], 1000) == selected.Id, "SGE emergency and explicit transfers after actual recast");
        check(Pick([current with { Hp = 70 }, ally], 2199) == 0 &&
            Pick([current with { Hp = 70 }, ally], 2200) == ally.Id &&
            Pick([current, ally], 1000) == ally.Id,
            "SGE stable ordinary change, prompt large drop without twelve-second cooldown");
        check(Pick([current with { Hp = 67 }, ally]) == 0 &&
            Pick([current with { Hp = 34 }, weak]) == 0 &&
            Pick([current with { Hp = 35 }, weak], 1000) == weak.Id, "SGE anti-flap hysteresis also covers critical ties");
        check(Pick([self with { Hp = 25 }, ally with { Mark = Link.Mine }], 1000) == self.Id &&
            Pick([self, ally with { Mark = Link.Mine }]) == 0 &&
            Pick([self, ally with { Hp = 100, Mark = Link.Mine }]) == 0,
            "SGE can rescue self, never reclaims an ally's link merely at full HP");
        check(Pick([self, other with { Mark = Link.Mine }, selected with { Hp = 90 }]) == selected.Id &&
            Pick([self with { Hp = 10 }, selected with { Mark = Link.Mine }]) == 0,
            "SGE preserves an explicitly selected injured holder");
        check(Pick([self, other], linked: false, fight: false) == 0 &&
            Pick([self, weak], linked: false, duel: true) == self.Id &&
            Pick([current, weak], duel: true) == 0, "SGE practice has no party aid and duels are self-only");
        check(Pick([self, ally with { Hp = 100 }]) == 0 && Pick([self, weak]) == weak.Id,
            "SGE avoids reclaiming an unseen link when healthy, can reassign to a casualty");
    }
}
