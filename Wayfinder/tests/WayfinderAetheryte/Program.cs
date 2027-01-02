using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina;
using Lumina.Excel.Sheets;
using Wayfinder;
using MapMarker = Lumina.Excel.Sheets.MapMarker;
using TownRow = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentTelepotTownData.AetheryteEntry;

var path = args.FirstOrDefault() ?? Environment.GetEnvironmentVariable("FFXIV_SQPACK");
if (args.Length > 1 || !Directory.Exists(path))
{
    Console.Error.WriteLine("请指定国服 game/sqpack 目录，或设置 FFXIV_SQPACK。");
    return 2;
}

var count = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
    count++;
}

using var game = new GameData(path, new LuminaOptions
{
    DefaultExcelLanguage = Lumina.Data.Language.ChineseSimplified
});
var sheet = game.Excel.GetSheet<Aetheryte>();
var markers = game.Excel.GetSubrowSheet<MapMarker>();
var sites = AetheryteTravel.Index(sheet, markers);
Check(sites.Count >= 107, "国服普通大水晶覆盖下降");
foreach (var row in sheet)
{
    if (!row.IsAetheryte || row.Invisible || row.PlaceName.ValueNullable?.Name.IsEmpty != false || row.Territory.RowId == 0)
    {
        Check(!sites.ContainsKey(row.RowId), $"城内水晶或无名地点混入直达列表 {row.RowId}");
        continue;
    }
    if (!sites.TryGetValue(row.RowId, out var dest)) throw new InvalidOperationException($"水晶缺少坐标 {row.RowId}");
    Check(dest.Id == row.RowId && dest.Territory == row.Territory.RowId &&
          dest.Name == row.PlaceName.Value.Name.ToString(), $"水晶地点误配 {row.RowId}");
    var map = row.Map.Value;
    var marker = markers.GetRow(map.MapMarkerRange).Single(m => m.DataType == 3 && m.DataKey.RowId == row.RowId);
    Check(Math.Abs((dest.Position.X + map.OffsetX) * map.SizeFactor / 100 + 1024 - marker.X) < .01f &&
          Math.Abs((dest.Position.Z + map.OffsetY) * map.SizeFactor / 100 + 1024 - marker.Y) < .01f,
          $"坐标不能回投至水晶 {row.RowId}");
}

Check(sites[2].Position == new Vector3(35, 0, 28), "城市地图比例");
Check(sites[8].Position == new Vector3(-82, 0, -.5f), "海都下层");
Check(sites[217].Position == Vector3.Zero, "九号解决方案的原点应当合法");
Check(Vector3.Distance(sites[216].Position, new(-24.44444f, 0, 7.22222f)) < .01f, "图莱尤拉地图偏移");
Check(sites[238].Position == new Vector3(788, 0, -236), "水果码头");

var town = game.Excel.GetSheet<Lumina.Excel.RawRow>(name: "transport/Aetheryte").GetRow(1);
Check(town.ReadStringColumn(0).ToString() == "TEXT_AETHERYTE_TOWN_WARP" &&
    town.ReadStringColumn(1).ToString().Trim() == "都市传送网", "只选都市传送网菜单");
var maps = game.Excel.GetSheet<Lumina.Excel.Sheets.Map>();
var cities = sheet.Where(c => c.AethernetGroup != 0 && !c.Invisible && c.Territory.RowId is > 0 and <= ushort.MaxValue)
    .GroupBy(c => (ushort)c.Territory.RowId).Where(g => g.Count() > 1).ToArray();
