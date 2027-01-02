using LocalToolkit;
using static LocalToolkit.PvpProtectionLog;

internal static class ProtectionLogTests
{
    internal static void Run(Action<bool, string> check)
    {
        const uint shot = 29415, enemy = 987654321;
        var watch = new PvpProtectionLog();
        check(Visible([3054, 3673, 1301, 1302, 3210, 3039, 3180, 3119], false) ==
            (State.Guard | State.WeakGuard | State.Covered | State.Hallowed | State.Phalanx |
             State.HpFloor | State.SkyHigh | State.Sage) &&
            Visible([3119], true) == State.SageCountered && Visible([3118], false) == State.None,
            "Separate active mitigation, immunity, redirection, HP floor and Sage exceptions");
        check(Defensive(29054) && Defensive(29735) && Defensive(29069) && Defensive(29097) &&
            Defensive(29497) && Defensive(29266) && Defensive(29267) && !Defensive(shot),
            "Only known protection actions enter the timeline");
        watch.Track(1000, shot, 0, enemy, false, 19, State.None, "");
        watch.Track(1000, shot, 7, 0, false, 19, State.None, "");
        watch.Track(1000, 29402, 7, enemy, false, 19, State.None, "");
        check(watch.Summary() == "", "Ignore unknown primary, missing sequence and ordinary skill");
        watch.Track(1000, shot, 7, enemy, false, 19, State.None, "敌方极限槽未知");
        watch.Track(1001, shot, 7, enemy, true, 19, State.None, "");
        var request = watch.Pending.Single();
        watch.Receive(new(990, shot, 7, Target: enemy, Damage: 0));
        watch.Receive(new(1100, 29405, 7, Target: enemy, Damage: 0));
        watch.Receive(new(1100, shot, 9, Target: enemy, Damage: 0));
        watch.Receive(new(1100, shot, 0, Target: enemy, Damage: 0));
        check(request.Confirmed == 0 && request.Damage == null, "Unmatched or pre-confirmation events stay unknown");
        watch.Receive(new(1150, shot, 7));
        watch.Receive(new(1150, shot, 7, Target: enemy + 1, Damage: 45000));
        watch.Receive(new(1180, 29069, 0, Source: enemy + 1));
        request.Sample(1180, 20, State.Guard);
        check(request.Confirmed == 1150 && request.Damage == null && request.UsedAt == 0 && request.SeenAt == 0,
            "Confirmation alone, splash and an unrelated job are not primary damage or protection");
        watch.Receive(new(2320, 29069, 0, Source: enemy));
        request.Sample(2340, 19, State.Hallowed);
        watch.Receive(new(2440, shot, 7, Target: enemy, Damage: 0));
        watch.Receive(new(2450, shot, 7, Target: enemy, Damage: 1));
        check(watch.Close(2500, false) == null && watch.Close(2640, false) == request &&
            request.Damage == 0 && !request.Inferred, "Explicit zero is preserved, including across duplicate effects");
        var line = request.Describe("魔弹射手", "骑士", "列阵");
        check(line.Contains("自动提交") && line.Contains("列阵 +1320ms") && line.Contains("神圣领域 +1340ms") &&
            line.Contains("+1440ms") && line.Contains("敌方极限槽未知") && !line.Contains(enemy.ToString()),
            "Anonymous timelines expose receipt times independently from visible statuses");
        check(watch.LogDetail(request, 2700) && !watch.LogDetail(request, 2710), "Rate-limit diagnostic detail");

        watch.Track(5000, shot, 8, enemy, true, 19, State.Guard, "");
        watch.Receive(new(5100, shot, 8));
        watch.Receive(new(6500, shot, 0, Target: enemy, Damage: 0, Global: 51));
        var delayed = watch.Close(6800, false)!;
        check(delayed.Inferred && delayed.Damage == 0 && delayed.Describe("魔弹射手", "骑士", "").Contains("手动/其他请求"),
            "A unique confirmed Spite follow-up can be labelled inferred");

        watch.Track(9000, shot, 9, enemy, false, 19, State.None, "");
        watch.Track(9100, shot, 10, enemy, false, 19, State.None, "");
        watch.Receive(new(9200, shot, 9));
        watch.Receive(new(9900, shot, 0, Target: enemy, Damage: 0, Global: 52));
        check(watch.Pending.All(r => r.Damage == null), "Ambiguous unnumbered damage stays unknown");
        while (watch.Close(10000, true) != null) { }
        var summary = watch.Summary();
        check(summary.Contains("已确认 3") && summary.Contains("未见确认 1") && summary.Contains("首个伤害项为零 1") &&
            summary.Contains("无序号推定为零 1") && summary.Contains("未见匹配伤害项 1"),
            "Unknown, confirmed without damage and explicit zero remain distinct on match end");

        check(Direct(29405) && Direct(29407) && Direct(29415) && !Direct(29409) && !Direct(29412) &&
            !Direct(29549) && !Direct(29130), "Same-action direct hits exclude marks, turrets and channels");
        var results = new PvpProtectionLog();
        foreach (var outcome in new[] { Avoided.Miss, Avoided.FullResist, Avoided.Invulnerable })
        {
            var seq = (ushort)outcome;
            results.Track(12000, 29405, seq, enemy, false, 19, State.None, "");
            results.Receive(new(12100, 29405, seq));
            results.Receive(new(12200, 29405, 0, Target: enemy, Avoid: outcome, Global: (uint)(80 + seq)));
            results.Receive(new(12300, 29405, seq, Target: enemy, Damage: 10000));
            var r = results.Close(12600, false)!;
            check(r.Avoid == outcome && r.Inferred && r.Damage == null, $"{outcome} is terminal and is not zero damage");
        }
        check(results.Summary().Contains("未命中 1，完全抵抗 1，免疫 1") && results.Summary().Contains("首个伤害项为零 0"),
            "Explicit non-damaging effects are distinct from an actual zero damage slot");
        results.Track(15000, 29405, 11, enemy, false, 19, State.None, "");
        results.Receive(new(15100, 29405, 11));
        results.Receive(new(15200, 29405, 0, Target: enemy, Damage: 3, Global: 81));
        results.Receive(new(15300, 29405, 0, Target: enemy, Damage: 3));
        check(results.Pending.Single().Damage == null, "Duplicate or missing global effect IDs cannot infer a hit");
        results.Receive(new(15400, 29405, 0, Target: enemy, Damage: 10000, Avoid: Avoided.FullResist, Global: 99));
        var hit = results.Close(15800, false)!;
        check(hit is { Damage: 10000, Inferred: true, Avoid: Avoided.None },
            "A real Drill hit takes precedence over a resisted secondary effect");
        results.Track(17000, 29405, 15, enemy, false, 19, State.None, "");
        results.Receive(new(17100, 29405, 15));
        results.Receive(new(17200, 29405, 16));
        results.Receive(new(17500, 29405, 0, Target: enemy, Damage: 0, Global: 101));
        check(results.Pending.Single().Damage == null, "Untracked uses block subsequent unnumbered attribution");

        // CN 2026-12-20. Burst #76 granted only a shield. #177 hit two
        // enemies. Use the second as the reference and retain only its slot.
        const uint burst = 29657;
        var area = new PvpProtectionLog();
        area.Track(1000, burst, 76, enemy, false, 39, State.None, "");
        area.Receive(new(1160, burst, 76));
        area.Receive(new(1561, burst, 0, Target: enemy + 1, Global: 301));
        var shield = area.Close(10100, false)!;
        check(shield is { Confirmed: 1160, Damage: null, OutcomeAt: 0 } &&
            shield.Describe("磁暴", "钐镰客", "").Contains("未见参考敌人伤害项"),
            "Burst confirmation and shield alone are neither enemy damage nor explicit zero");
        area.Track(20000, burst, 177, enemy, false, 22, State.None, "");
        area.Receive(new(20094, burst, 177));
        area.Receive(new(20528, burst, 0, Target: enemy + 1, Damage: 11340, Global: 302));
        check(area.Pending.Single().Damage == null, "A splash on another enemy cannot resolve the reference");
        area.Receive(new(20528, burst, 0, Target: enemy, Damage: 13041, Global: 302));
        var second = area.Close(20800, false)!;
        check(second is { Inferred: true, Damage: 13041, OutcomeAt: 20528 } &&
            second.Describe("磁暴", "龙骑士", "").Contains("参考敌人首个伤害回执 13041") &&
            area.Summary().Contains("自身范围技确认 2 次，未见参考敌人匹配项 1 次"),
            "Only the selected reference enemy supplies Burst damage, independent of effect order");

        foreach (var id in new uint[] { 29071, 29072, 29073, 29084, 29736, 41433, 41467, 41437, 41438,
                     29253, 41508, 29527, 29528, 29554, 39173, 39216, 41480, 41481 })
        {
            var direct = new PvpProtectionLog();
            direct.Track(1000, id, 109, enemy, false, 39, State.None, "");
            direct.Receive(new(1900, id, 109));
            direct.Receive(new(2525, id, 0, Target: enemy, Damage: 13725, Global: 310));
            direct.Receive(new(2999, id, 0, Target: enemy, Damage: 5000, Global: 311));
            check(direct.Close(3000, false) is { Inferred: true, Damage: 13725, OutcomeAt: 2525 } &&
                PvpExecution.Estimate(id, [], 0) == 0,
                $"A confirmed direct hit on {id} can be inferred once without opening execution eligibility");
        }
        foreach (var id in new uint[] { 29404, 29409, 29412, 29413, 41470, 29549, 41457, 29673, 29681,
                     29130, 29422, 41464, 41465, 41466, 41964, 41476, 41477, 41511 })
            check(!CanInferFirstHit(id) && !Direct(id), $"No anonymous multihit, echo, pet or detonation for {id}");
    }
}
