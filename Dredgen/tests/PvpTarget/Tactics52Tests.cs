using System.Numerics;
using LocalToolkit;
using D = LocalToolkit.PvpDisplacementPolicy;
using V = LocalToolkit.PvpThreatView;
using Kind = LocalToolkit.PvpDisplacementKind;
using Rank = LocalToolkit.PvpTargetPolicy.Rank;

internal static class Tactics52Tests
{
    internal static void Run(Action<bool, string> check)
    {
        var v = new V();
        var all = new V.Options(false, false, true, true, false);
        v.Begin(1000, 1, 24, 5, all);
        v.Add(2, 31, false, 5, 12, false, false, default, 0);
        v.Add(3, 31, false, 5, 14, false, false, default, 0);
        for (uint i = 5; i <= 10; ++i) v.Add(i, 24, true, 1, 4, false, false, default, 0);
        v.Complete();
        check(v.LockCount == 9 && v.Links.Length == 4 && v.IncomingGroups == 0, "two faint locks per side, counts retained");
        v.Begin(1100, 1, 24, 5, all);
        v.Add(2, 31, false, 5, 12, false, false, default, 0);
        v.Add(3, 31, false, 5, 14, false, false, default, 0);
        for (uint i = 5; i <= 10; ++i)
        {
            v.Add(i, 24, true, 1, 4, false, false, default, 0);
            if (i < 10) v.Effect(1090, i, 0, 0, i < 8 ? 1u : 2u);
        }
        v.Complete();
        check(v.IncomingGroups == 2 && v.Links.Length == 4 && v.Links[1] is { Hit:true, Target:0 } &&
            v.Links[2] is { Hit:true, Target:0 } && v.Links[3] is { Hit:true, Target:2 },
            "do not crowd out the teammate when three players hit self");
        var audit = new PvpTargetPolicy.ThreatAudit();
        var first = new Rank(30100, false, 8, 2);
        var second = new Rank(31900, false, 9, 7) { Threat = 2 };
        audit.Consider(first, 31, true, true);
        audit.Consider(second, 25, true, true);
        check(audit.Changed(second, true) && audit.BaselineJob == 31, "same band, different winner");
        check(!audit.Changed(second with { Current = true }, true) &&
            !audit.Changed(second with { Lethal = true }, true), "independent priority is not a threat switch");
        audit.Consider(first with { Hp = 30050 }, 24, true, false);
        check(!audit.Changed(second, true), "unknown sight must never be logged as an eligible alternative");

        // BMR 18:16:06.309 WHM #391. Positions relative to the player.
        PvpEngagePressure pressure = default;
        var scene = new PvpAwareness();
        scene.Begin(2000, 0);
        scene.Add(2, 32, .28f, 1.42f, 100, true, true, false, false);
        scene.Add(5, 27, -5.2f, -5.35f, 66, true, true, false, false);
        scene.Add(8, 24, -3.2f, -4.28f, 100, true, false, false, false);
        var end = new Vector2(-5.2f, -5.35f);
        pressure.Observe(1300, false, 3, 3);
        check(!pressure.Active(1300), "no observed guard");
        pressure.Observe(1400, true, 3, 3);
        pressure.Observe(1650, false, 2, 0);
        pressure.Observe(1900, false, 2, 0);
        check(pressure.Hold(2000, 29229, 6.46f, default, end, 5, scene.Contacts, out var here, out var there)
            && here.Enemies == 1 && there.Enemies == 2, "post-guard dive into two opponents");
        check(!pressure.Hold(2000, 29229, 5, default, end, 5, scene.Contacts, out _, out _) &&
            !pressure.Hold(2000, 29399, 6.5f, default, end, 5, scene.Contacts, out _, out _) &&
            !pressure.Hold(2000, 29515, 6.5f, default, end, 5, scene.Contacts, out _, out _) &&
            !pressure.Hold(2000, 29229, 6.5f, default, end, 6, scene.Contacts, out _, out _), "close, retreat, LB and absent target exempt");
        foreach (uint pursuit in new uint[] { 29430, 29484, 29513, 29550, 29660, 39184 })
            check(pressure.Hold(2000, pursuit, 6.46f, default, end, 5, scene.Contacts, out _, out _),
                $"check the projected pursuit landing after Guard {pursuit}");
        scene.Add(13, 23, -14, -14, 20, true, false, false, false);
        check(pressure.Hold(2000, 29430, 19, default, end, 13, scene.Contacts, out _, out var shortStep) &&
            shortStep.Enemies == 2 &&
            !pressure.Hold(2000, 29065, 19, default, end, 13, scene.Contacts, out _, out _),
            "a partial dash can land in a pack even if the victim is still farther than five meters away");
        scene.Add(4, 20, -8, -8, 100, false, false, false, false);
        check(!pressure.Hold(2000, 29229, 6.46f, default, end, 5, scene.Contacts, out _, out _), "no worse supported landing");
        for (var t = 2000; t <= 2600; t += 100) pressure.Observe(t, false, 4, 0);
        check(!pressure.Active(2600), "locks alone cannot renew engagement hold");
        pressure.Observe(3100, false, 3, 3);
        check(!pressure.Active(3100), "discard stale observations");

        foreach (uint id in new uint[] { 29065, 29079, 29084, 29092, 29123, 29229, 29485, 29493,
            29510, 29515, 29516, 29532, 29537, 29667, 29699, 29707, 39190 })
            check(D.ObjectiveAllows(id, false) && !D.ObjectiveAllows(id, true) &&
                !D.ObjectiveAllows(id, true, true, Kind.Enemy) && !D.ObjectiveAllows(id, true, true, Kind.Backstep),
                $"no objective attack movement {id}");
        foreach (uint id in new uint[] { 29066, 29484, 29261, 29660, 39184, 29430, 29550, 39210, 41506,
            29494, 29513, 29551, 41507 })
        {
            var kind = PvpDisplacementCatalog.Get(id).Kind;
            check(!D.ObjectiveAllows(id, true) && !D.ObjectiveAllows(id, true, true, Kind.Protect) &&
                D.ObjectiveAllows(id, true, true, kind == Kind.Protect ? Kind.Ally : kind), $"escape purpose only {id}");
        }
        check(D.ObjectiveAllows(29223, true) && !D.ObjectiveAllows(0, true, affectsPosition:true),
            "nonmovement separated from unknown position changes");
        foreach (uint id in new uint[] {29399, 29700})
        {
            check(!D.ObjectiveAllows(id, true) && D.ObjectiveAllows(id, false) &&
                !D.ObjectiveAllows(id, true, false, Kind.Backstep) && !D.ObjectiveAllows(id, true, true, Kind.Enemy) &&
                !D.ObjectiveAllows(id, true, true, Kind.Backward) && D.ObjectiveAllows(id, true, true, Kind.Backstep),
                $"targeted backstep requires its own escape purpose on objectives {id}");
            check(D.Backstep(id, default, new(1,0,0), out var landing) &&
                landing == new Vector3(id == 29399 ? -10 : -15, 0, 0) &&
                D.Safer(default, landing, [new(1,0,0)]) && !D.Safer(default, landing, [new(1,0,0), landing]) &&
                !D.Backstep(id, default, default, out _), $"backstep distance, direction and landing safety {id}");
        }
    }
}
