using System.Numerics;
using LocalToolkit;
using Heal = LocalToolkit.PvpWhiteMageHeal;
using Member = LocalToolkit.PvpWhiteMageHeal.Member;

internal static class WhiteMageHealTests
{
    internal static void Run(Action<bool, string> check)
    {
        static Member Ally(ulong id, float x, int hp, bool ready = true) =>
            new(id, new(x, 0, 0), hp, Math.Abs(x), ready);
        static ulong Pick(ReadOnlySpan<Member> members, ulong preferred = 0, int offset = 0,
            bool clear = true, int hp = 100, bool area = true) =>
            Heal.Select(members, hp, [3083], preferred, 10, offset, (_, _) => clear, area).Id;

        var critical = Ally(1, 13, 20);
        var middle = Ally(2, 22, 85);
        var far = Ally(3, 32, 70, false);
        var nearby = Ally(4, -4, 50);
        Member[] group = [nearby, critical, middle, far];
        check(Heal.CanReceive([]) && !Heal.CanReceive([3086, 1420, 3248]),
            "Cure III excludes passengers from the entire patient list before counting coverage");
        check(Pick(group, area: false) == critical.Id && Pick(group, middle.Id, area: false) == middle.Id,
            "Cure III without area priority keeps manual/lowest HP and tests the selected center's coverage");
        check(Pick([nearby, Ally(5, -3, 65), middle, critical], middle.Id, area: false) == critical.Id,
            "Cure III without area priority excludes a distant center with too few nearby patients");
        check(Pick(group) == middle.Id, "a reachable center covers the critical ally and the patient beyond cast range");
        check(Pick(group, nearby.Id) == nearby.Id, "explicit legal selection wins");
        check(Pick(group, far.Id) == middle.Id, "a non-targetable selection cannot displace a valid center");
        check(Pick(group, offset: -9) == critical.Id, "shorter configured cast range does not expand effect range");
        check(Pick(group, clear: false) == critical.Id, "blocked secondary recipients do not count");
        check(Pick([critical, middle with { Hp = 86 }, far]) == critical.Id,
            "the two-patient exception never permits a center above 85 percent");
        check(Pick([critical, middle, far with { Position = new(32.01f, 0, 0) }]) == critical.Id &&
            Pick([critical, middle, far with { Position = new(22, 10.01f, 0) }]) == critical.Id,
            "the 10m sphere is inclusive and measured from the actual target in three dimensions");
        check(Pick([nearby, Ally(5, -3, 65), middle, critical], middle.Id) == critical.Id,
            "patients near the caster do not qualify a distant selected center");
        check(Pick([nearby, Ally(5, -3, 65), critical]) == critical.Id,
            "a larger healthy cluster never outweighs the lowest reachable HP");
        check(Pick([Ally(6, 10, 60), Ally(7, 11, 35)]) == 7,
            "equal coverage retains the original low-HP tie breaker");
        var mine = new Member(8, Vector3.Zero, 85, 0, true, true);
        check(Pick([mine, Ally(9, -10, 60), Ally(10, 10, 40)], hp: 85) == mine.Id,
            "self can be the best center");
        check(Pick([Ally(11, 30, 70)]) == 11 && Pick([Ally(11, 30.01f, 70)]) == 0 &&
            Pick([Ally(11, 30, 71)]) == 0, "single-patient HP and cast range boundaries");
        check(Pick([Ally(0, 0, 1), Ally(0xE0000000, 0, 1), Ally(12, float.NaN, 1),
            Ally(13, 0, 0), Ally(14, 0, 101)]) == 0, "invalid or dead patients are ignored");
        check(Heal.Select(group, 100, [], 0, 10, 0, static (_, _) => true, true).Id == 0 &&
            Heal.Select(group, 100, [3083, 3054], 0, 10, 0, static (_, _) => true, true).Id == 0,
            "the prepared state and caster restrictions remain mandatory");
        check(PvpHealerSupport.Allow(29224, 100, 75, false, 0, 0, 20, [], []) &&
            !PvpHealerSupport.Allow(29224, 100, 75, false, 0, 0, 20, [3083], []) &&
            PvpHealerSupport.Allow(43255, 100, 55, false, 0, 0, 20, [], []),
            "Cure II and the equipped role heal retain their own gates");
    }
}
