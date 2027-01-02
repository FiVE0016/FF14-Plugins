using LocalToolkit;
using Reply = LocalToolkit.PvpMatchStats.Reply;

internal static class DancerReceiptTests
{
    internal static void Run(Action<bool, string> check)
    {
        const uint start = 29422, end = 29470;
        static PvpMatchStats Confirm(uint action)
        {
            var ledger = new PvpMatchStats();
            ledger.Submit(900, action, 42, true);
            ledger.Receive(new(1000, action, 42));
            return ledger;
        }

        // CN 1033, first match. The application and the end marker both
        // arrive separately from the numbered confirmations.
        var s = Confirm(start);
        var hit = new Reply(1045, 29558, 0, Hits: 1, Damage: 4500, Global: 0x1DDA);
        check(s.Receive(hit) && !s.Receive(hit) &&
            s.LastAttribution == null && !s.Receive(new(1130, start, 0, Global: 0x1DDD)),
            "刃舞首跳仅计一次，后续状态包不再确认");
        check(s.Receive(hit with { At = 2020, Global = 0x1DEC }) &&
            s.Receive(hit with { At = 3004, Global = 0x1E01, Damage = 4725 }) &&
            s.LastAttribution is { Parent: start, Sequence: 42, Delay: 2104 } &&
            s.Rows[start] is { Attempts: 1, Confirmed: 1, Hits: 3, Damage: 13725 },
            "刃舞连续三跳均回记起手，无序号效果不追加请求和确认");
        s.Submit(3123, end, 43, true);
        check(!s.Receive(new(3223, 29426, 0, Global: 0x1E05)) && s.Receive(new(3223, end, 43)) &&
            !s.Receive(new(3356, end, 0, Global: 0x1E07)) &&
            !s.Receive(hit with { At = 3400, Global = 9 }), "收招切断持续伤害，标记空包不消费终结");
        var final = new Reply(4114, 29426, 0, Hits: 3, Damage: 33000, Global: 0x1E0F);
        check(s.Receive(final) && s.LastAttribution is { Parent: end, Sequence: 43, Delay: 991 } &&
            !s.Receive(final with { Global = 10 }) && s.Rows[end] is { Confirmed: 1, Hits: 3, Damage: 33000 } &&
            s.Rows.Count == 2 && s.SpecialText.Contains("无序号推定") && s.SpecialText.Contains("不补游戏确认"),
            "刃舞·终多目标按整包一次计入，注明无序号推定");

        foreach (uint id in new uint[] { 29558, 29423, 29424, 29425, 29426, 29427 })
        {
            var parent = id == 29558 ? start : end;
            var h = hit with { Action = id, At = 1890 };
            var a = Confirm(parent);
            check(!a.Receive(h with { OwnedPet = true }) && !a.Receive(h with { OwnedTurret = true }) &&
                !a.Receive(h with { Sequence = 8 }) && !a.Receive(h with { Error = 562 }) &&
                !a.Receive(h with { Global = 0 }) && !a.Receive(h with { Damage = 0 }) &&
                !a.Receive(h with { Hits = 0 }) && a.Receive(h) && !a.Receive(h) &&
                a.Rows[parent] is { Confirmed: 1, Hits: 1, Damage: 4500 }, $"刃舞 {id} 排除异源、错序、零伤和重复事件");
            var b = Confirm(parent);
            check(!b.Receive(h with { At = 999 }) && !b.Receive(h with { At = id == 29558 ? 4001 : 2501 }),
                $"刃舞 {id} 不跨确认时间窗口");
            var c = Confirm(parent);
            check(!c.Receive(new(1100, parent, 43)) && !c.Receive(h), $"刃舞 {id} 手动同招抢占");
            var d = Confirm(parent);
            check(!d.Receive(new(1100, parent == start ? end : start, 43)) && !d.Receive(h),
                $"刃舞 {id} 手动切换阶段后旧效果不归属");
            var pending = new PvpMatchStats();
            pending.Submit(800, parent, 42, true);
            check(!pending.Receive(h) && pending.Rows[parent] is { Unknown: 1, Damage: 0 } &&
                pending.Receive(new(1950, parent, 42, Error: 562)) && !pending.Receive(h with { At = 2840 }),
                $"刃舞 {id} 拒绝与待确认不推定");
        }
        var stale = new PvpMatchStats();
        stale.Submit(800, start, 42, true);
        check(!stale.Receive(new(900, start, 44)) && stale.Receive(new(1000, start, 42)) &&
            !stale.Receive(hit), "手动抢占后迟到的自动确认不恢复旧归属");
        check(!Confirm(start).Receive(final with { At = 1890 }) &&
            !Confirm(end).Receive(final with { At = 1000 }), "无终结确认或同帧伤害均不推测自然收招");
    }
}