Check(cities.Length >= 20, "国服普通城内水晶网络覆盖下降");
foreach (var city in cities)
{
    var nodes = AetheryteTravel.Network(city.Key, sheet, maps, markers);
    Check(nodes.Select(n => n.Id).Order().SequenceEqual(city.Select(c => c.RowId).Order()),
        $"城内水晶标记缺失或混入其他地图 {city.Key}");
    Check(nodes.All(n => n.Group != 0 && float.IsFinite(n.Point.LengthSquared())), "城内节点有效");
}
{
    var from = AetheryteTravel.Network(132, sheet, maps, markers).Single(n => n.Id == 2);
    var to = AetheryteTravel.Network(133, sheet, maps, markers).First(n => n.Group == from.Group);
    var transfer = AetheryteHop.Best([from], [to], 132, 133, Vector3.One, Vector3.One);
    Check(transfer == new AetheryteHop(from.Id, to.Id, 133) &&
        AetheryteHop.Best([from], [to with { Group = 99 }], 132, 133, Vector3.One, Vector3.One) == null,
        "单导航从格里达尼亚新街经同一传送网到旧街，排除其他网络");
    var a = new TownRow { AetheryteId = from.Id, TerritoryTypeId = 132 };
    var b = new TownRow { AetheryteId = to.Id, TerritoryTypeId = 133 };
    var hop = transfer!.Value;
    int Index(TownRow[] rows, int current = 0) => hop.Index(rows, current, 132, out _, out _);
    Check(Index([a, b]) == 1 && Index([b with { IsCurrent = true }, a], 1) == 0 &&
        Index([a with { IsCurrent = true }, b], 1) < 0,
        "跨区传送按 CurrentAetheryte 行号核对当前站，不以行内显示标记推断");
    Check(Index([a, b], -1) < 0 && Index([a, b], 2) < 0 && Index([a, b], 255) < 0 &&
        Index([]) < 0 && Index([a]) < 0 && Index([a, b, a]) < 0 && Index([a, b, b]) < 0 &&
        Index([a with { TerritoryTypeId = 133 }, b]) < 0 && Index([a, b with { TerritoryTypeId = 132 }]) < 0 &&
        Index([a, b with { IsLocked = true }]) < 0 && Index([a, b with { IsUnusable = true }]) < 0,
        "拒绝越界、缺站、重复站、区域不符及不可用目标");
    Check(hop.Index([a, a, b], 0, 132, out var source, out var reason) < 0 && !source && reason.Contains("重复") &&
        hop.Index([a, b with { IsLocked = true }], 0, 132, out source, out reason) < 0 && source && reason.Contains("锁定"),
        "诊断区分来源归属冲突与目标锁定");
}
{
    var city = AetheryteTravel.Network(1185, sheet, maps, markers);
    foreach (var (from, to) in new[] { (221u, 224u), (224u, 220u) })
    {
        var hop = new AetheryteHop(from, to, 1185);
        var entries = city.OrderByDescending(n => n.Id)
            .Select(n => new TownRow { AetheryteId = n.Id, TerritoryTypeId = 1185 }).ToArray();
        var current = Array.FindIndex(entries, row => row.AetheryteId == from);
        var target = Array.FindIndex(entries, row => row.AetheryteId == to);
        Check(current >= 0 && target >= 0 && city.Single(n => n.Id == from).Group == city.Single(n => n.Id == to).Group &&
            hop.Index(entries, current, 1185, out _, out _) == target, $"图莱尤拉 {from} → {to} 全部显示位为零");
        var state = new TownSelection();
        TownAction TownPoll(long now, int row, TownRow[] menu, uint id = 55, nint address = 1, bool retry = false) =>
            state.Inspect(hop, 1185, id, address, menu, row, now, retry, out _, out _);
        var a = entries[current];
        var b = entries[target] with { IsCurrent = true };
        var extras = entries.Where(row => row.AetheryteId != from && row.AetheryteId != to).Take(2).ToArray();
        var c = extras[0];
        var d = extras[1];
        Check(TownPoll(0, 0, [a, b]) == TownAction.Wait && TownPoll(180, 0, [a, b]) == TownAction.Wait &&
            TownPoll(360, 0, [a, b, c, d]) == TownAction.Wait && TownPoll(720, 0, [a, b, d, c]) == TownAction.Wait &&
            TownPoll(1080, 1, [b, a, d, c]) == TownAction.Wait &&
            TownPoll(1440, 1, [b with { IsUnusable = true }, a, d, c]) == TownAction.Wait &&
            TownPoll(1800, 1, [b, a, d, c]) == TownAction.Wait, "行数、顺序、起终点或禁用状态变化后重新等待稳定");
        state.Interrupt();
        Check(TownPoll(2160, 1, [b, a, d, c]) == TownAction.Wait && TownPoll(2500, 1, [b, a, d, c]) == TownAction.Submit &&
            state.Submitted && TownPoll(7000, 1, [b, a], retry: true) == TownAction.Stop,
            "等待输入或导航后重新核对，只能提交一次，已提交不重开");
        state = new();
        Check(TownPoll(0, 0, [a]) == TownAction.Wait && TownPoll(1900, 0, [a], retry: true) == TownAction.Wait &&
            TownPoll(2500, 0, [a]) == TownAction.Wait && TownPoll(5000, 0, [a], retry: true) == TownAction.Reopen &&
            TownPoll(6000, 0, [a], id: 66) == TownAction.Wait && TownPoll(12000, 0, [a], id: 66, retry: true) == TownAction.Wait &&
            TownPoll(12180, 0, [a, b], id: 66) == TownAction.Wait && TownPoll(12540, 0, [a, b], id: 66) == TownAction.Submit,
            "只允许一次重开本次菜单，重开后必须再次稳定才可提交");
        state = new();
        Check(TownPoll(0, 0, [a, b]) == TownAction.Wait && TownPoll(500, 0, [a, b], id: 56) == TownAction.Stop &&
            TownPoll(500, 0, [a, b], address: 2) == TownAction.Stop, "原窗口被替换后不接管");
        state = new();
        Check(TownPoll(0, 0, [b, a]) == TownAction.Wait && TownPoll(5000, 0, [b, a], retry: true) == TownAction.Wait,
            "未核对来源站时不关闭或重开菜单");
        state.Interrupt(userInput: true);
        Check(TownPoll(8500, 0, [a], retry: true) == TownAction.Wait && !state.Reopened,
            "玩家输入后不自动重开");
    }
}
var solution = AetheryteTravel.Network(1186, sheet, maps, markers);
var centre = solution.Single(n => n.Id == 217);
Check(centre.Point == Vector2.Zero && solution.Length >= 8, "九号解决方案零点与城内水晶");
var east = solution.MaxBy(n => n.Point.X);
var west = solution.MinBy(n => n.Point.X);
var start = new Vector3(west.Point.X, 3, west.Point.Y);
var end = new Vector3(east.Point.X, -1, east.Point.Y);
Check(AetheryteHop.Best([west], [west, east], 1186, 1186, start, end)?.To == east.Id &&
    AetheryteHop.Best([west], [east], 1186, 1186, end, end) == null, "同区只有节省时间才使用免费水晶");
