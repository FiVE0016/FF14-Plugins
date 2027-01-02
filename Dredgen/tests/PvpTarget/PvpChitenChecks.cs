using System.Numerics;
using LocalToolkit;
using static LocalToolkit.PvpChiten;

internal static class PvpChitenChecks
{
    internal static void Run(Action<bool, string> check)
    {
        check(Direct([3054, 1240]), "地天与防御同时存在仍避开");
        check(!Direct([3051, 4316, 3202]), "星云、寒冰环和崩破不等同于地天");
        static bool CoversAt(Area area, float x, float z, float r = .5f, float target = 10) =>
            Covers(area, Vector3.Zero, new(0, 0, target), 0, new(new(x, 0, z), r));
        var bullet = Footprint(29402, 1, 0, 0, true);
        check(!CoversAt(bullet, 0, 9), "单体攻击忽略附近地天");
        var bio = Footprint(29406, 3, 12, 0, true);
        check(CoversAt(bio, 3, 4) && !CoversAt(bio, 3, -4) && !CoversAt(bio, 0, 13), "毒菌扇形只覆盖前方射程内");
        check(!CoversAt(bio, 3, 4, target: -10), "可改瞄反方向安全目标");
        var line = Footprint(29408, 4, 25, 4, true);
        check(CoversAt(line, 2.45f, 24) && !CoversAt(line, 2.6f, 24), "飞锯宽度和目标碰撞半径");
        check(!CoversAt(line, 0, -5) && CoversAt(Footprint(29097, 4, 30, 6, false), 0, -5), "夜昏双向，普通直线仅向前");
        var ring = Footprint(41511, 2, 6, 0, false);
        check(CoversAt(ring, 0, 6.4f, target: 0) && !CoversAt(ring, 0, 6.6f, target: 0), "自身圆形检查边缘");
        check(!CoversAt(Footprint(29649, 1, 0, 0, true), 0, 11) &&
            CoversAt(Footprint(29649, 1, 0, 0, true, fireSplash: true), 0, 11), "烈火环令单体带溅射");
        check(CoversAt(Footprint(39186, 1, 6, 0, false, serpentBlood: true), 0, 14, target: 0), "蛇血扩大蛇鳞击");
        check(CoversAt(Footprint(29532, 15, 0, 4, true), 1, 6) &&
            !CoversAt(Footprint(29532, 15, 0, 4, true), 1, 11), "早天只考虑穿行路径");
        check(CoversAt(Footprint(41470, 1, 0, 0, false), 1, 13), "野火起爆以标记点为中心");
        check(CoversAt(Footprint(41498, 11, 15, 6, true), 9, 10) &&
            !CoversAt(Footprint(41498, 11, 15, 6, true), 9, 19), "南天十字不按整圆判断");
        foreach (var id in new uint[] { 29673, 43252, 29412, 29094 })
            check(CoversAt(Footprint(id, 7, 10, 0, false), 2, 12), $"{id} 地面技能复核实际落点");
        foreach (var id in new uint[] { 29711, 29225, 29254, 29054, 29266, 29267, 29678, 29513, 41504, 39212 })
            check(Footprint(id, 2, 20, 0, false).Shape == Shape.None, $"{id} 自愈、防御、脱离或友方支援保留");
    }
}
