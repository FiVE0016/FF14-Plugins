using System.Numerics;
using LocalToolkit;
using Lumina;
using Lumina.Data;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;

// dotnet run --project tests/PvpBaseZones -- <国服 game/sqpack>
if (args.Length != 1 || !Directory.Exists(args[0])) throw new ArgumentException("请传入国服 game/sqpack 目录。");
using var game = new GameData(args[0], new LuminaOptions { DefaultExcelLanguage = Language.ChineseSimplified });
var layouts = new Dictionary<uint, uint[]>
{
    [1313] = [0xB8ECFD, 0xB8ECFE, 0xB8ECFF],
    [888] = [0x7C3A48, 0x7C3A49, 0x7C3A4A],
    [431] = [0x73BE6A, 0x73BE6B, 0x73BE6C],
    [554] = [0x73B7B8, 0x73B7B9, 0x73B7BA],
    [1273] = [0xAF3AAB, 0xAF3AAC, 0xAF3AAD],
    [376] = [0x4A7165, 0x4A7166, 0x4A7168],
    [791] = [0x75DADE, 0x75DAE0],
    [729] = [0x6B6DE3, 0x6B6DE4],
};
// Each crystal arena has two territories. Check both against their own TerritoryType rows.
foreach (var (first, second, a, b) in new (uint, uint, uint, uint)[]
{
    (1032, 1058, 0x8A5979, 0x8A597D),
    (1033, 1059, 0x8A59A8, 0x8A59A9),
    (1034, 1060, 0x8D91E2, 0x8D91E3),
    (1116, 1117, 0x92B56A, 0x92B56B),
    (1138, 1139, 0x9A461D, 0x9A461E),
    (1293, 1294, 0xB4886E, 0xB4886F),
    (1357, 1358, 0xBDDDB7, 0xBDDDB8),
})
    layouts[first] = layouts[second] = [a, b];

// The first three columns reference the actual scene ranges. In 1273 the sheet
// lists them in a different order. In 431 the three larger ranges are unrelated.
uint[] territories = [431, 431, 431, 554, 554, 554, 1273, 1273, 1273, 888, 1313];
var front = game.Excel.GetSheet<Frontline>();
for (uint i = 0; i < territories.Length; i++)
{
    var row = front.GetRow(i);
    Check(layouts[territories[i]].ToHashSet().SetEquals([row.Unknown0, row.Unknown1, row.Unknown2]),
        $"Frontline 第 {i} 行的三处基地");
}
var legacy = game.Excel.GetSheet<Frontline02>();
for (uint i = 0; i < 3; i++)
{
    var row = legacy.GetRow(i);
    var expected = layouts[376].ToHashSet();
    Check(expected.SetEquals([row.Unknown0, row.Unknown1, row.Unknown2]) &&
          expected.SetEquals([row.Unknown3, row.Unknown4, row.Unknown5]), $"Frontline02 第 {i} 行的旧版基地");
}