Check(AetheryteTravel.FasterNetwork([west, east], start, end), "长途优先比较可用城内水晶");
Check(AetheryteTravel.FasterNetwork([west with { Point = Vector2.Zero }, east with { Point = new(36, 0) }],
    Vector3.Zero, new Vector3(36, 0, 0)), "不足五十米仍比较明显省时的城内水晶");
Check(!AetheryteTravel.FasterNetwork([west], start, end) &&
    !AetheryteTravel.FasterNetwork([west, east with { Group = (byte)(east.Group + 1) }], start, end) &&
    !AetheryteTravel.FasterNetwork([west, east with { Id = west.Id }], start, end), "未解锁、不同网络及自身无捷径");
Check(!AetheryteTravel.FasterNetwork(solution, start, start + Vector3.UnitX * 8) &&
    !AetheryteTravel.FasterNetwork(solution, start, start + Vector3.UnitY * 40), "近距离与垂直距离不触发城内绕路");
Check(!AetheryteTravel.FasterNetwork([west, east], Vector3.Zero, Vector3.UnitZ * 60),
    "虽有已解锁水晶，绕路更慢时仍保留地面导航");

var site = sites[8];
TeleportInfo entry = new() { AetheryteId = 8, TerritoryId = site.Territory, GilCost = 325 };
AetheryteQuote? Read(TeleportInfo e, bool unlocked = true, uint owner = 900, ushort origin = 132)
    => AetheryteTravel.Quote(in e, site, owner, origin, unlocked);
var quote = Read(entry) ?? throw new InvalidOperationException("有效水晶缺失");
Check(quote.Id == 8 && quote.Origin == 132 && quote.Cost == 325 && quote.Owner == 900, "报价快照不完整");
Check(Read(entry, false) == null, "尚未解锁");
Check(Read(entry, owner: 0) == null && Read(entry, owner: 0xE0000000) == null, "无效角色");
Check(Read(entry, origin: 0) == null, "无效起点");
Check(Read(entry with { IsFavourite = true }) == quote, "优惠点不得二次折价");
Check(Read(entry with { IsFreeAetheryte = true }) == quote, "标记不能代替实际零报价");
foreach (var wrong in new[] {
    entry with { AetheryteId = 9 }, entry with { TerritoryId = 130 },
    entry with { Ward = 1 }, entry with { Plot = 1 }, entry with { SubIndex = 1 },
    entry with { SubIndex = 128 }, entry with { GilCost = uint.MaxValue }
})
    Check(Read(wrong) == null, "目标身份、住宅或异常价格未过滤");

