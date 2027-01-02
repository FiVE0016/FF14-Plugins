using LocalToolkit;
using System.Numerics;
using static LocalToolkit.PvpTargetRetry.Decision;

internal static class Offense52Tests
{
    internal static void Run(Action<bool, string> check)
    {
        // BMR 18:03:48.736 to 18:03:50.348. Same RPR, different shots.
        var stats = new PvpMatchStats();
        var retry = stats.TargetRetry;
        var first = new PvpTargetRetry.Aim(5, 25, 12, new(-41.24f, 0, .98f), new(-53, 0, 6.49f));
        var next = new PvpTargetRetry.Aim(5, 25, 10.59f, new(-42.3f, 0, 5.44f), new(-53.83f, 0, 6.35f));
        var third = new PvpTargetRetry.Aim(5, 25, 11.21f, new(-44.99f, 0, 9.17f), new(-56.39f, 0, 5.05f));
        stats.Submit(736, 29394, 167, true, first);
        stats.Receive(new(920, 29394, 167, 562));
        check(retry.Check(1247, 5, 25, next.Edge, next.Origin, next.Position, true) == RecheckSight,
            "首次受挡仍在移动后正常复查");
        stats.Submit(1247, 29391, 168, true, next);
        stats.Receive(new(1394, 29391, 168, 562));
        check(retry.Check(1759, 5, 25, third.Edge, third.Origin, third.Position) == RecheckSight &&
            retry.Check(1759, 5, 25, third.Edge, third.Origin, third.Position, true) == VerifySight &&
            !retry.StableSight(1759, 5, false), "跨技能重复受挡，第三次远端遮挡不抢发");
        check(retry.Check(1759, 8, 25, 15, default, default, true) == Allow &&
            !retry.StableSight(1780, 5, true) && !retry.StableSight(1780, 5, true) &&
            !retry.StableSight(1830, 5, true), "同帧重复探测不算第二次，允许其他目标");
        check(!retry.StableSight(1860, 5, false) && !retry.StableSight(1900, 5, true) &&
            !retry.StableSight(2160, 5, true) && retry.StableSight(2269, 5, true),
            "再次出现遮挡或样本过期应重置，确认连续可见即恢复");
        check(retry.Check(2294, 5, 25, 12, default, default, true) == Allow, "最长仍只退避 900 毫秒");
        stats.Submit(2500, 29394, 171, true, first);
        stats.Receive(new(2600, 29394, 171, 562));
        stats.Submit(2850, 29391, 172, true, next);
        stats.Receive(new(2950, 29391, 172, 562));
        stats.Submit(3220, 29394, 173, true, third);
        stats.Receive(new(3310, 29394, 173));
        check(!retry.HasFailures, "跨技能匹配成功后不保留连续拒绝");

        // Frozen action-request observations, not a resimulation of the match.
        foreach (var (seq, hp, max, bonus, sec, reduction, before, after) in new[]
        {
            (247, 25380, 54000, 1452u, 6.462f, 4117u, 27000, 27000),
            (312, 40160, 61500, 4303u, .658f, 0u, 44000, 40000),
            (419, 40200, 54000, 3085u, 1.016f, 3088u, 43200, 36000),
            (468, 40048, 54000, 4111u, 8.736f, 0u, 44000, 44000),
        })
        {
            var original = PvpMitigation.DamageTaken(29415, [bonus, reduction], []);
            var adjusted = PvpImpactProtection.DropSpiteBonus(bonus, sec, 1500)
                ? original / PvpMitigation.Vulnerability(bonus) : original;
            var policy = new PvpFinisherPolicy();
            policy.Sample(1000, (uint)hp, (uint)max, 0);
            check(Math.Round(40000 * original) == before && Math.Round(40000 * adjusted) == after &&
                policy.CanFinish(1000, 0, hp / original, 0) &&
                policy.CanFinish(1000, 0, hp / adjusted, 0) == (seq is 247 or 468), $"魔弹 #{seq} 实战增伤到期对照");
        }
        check(!PvpImpactProtection.DropSpiteBonus(3054, .1f, 1500) &&
            !PvpImpactProtection.DropSpiteBonus(3039, .1f, 1500) &&
            !PvpImpactProtection.DropSpiteBonus(3088, .1f, 1500) &&
            PvpImpactProtection.DropSpiteBonus(3085, 1.5f, 1500), "不预支防御、无敌或减伤到期");
        var sample = new PvpFinisherPolicy();
        sample.Sample(1000, 30000, 54000);
        sample.ObserveHeal(1010, 16000);
        sample.ObserveHeal(1020, 16000);
        check(sample.CanLand(1050, 0, 30000, 0, 40000, 1500) &&
            !sample.CanLand(1050, 0, 30000, 0, 40000, 1500, true, true) &&
            sample.PendingHeal(1050) == 16000 && sample.PendingHeal(1251) == 0,
            "仅魔弹智能判断读取已观察治疗，重复回执不翻倍或续期");
        sample.Sample(1110, 46000, 54000);
        sample.ObserveHeal(1100, 16000);
        check(sample.PendingHeal(1120) == 0, "血量同步后不重复计算治疗或延迟到达的旧回执");
        sample.ObserveHeal(1250, 16000);
        check(sample.PendingHeal(1250) == 8000, "在途治疗不超过当前缺血");
        sample.Sample(1300, 0, 54000);
        check(sample.PendingHeal(1300) == 0, "死亡清除旧治疗");
    }
}