var total = 0;
var squares = 0;
foreach (var (territory, ids) in layouts)
{
    var bg = game.Excel.GetSheet<TerritoryType>().GetRow(territory).Bg.ToString();
    var file = game.GetFile<LgbFile>("bg/" + bg[..(bg.LastIndexOf('/') + 1)] + "planmap.lgb")!;
    var objects = file.Layers.SelectMany(l => l.InstanceObjects).ToArray();
    var zones = PvpBaseZones.For(territory).ToArray();
    Check(zones.Length == ids.Length && zones.Distinct().Count() == ids.Length, $"基地数量 {territory}");
    foreach (var instance in ids)
    {
        var native = objects.Single(n => n.InstanceId == instance);
        var p = native.Transform.Translation;
        var scale = native.Transform.Scale;
        var angle = native.Transform.Rotation;
        var square = territory is 1116 or 1117;
        var shape = square ? "TriggerBoxShapeBox" : "TriggerBoxShapeCylinder";
        var key = $"{territory}/{instance:X}";
        Check(native.Object is LayerCommon.EventRangeInstanceObject range &&
            range.ParentData.TriggerBoxShape.ToString() == shape, $"事件范围类型 {key}");
        Check(Math.Abs(MathF.Sin(angle.X)) < .001f && Math.Abs(MathF.Sin(angle.Z)) < .001f &&
            (!square || Math.Abs(MathF.Sin(angle.Y * 2)) < .001f), $"水平投影方向 {key}");
        // Red Sands stores Z=1 on one cylinder. Its radial dimension is scale.X.
        Check(scale.X > 0 && scale.Y > 0 && Math.Abs(scale.Z - (instance == 0x9A461D ? 1 : scale.X)) < .001f,
            $"事件范围缩放 {key}");
        var center = new Vector2(p.X, p.Z);
        var zone = zones.Single(z => Vector2.Distance(z.Center, center) < .001f);
        Check(zone.Square == square && Math.Abs(zone.Radius - scale.X) < .001f, $"形状与半径或半宽 {key}");
        Check(zone.Contains(center) && !zone.Contains(new(float.NaN, p.Z)) &&
              !zone.Contains(new(p.X, float.PositiveInfinity)), $"有效坐标 {key}");
        // Inspect intermediate angles as well as the axes. An inscribed hexagon
        // or the circumscribed circle of a square would fail these probes.
        for (var j = 0; j < 24; ++j)
        {
            var a = MathF.Tau * j / 24;
            var direction = new Vector2(MathF.Cos(a), MathF.Sin(a));
            var extent = square ? scale.X / Math.Max(Math.Abs(direction.X), Math.Abs(direction.Y)) : scale.X;
            Check(zone.Contains(center + direction * (extent - .01f)) &&
                 !zone.Contains(center + direction * (extent + .01f)), $"投影边界 {key} 方向 {j}");
        }
        // Territories 1293/1294 retain unrelated spawn markers at an older
        // layout's coordinates. Check the two event ranges directly there.
        if (territory is not (1293 or 1294))
            Check(objects.Any(o => o.Object is LayerCommon.PopRangeInstanceObject pop && pop.PopType.ToString() == "PC" &&
                zone.Contains(new(o.Transform.Translation.X, o.Transform.Translation.Z)) &&
                Math.Abs(o.Transform.Translation.Y - p.Y) <= scale.Y), $"出生锚点落在基地内 {key}");
        ++total;
        if (square) ++squares;
        foreach (var id in new uint[] { 60572, 60573, 60574, 60597, 60598, 60599 })
        {
            Check(PvpBaseZones.IsBaseIcon(territory, id, zone.Center) == (ids.Length == 3), "仅识别前线阵营徽章");
            Check(!PvpBaseZones.IsBaseIcon(territory, id, Vector2.Zero), "同编号的远处图标须保留");
        }
        foreach (var id in new uint[] { 0, 60403, 60422, 60549, 60561, 60571, 60575, 60596, 60600, 60916, 60917 })
            Check(!PvpBaseZones.IsBaseIcon(territory, id, zone.Center), "基地内的人员、据点、旗标须保留");
        foreach (var id in new uint[] { 60597, 60598, 60599 })
        {
            Check(PvpBaseZones.IsHomeZone(territory, 60549, center + new Vector2(1f / 16), id, center) ==
                  (ids.Length == 3), "仅处理我方基地徽章处的六边形");
            Check(!PvpBaseZones.IsHomeZone(territory, 60549, center + Vector2.UnitY, id, center) &&
                  !PvpBaseZones.IsHomeZone(territory, 60549, center, 60572, center) &&
                  !PvpBaseZones.IsHomeZone(territory, 60549, Vector2.Zero, id, Vector2.Zero) &&
                  !PvpBaseZones.IsHomeZone(territory, 60916, center, id, center), "无匹配徽章和人员标记须保留");
        }
    }
}
Check(layouts.Count == 22 && total == 50 && squares == 4, "国服基地范围覆盖");
Check(PvpBaseZones.For(250).IsEmpty && PvpBaseZones.For(0).IsEmpty, "狼狱停船场和未知区域不应用");
Check(!PvpBaseZones.IsBaseIcon(1313, 60597, new(float.NaN, 286)), "坐标无效时保留原标记");
Console.WriteLine($"基地范围核对通过。国服 {layouts.Count} 个区域，{total} 处出生区（圆形 {total - squares}、方形 {squares}），前线新旧表、场景投影和阵营徽章筛选。");

static void Check(bool ok, string description)
{
    if (!ok) throw new InvalidOperationException(description);
}