var free = Read(entry with { GilCost = 0 })!;
Check(AetheryteTravel.Verify(free, [free], 0), "允许零报价");
Check(WorldVisitParty.Classify(0, false, false) == WorldVisitGroup.Solo &&
    WorldVisitParty.Classify(2, false, false) == WorldVisitGroup.Local &&
    WorldVisitParty.Classify(0, true, false) == WorldVisitGroup.Local,
    "仅明确单人时可委托探路者换服，本服小队及团队保留同服行程");
Check(WorldVisitParty.Classify(0, false, true) == WorldVisitGroup.CrossWorld &&
    WorldVisitParty.Classify(4, false, true) == WorldVisitGroup.CrossWorld &&
    WorldVisitParty.Classify(1, false, false) == WorldVisitGroup.Unknown &&
    WorldVisitParty.Classify(-1, false, false) == WorldVisitGroup.Unknown,
    "跨服小队可使用游戏换服菜单，组队状态未明不委托可能退队的换服行程");
var island = sites[216];
var departure = new TeleportInfo { AetheryteId = 216, TerritoryId = 1185, GilCost = 750 };
var islandQuote = AetheryteTravel.Quote(departure, island, 900, 129, true)!;
Check(islandQuote is { Origin: 129, Territory: 1185 } &&
    AetheryteTravel.Verify(islandQuote, [islandQuote], 750) &&
    !AetheryteTravel.Verify(islandQuote, [islandQuote], 0) &&
    !AetheryteTravel.Verify(islandQuote, [islandQuote with { Cost = 751 }], 750),
    "海都到图莱尤拉可发起本人传送，仍拒绝超预算、禁付费和报价变化");
Check(!AetheryteTravel.Verify(quote, [quote], 0), "禁付费不可发起普通付费传送");
Check(!AetheryteTravel.Verify(quote, [quote], 324), "超出预算");
Check(AetheryteTravel.Verify(quote, [quote], 325), "允许价格等于预算上限");
Check(!AetheryteTravel.Verify(quote, [], 325), "解锁列表变化后不得提交");
Check(!AetheryteTravel.Verify(quote, [quote, quote], 325), "重复行不得提交");
foreach (var changed in new[] {
    quote with { Owner = 901 }, quote with { Origin = 129 }, quote with { Territory = 130 },
    quote with { Id = 9 }, quote with { SubIndex = 1 }, quote with { Position = Vector3.One },
    quote with { Cost = 324 }, quote with { Cost = 326 }, free
})
    Check(!AetheryteTravel.Verify(quote, [changed], 500), "报价或身份变化未被拒绝");
foreach (var (personal, company, area) in new (uint, uint, ushort)[] { (59, 56, 339), (60, 57, 340),
    (61, 58, 341), (97, 96, 641), (165, 164, 979) })
{
    foreach (var (id, sub, label) in new (uint, byte, string)[] { (personal, 0, "个人房屋"),
        (company, 0, "部队房屋"), (personal, 128, "个人公寓") })
    {
        var dest = sheet.GetRow(id);
        Check(dest.Territory.RowId == area && (sub != 0 || dest.PlaceName.Value.Name.ToString() == label),
            "国服住宅水晶 " + id);
        var info = new TeleportInfo { AetheryteId = id, SubIndex = sub, TerritoryId = area, GilCost = 249 };
        var home = AetheryteTravel.HouseQuote(info, 900, 132)!;
        Check(home.Name == label && home.SubIndex == sub && AetheryteTravel.Verify(home, [home], 249) &&
            !AetheryteTravel.Verify(home, [home], 0), "住宅地址与费用 " + label);
        Check(AetheryteTravel.HouseQuote(info with { Ward = 1, Plot = 9 }, 900, 132) == null &&
            AetheryteTravel.HouseQuote(info with { EstateType = FFXIVClientStructs.FFXIV.Client.Game.EstateType.SharedEstate }, 900, 132) == null &&
            AetheryteTravel.HouseQuote(info with { SubIndex = 3 }, 900, 132) == null &&
            AetheryteTravel.HouseQuote(info with { TerritoryId = 130 }, 900, 132) == null, "排除共享及不匹配住宅");
        Check(!AetheryteTravel.Verify(home, [home with { EstateId = 1 }], 249) &&
            !AetheryteTravel.Verify(home, [home with { Owner = 901 }], 249) &&
            !AetheryteTravel.Verify(home, [home, home], 249), "二次核实住宅身份");
    }
}
Console.WriteLine($"PASS WayfinderAetheryte · {sites.Count} 个普通大水晶 · {count} 项");
return 0;
