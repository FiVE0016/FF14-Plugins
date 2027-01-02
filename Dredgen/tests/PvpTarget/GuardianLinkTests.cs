using System.Numerics;
using LocalToolkit;
using Link = LocalToolkit.PvpGuardianLink;
using Pld = LocalToolkit.PvpPaladinPolicy;

internal static class GuardianLinkTests
{
    internal static void Run(Action<bool, string> check)
    {
        const uint self = 10, other = 11, ally = 12;
        var protectedAlly = new Link.Partner(ally, self, true, Vector3.Zero);
        var foreign = protectedAlly with { Id = 13, Source = other };
        var active = Link.Resolve(self, false, true, self, [foreign, protectedAlly]);
        var safe = new Vector3(6, 0, 8);
        var far = new Vector3(14, 0, 0);
        bool Pass(Link link) => link.Allows(Vector3.Zero, safe, 1);
        check(Link.Protecting == 1300 && Link.Protected == 1301 && Link.MaxDistance == 10,
            "CN Guardian paired statuses and link range");
        check(Link.RescueTargets(0, false, ally) == (0UL, (ulong)ally) &&
            Link.RescueTargets(other, true, ally) == (0UL, (ulong)ally) &&
            Link.RescueTargets(other, false, ally) == ((ulong)other, 0UL),
            "Guardian prefers focus without replacing an explicitly selected ally");
        check(Link.RescueTargets(0, false, 0xE0000000) == (0UL, 0UL) &&
            Link.RescueTargets(0xE0000000, false, ally) == (0UL, (ulong)ally),
            "empty focus falls back to normal party ranking");
        check(Link.Applies(Pld.Job, Pld.Intervene, true) && !Link.Applies(Pld.Job, Pld.Intervene, false),
            "only automatically chosen PLD attacks, not a manual Intervene");
        check(!Link.Applies(Pld.Job, Pld.Guardian, true) && !Link.Applies(Pld.Job, Pld.Holy, true) &&
            !Link.Applies(21, 29079, true), "no change to aid, retreat, ranged damage or other jobs");
        check(!Link.Resolve(self, false, false, 0, [foreign]).Required, "no active Guardian, unrestricted");
        check(!Pass(Link.Resolve(self, false, false, 0, [protectedAlly])),
            "own partner status alone holds the dash after the request window");
        check(!Link.Resolve(self, false, false, 0, []).Required, "both ends gone restores normal attacks");
        check(active.Required && active.Recipient == ally && Pass(active), "exactly 10 m and only the local PLD's partner");
        check(!active.Allows(Vector3.Zero, new Vector3(10.01f, 0, 0), 1),
            "do not subtract the enemy hitbox from the link distance");
        check(!active.Allows(Vector3.Zero, new Vector3(9, 5, 0), 1), "vertical separation counts");
        check(active.Allows(Vector3.Zero, Vector3.Zero, 0), "coincident origin and landing");
        check(!active.Allows(far, new Vector3(9.5f, 0, 0), 1), "contact endpoint can still be outside");
        check(active.Allows(far, new Vector3(8, 0, 0), 1), "allow inward dash if both endpoints are inside");
        check(!Pass(Link.Resolve(self, false, true, self, [])), "lost partner blocks attacks");
        check(!Pass(Link.Resolve(self, false, true, self, [foreign])), "another PLD's link never counts");
        check(!Pass(Link.Resolve(self, false, true, other, [protectedAlly])), "reject mismatched owner");
        check(!Pass(Link.Resolve(self, false, true, self, [protectedAlly with { Alive = false }])), "dead partner");
        check(!Pass(Link.Resolve(self, false, true, self, [protectedAlly, protectedAlly with { Id = 13 }])),
            "ambiguous partners block a dash");
        check(!Pass(Link.Resolve(self, false, true, self, [protectedAlly with { Position = new(float.NaN,0,0) }])) &&
            !active.Allows(new(float.NaN,0,0), safe, 1) && !active.Allows(Vector3.Zero, safe, float.NaN),
            "invalid geometry cannot confirm a safe landing");
        var moved = Link.Resolve(self, false, true, self, [protectedAlly with { Position = new(-2, 0, 0) }]);
        check(Pass(active) && !Pass(moved), "submission recheck observes a partner moving after selection");
        var request = new Link.Request(self, 1138, 100);
        check(request.Pending(self, 1138, 1599) && !request.Pending(self, 1138, 1600) &&
            !request.Pending(other, 1138, 100) && !request.Pending(self, 250, 101),
            "pending protection is bounded by time, character and territory");
        check(!Pass(Link.Resolve(self, true, false, 0, [])) &&
            Pass(Link.Resolve(self, true, true, self, [protectedAlly])),
            "an outgoing Guardian request holds offensive dashes until statuses arrive");
        check(Link.Resolve(self, false, false, 0, []).Allows(Vector3.Zero, far, 1),
            "expired link no longer restricts offensive dashes");
    }
}
