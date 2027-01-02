using LocalToolkit;
using static LocalToolkit.PvpMatchStats;

internal static class Post35StatsTests
{
    internal static void Run(Action<bool, string> check)
    {
        var stats = new PvpMatchStats();
        check(ScaleHealing(4, 9450, 0, 0x80) == 9450 && ScaleHealing(4, 10, 1, 0xC0) == 65546 &&
            ScaleHealing(4, 5000, 0, 0) == 0 && ScaleHealing(3, 4400, 0, 0xA0) == 0,
            "蛇鳞击只统计源侧回复，排除反伤和非源侧治疗");
        void Burst(long at, uint seq, uint global, int delay, int hits, int damage, int heal)
        {
            stats.Submit(at, 39186, seq, true);
            check(!stats.Receive(new(at + 90, 39188, 0, Global: global - 1, SelfMarker: true)),
                "蛇鳞击自身空回执不能视为游戏确认或伤害");
            var e = new Reply(at + delay, 39188, 0, Hits: hits, Damage: damage, Global: global, SourceHeal: heal);
            check(stats.Receive(e) && stats.LastAttribution?.Sequence == seq && !stats.Receive(e) &&
                !stats.Receive(e with { Global = global + 1 }), "同次蛇鳞击的效果只记一次");
        }
        Burst(1000, 2762, 935, 901, 2, 31500, 15750);
        Burst(11000, 3068, 4023, 1109, 1, 5200, 2600);
        Burst(21000, 3078, 4166, 903, 2, 28200, 14100);
        Burst(31000, 3147, 5473, 866, 1, 18000, 9000);
        check(stats.Rows[39186] is { Attempts: 4, Confirmed: 0, Unknown: 4, Hits: 6, Damage: 82900 } &&
            stats.SpecialText.Contains("推定 4 次") && stats.SpecialText.Contains($"{41450:N0}"),
            "两场蛇鳞击合并 82900 伤害，41450 回复，保留 4 次未确认");
        var marker = new Reply(1100, 39187, 0, Global: 20, SelfMarker: true);
        var hit = new Reply(1900, 39187, 0, Hits: 1, Damage: 12000, Global: 21, SourceHeal: 6000);
        stats = new();
        stats.Receive(marker);
        check(!stats.Receive(hit), "自然到期的蛇鳞不归给自动操作");
        stats.Submit(1000, 39186, 81, true);
        check(!stats.Receive(hit), "缺少对应的空包时不归属蛇鳞击");
        stats.Receive(marker with { Global = 22 });
        check(!stats.Receive(hit with { OwnedPet = true }) && !stats.Receive(hit with { Action = 39188 }) &&
            !stats.Receive(hit with { Global = 0 }) && stats.Receive(hit), "同一分支、本人且全局编号有效才推定蛇鳞击");
        stats = new();
        stats.Submit(1000, 39186, 0, true);
        stats.Receive(marker);
        check(!stats.Receive(hit), "没有请求编号的本地受理不推定");
        stats = new();
        stats.Submit(1000, 39186, 81, true);
        stats.Receive(marker);
        check(!stats.Receive(hit with { At = 2700 }), "超过分支时窗的伤害不回填");
        stats = new();
        stats.Submit(1000, 39186, 81, true);
        stats.Submit(1030, 39186, 82, true);
        stats.Receive(marker);
        check(!stats.Receive(hit), "多个可能的蛇鳞击请求不归属");
        stats = new();
        stats.Submit(1000, 39186, 81, true);
        stats.Receive(marker);
        stats.Receive(new(1200, 39186, 81, 579));
        check(!stats.Receive(hit), "被拒绝的蛇鳞击不归属");

        stats = new();
        stats.Submit(1000, 29514, 3355, true);
        var hollow = new Reply(3364, 29559, 0, Hits: 1, Damage: 3000, Global: 9291);
        check(!stats.Receive(hollow), "没有编号确认的土遁不回填");
        stats.Receive(new(1100, 29514, 3355));
        stats.Receive(new(2385, 29514, 0, Global: 9280));
        check(!stats.Receive(hollow with { Hits = 0, Damage = 0 }) && !stats.Receive(hollow with { OwnedPet = true }) &&
            !stats.Receive(hollow with { Sequence = 3355 }) && stats.Receive(hollow) && !stats.Receive(hollow) &&
            stats.Receive(hollow with { At = 5372, Global = 9313, Hits = 2, Damage = 6600 }) &&
            !stats.Receive(hollow with { At = 12386, Global = 9400 }), "幻影野槌按土遁窗口逐包去重");
        stats.Submit(16000, 29514, 3492, true);
        stats.Receive(new(16150, 29514, 3492));
        stats.Receive(hollow with { At = 18009, Global = 9140, Damage = 3960 });
        check(stats.Rows[29514] is { Attempts: 2, Confirmed: 2, Hits: 4, Damage: 13560 } &&
            !stats.Rows.ContainsKey(29559), "两场幻影野槌追加 4 人次 13560，不增尝试和确认");
        stats.Receive(new(19000, 29514, 3502));
        check(!stats.Receive(hollow with { At = 20000, Global = 9500 }), "未跟踪的新土遁使旧窗口失效");
        stats.Submit(22000, 41476, 3503, true);
        stats.Receive(new(22100, 41476, 3503));
        check(stats.Receive(hollow with { Action = 41477, At = 24200, Global = 9700 }) &&
            stats.Rows[41476].Damage == 3000, "烈火环独立附伤窗口");

        stats = new();
        check(NinjaSlot(61, 0) == NinjaEffect.Execute && NinjaSlot(61, 0x80) == NinjaEffect.None &&
            NinjaSlot(1, 0) == NinjaEffect.Miss && NinjaSlot(3, 0) == NinjaEffect.Damage,
            "星遁天诛效果 61、普通伤害、未命中与源侧效果分离");
        void Ninja(long at, uint id, uint seq, uint global, NinjaEffect outcome)
        {
            stats.Submit(at, id, seq, true, new(42, 20, 0, default, default));
            stats.Receive(new(at + 100, id, seq, EffectTarget: 42));
            check(stats.NinjaReceipt == (42u, seq), "确认快照关联原目标和请求");
            var damage = outcome == NinjaEffect.Damage;
            var e = new Reply(at + 1480, id, 0, Hits: damage ? 1 : 0, Damage: damage ? 11880 : 0,
                Global: global, Ninja: outcome, EffectTarget: 42);
            check(!stats.Receive(e with { EffectTarget = 43 }) && stats.NinjaReceipt == null &&
                !stats.Receive(e with { Global = 0 }) && stats.Receive(e) && stats.NinjaReceipt == (42u, seq) &&
                !stats.Receive(e) && stats.NinjaReceipt == null, "星遁天诛在同目标、同技能窗口匹配一次");
        }
        Ninja(1000, 29515, 3214, 6785, NinjaEffect.Miss);
        stats.Submit(5000, 29516, 3222, true);
        stats.Receive(new(5100, 29516, 3222, 579));
        Ninja(11000, 29515, 3275, 8012, NinjaEffect.Execute);
        Ninja(16000, 29516, 3280, 8098, NinjaEffect.Execute);
        Ninja(21000, 29515, 3344, 9171, NinjaEffect.Miss);
        Ninja(31000, 29515, 3428, 7866, NinjaEffect.Damage);
        Ninja(41000, 29515, 3523, 9597, NinjaEffect.Execute);
        check(stats.Rows[29515] is { Confirmed: 5, Hits: 1, Damage: 11880 } &&
            stats.Rows[29516] is { Confirmed: 1, ServerRejects: 1, Hits: 0, Damage: 0 } &&
            stats.SpecialText.Contains("处决效果 3，普通伤害项 1，未命中 2"), "忍者处决与未命中不计伤害、命中或击杀");
        stats = new();
        var execution = new Reply(2480, 29515, 0, Global: 5000, Ninja: NinjaEffect.Execute, EffectTarget: 42);
        stats.Submit(1000, 29515, 401, true);
        stats.Receive(new(1100, 29515, 401, EffectTarget: 42));
        stats.Receive(new(1300, 29515, 402, EffectTarget: 42));
        check(!stats.Receive(execution), "手动或来源不明的同名编号确认阻止旧请求推定");
        stats.Submit(5000, 29515, 403, true);
        stats.Receive(new(5100, 29515, 403, EffectTarget: 42));
        check(!stats.Receive(execution with { At = 7700 }), "超时的处决不归给旧请求");
        stats.Submit(10000, 29515, 404, true);
        check(stats.Receive(execution with { At = 10100, Sequence = 404 }) &&
            !stats.Receive(execution with { At = 11480 }) && stats.SpecialText.Contains("处决效果 1") &&
            stats.SpecialText.Contains("无序号推定 0"), "带编号直接效果不重复归属");
        var log = new PvpProtectionLog();
        log.Track(1000, 29515, 20, 42, false, 30, PvpProtectionLog.State.None, "");
        log.Receive(new(1100, 29515, 20));
        log.Receive(new(2480, 29515, 0, Target: 42, Global: 123, Execute: true));
        check(log.Close(3000, true) is { Execute: true, Damage: null, Inferred: true } &&
            log.Summary().Contains("处决效果 1") && log.Summary().Contains("未见匹配伤害项 0"),
            "高威力回执不把处决写成缺少伤害或免疫");
    }
}
