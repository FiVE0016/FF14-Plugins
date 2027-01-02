using LocalToolkit;
using System.Numerics;

internal static class OffensePolicyTests
{
    internal static void Run(Action<bool, string> check)
    {
        var p = new PvpFinisherPolicy();
        p.Sample(100, 44000, 60000);
        for (uint i = 1; i <= 5; ++i) p.ObservePressure(200, i);
        check(p.Sources(200) == 4 && !p.LikelyGone(200, 1500, 0, out _), "多人效果不等于实际扣血");
        p.Sample(300, 28000, 60000);
        check(!p.LikelyGone(300, 1500, 0, out _), "单次掉血不可直接判死");
        p.Sample(610, 16000, 60000);
        check(p.LikelyGone(610, 1200, 0, out var n) && n == 4 &&
            !p.LikelyGone(610, 300, 0, out _) && !p.LikelyGone(610, 850, 40, out _),
            "慢招赶不上时保留快招并考虑护盾");
        p.Sample(650, 32000, 60000);
        check(!p.LikelyGone(650, 1500, 0, out _), "回血抵消近期净损失");
        p.Sample(720, 0, 60000);
        p.Sample(800, 28000, 60000);
        check(p.Sources(800) == 0, "复活不沿用集火");
        p.ObservePressure(900, 9);
        p.ObservePressure(950, 9);
        p.Sample(960, 16000, 60000);
        p.Sample(1260, 6000, 60000);
        check(!p.LikelyGone(1260, 1500, 0, out n) && n == 1, "同一来源去重");
        p.ObservePressure(1260, 10);
        check(p.LikelyGone(1260, 750, 0, out n) && n == 2, "双人集火连续掉血");
        p.Sample(1700, 6000, 60000);
        check(!p.LikelyGone(1740, 1500, 0, out _) && p.Sources(2850) == 0, "集火停止后恢复");
        p.Sample(2400, 5000, 60000);
        check(p.Sources(2400) == 0, "采样中断清空历史");
        check(PvpOffensePolicy.Delay(29415, 0, 0) == 1500 && PvpOffensePolicy.Delay(43251, 0, 0) == 750 &&
            PvpOffensePolicy.Delay(29405, 910, 0) == 910 && PvpOffensePolicy.Delay(29649, 0, 1200) >= 1200,
            "冷启动与同招实测延迟");
        check(PvpOffensePolicy.Reserve(43251) && PvpOffensePolicy.Reserve(29415) &&
            !PvpOffensePolicy.Reserve(29402) && !PvpOffensePolicy.Reserve(29391) &&
            !PvpOffensePolicy.Reserve(42194) && !PvpOffensePolicy.Reserve(29406), "不因预估死亡卡住连段或普攻");

        var retry = new PvpOffensePolicy.Retry();
        var to = new Vector3(16, 0, 0);
        retry.Block(500, 4, 123, default, to, 562);
        check(retry.Hold(510, 4, 123, default, to) && !retry.Hold(510, 5, 123, default, to) &&
            !retry.Hold(510, 4, 456, default, to), "局部视线失败按目标和技能隔离");
        check(!retry.Hold(545, 4, 123, Vector3.UnitY, to), "自身移动后提前复查");
        retry.Block(600, 4, 123, default, to, 566);
        check(!retry.Hold(625, 4, 123, default, to + Vector3.UnitX), "目标移动后提前复查");
        retry.Block(700, 4, 123, default, to, 563);
        check(!retry.Hold(940, 4, 123, default, to), "短暂退避到期");
        retry.Block(1000, 4, 123, default, to, 565);
        check(!retry.Hold(1005, 4, 123, default, to), "保留转向重试");
    }
}
