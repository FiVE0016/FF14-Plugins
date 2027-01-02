using LocalToolkit;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina;
using Lumina.Excel;
using Lumina.Excel.Sheets;

var sq = args.FirstOrDefault() ?? Environment.GetEnvironmentVariable("FFXIV_SQPACK")!;
using var game = new GameData(sq, new LuminaOptions { DefaultExcelLanguage = Lumina.Data.Language.ChineseSimplified });
var menu = game.Excel.GetSheet<RawRow>(name: "transport/Aetheryte").GetRow(3).ReadStringColumn(1).ToString();
var ordinary = game.Excel.GetSheet<Addon>().GetRow(12519).Text.ToString();
var alternate = game.Excel.GetSheet<Addon>().GetRow(12624).Text.ToString();
var checks = 0;
void Check(bool ok, string test)
{
    if (!ok) throw new InvalidOperationException(test);
    checks++;
}
var homeLabel = Dalamud.Game.Text.SeStringHandling.SeString.Parse(
    System.Text.Encoding.UTF8.GetBytes("水晶塔\u0002\u0012\u0002Y\u0003")).TextValue;
Check(homeLabel == "水晶塔", "实测原服按钮的图标不进入匹配文本");
Check(!WorldVisitMenu.WindowConflict(31,31), "原大水晶菜单保留在列表下方");
Check(!WorldVisitMenu.WindowConflict(31,0), "上级菜单已关闭");
Check(WorldVisitMenu.WindowConflict(31,32), "上级菜单被另一弹窗替换");
Check(WorldVisitMenu.RowLimit(0,31,32,31) == 29, "国服无分组时从两个固定项后读取");
Check(WorldVisitMenu.RowLimit(1,32,33,31) == 29, "国服单分组");
Check(WorldVisitMenu.RowLimit(4,35,36,31) == 29, "多分组");
Check(WorldVisitMenu.RowLimit(4,35,36,128) == 29, "大于实际容量时截断");
Check(WorldVisitMenu.RowLimit(1,32,32,31) == 28, "数值数组最少保留一项偏移");
Check(WorldVisitMenu.RowLimit(0,31,32,0) == 29, "无行数时按容量读取连续世界名");
Check(WorldVisitMenu.RowLimit(0,31,32,-1) == 0, "负行数");
Check(WorldVisitMenu.RowLimit(2,3,6,3) == 0 && WorldVisitMenu.RowLimit(2,8,4,4) == 0, "容量不足");
Check(WorldVisitMenu.RowLimit(-1,10,11,9) == 0 && WorldVisitMenu.RowLimit(17,50,51,49) == 0, "无效分组");
Check(WorldVisitMenu.RowLimit(2,1000,1000,int.MaxValue) == 128, "过大行数保留读取上限");
Check(game.Excel.GetSheet<Lumina.Excel.Sheets.Action>().GetRow(5).Name.ToString() == "传送", "跨服行程传送候选的国服技能编号");
Check(menu.Trim() == "跨界传送（前往其他服务器游玩）", "国服大水晶入口");
Check(ordinary.Contains("“”") && alternate.Contains("“”") && alternate != ordinary, "确认提示模板");
Check((int)StringArrayType.WorldTranslate == 118 && (int)NumberArrayType.WorldTranslate == 140, "世界菜单数组");
var levels = game.Excel.GetSheet<Level>();
var positions = WorldVisitMenu.HubPositions(levels);
var markers = game.Excel.GetSubrowSheet<MapMarker>();
Check(positions.Count == 3 && WorldVisitMenu.HubPositions([]).Count == 0, "静态寻路只接受三座主城水晶");
foreach (var a in game.Excel.GetSheet<Aetheryte>().Where(x => x.RowId is 2 or 8 or 9))
{
    Check(a.IsAetheryte && a.Territory.RowId == WorldVisitMenu.Territory(a.RowId), "主城大水晶");
    Check(positions.TryGetValue(a.RowId, out var site) && float.IsFinite(site.Y) && site.Y != 0,
        "远处水晶使用任务地点表的实际高度");
    var map = a.Map.Value;
    var pin = markers.GetRow(map.MapMarkerRange).Single(m => m.DataType == 3 && m.DataKey.RowId == a.RowId);
    var location = new Vector2((pin.X - 1024) * 100f / map.SizeFactor - map.OffsetX,
        (pin.Y - 1024) * 100f / map.SizeFactor - map.OffsetY);
    Check(Vector2.Distance(location, new Vector2(site.X, site.Z)) < 4, "同区三维地点与独立地图标记吻合");
    var row = levels.Single(l => l.Type == 12 && l.Object.RowId == a.RowId && l.Territory.RowId == a.Territory.RowId);
    Check(!WorldVisitMenu.HubPositions([row, row, row]).ContainsKey(a.RowId), "重复地点不可猜测");
}
Check(WorldVisitMenu.Territory(0) == 0 && WorldVisitMenu.Territory(10) == 0, "拒绝其他水晶");
Check(WorldVisitMenu.Near(new(10, 0, 0), 2), "水晶边缘");
Check(!WorldVisitMenu.Near(new(10, 0, 2), 2), "拒绝超距");
Check(!WorldVisitMenu.Near(new(float.NaN), 2) && !WorldVisitMenu.Near(default, float.PositiveInfinity), "拒绝非法坐标");
Check(WorldVisitMenu.Unique("跨界传送", ["跨界传送（前往其他服务器游玩）"]) == -1, "不做前缀选择");
Check(WorldVisitMenu.Unique(menu, ["其他", menu, "取消"]) == 1, "选择国服完整菜单");
Check(WorldVisitMenu.Unique(menu, [menu, menu]) == -2, "重复菜单拦截");
Check(WorldVisitMenu.Unique("", [""]) < 0, "空菜单拦截");
for (int i = 0; i < 16; i++) Check(WorldVisitMenu.Enabled(i) == (i is 1 or 3 or 9 or 11), "禁用项判断");
var worlds = game.Excel.GetSheet<World>();
foreach (var pair in new[] { (Id: 1192u, Name: "水晶塔"), (Id: 1180u, Name: "太阳海岸") })
{
    Check(worlds.GetRow(pair.Id).Name.ToString() == pair.Name, "目标世界名");
    var same = worlds.Where(w => w.Name.ToString() == pair.Name).ToArray();
    Check(same.Count(w => w.DataCenter.RowId != 0) == 1 && same.Single(w => w.DataCenter.RowId != 0).RowId == pair.Id, "排除历史同名服");
    Check(WorldVisitMenu.Unique(pair.Name, [pair.Name, " " + pair.Name]) < 0, "同名服不能猜");
    Check(WorldVisitMenu.Unique(pair.Name, [pair.Name + "1", pair.Name, "其他"]) == 1, "精确匹配");
    string Format(string message) => message.Replace("“”", $"“{pair.Name}”");
    var expected = Format(ordinary);
    var party = Format(alternate);
    bool Allows(uint id, string prompt) => WorldVisitMenu.Match(pair.Id, id, pair.Name, prompt, expected, party);
    Check(Allows(pair.Id, expected), "唯一目标标准提示");
    Check(Allows(pair.Id, party.Replace("\n", "\r\n")), "分组提示与换行");
    Check(!Allows(pair.Id, $"传送到{pair.Name}？"), "不得确认无关传送");
    Check(!Allows(pair.Id, expected + "1"), "拒绝范围外附加文本");
    Check(!Allows(pair.Id, expected.Replace(pair.Name, "其他")), "拒绝其他提示");
    foreach (var row in same.Where(row => row.RowId != pair.Id)) Check(!Allows(row.RowId, expected), "历史同名编号不匹配");
    Check(!Allows(0, party), "无目标编号不确认");
}
var catalog = WorldVisitCatalog.Build(worlds);
HousingTests.Run(game, catalog, Check);
TravelReplay.Run(Check);
RecoveryTests.Run(Check);
if (args.Length > 1) TravelReplay.Logs(args.Skip(1), Check);
foreach (var (group, count, example) in new[] { ("陆行鸟", 8, "拉诺西亚"), ("莫古力", 8, "白银乡"),
    ("猫小胖", 7, "海猫茶屋"), ("豆豆柴", 6, "水晶塔") })
    Check(catalog.Count(w => w.District == group) == count && catalog.Single(w => w.Name == example).District == group,
        "合并数据中心后仍按原大区筛选 " + group);
Check(catalog.Single(w => w.Id == 1200 && w.Name == "亚马乌罗提").District == "豆豆柴", "合并前原区 104 的亚马乌罗提");
Check(new VisitWorld(0, "未知").District == "待核实", "未知服务器不冒充陆行鸟");
foreach (var (id, region) in new[] { (2u, "黑衣森林"), (8u, "拉诺西亚"), (9u, "萨纳兰"), (216u, "尤卡图拉尔") })
    Check(TravelCatalog.Region(game.Excel.GetSheet<Aetheryte>().GetRow(id).Territory.Value) == region, "地区 " + region);
Check(TravelCatalog.Region(null) == "其他地区", "地区缺失仍可显示");
var lobby = game.Excel.GetSheet<CustomTalk>().GetRow(721221);
var prompt = game.Excel.GetSheet<RawRow>(name: "custom/003/" + lobby.Name.ToString()).Single(x =>
    x.ReadStringColumn(0).ToString().EndsWith("_YESNO_Q")).ReadStringColumn(1).ToString();
Check(CompanyStop.Confirm(prompt, true, false) && !CompanyStop.Confirm(prompt, false, false) &&
    !CompanyStop.Confirm(prompt, true, true) && !CompanyStop.Confirm("是否提交？", true, false), "仅确认本次进军营");
foreach (var point in CompanyStop.All)
{
    Check(point.CanEnter(point.Company, point.Zone, point.Door) &&
        !point.CanEnter(0, point.Zone, point.Door) && !point.CanEnter(point.Company, point.Zone, point.Door + 1),
        "军籍、入口和地区必须一致");
    Check(game.Excel.GetSheet<TerritoryType>().GetRow(point.Barracks).PlaceName.Value.Name.ToString() == point.Name + "军营" &&
        game.Excel.GetSheet<EObj>().GetRow(point.Door).Data.RowId == lobby.RowId, "军营入口 " + point.Name);
    Check(game.Excel.GetSheet<ENpcResident>().GetRow(point.Officer).Singular.ToString() == point.Name + "人事负责人" &&
        levels.Any(x => x.Territory.RowId == point.Zone && x.Object.RowId == point.Officer &&
            Vector3.Distance(new(x.X, x.Y, x.Z), point.Desk) < .1f), "军票柜台 " + point.Name);
    var bgPath = game.Excel.GetSheet<TerritoryType>().GetRow(point.Zone).Bg.ToString();
    var file = point.Zone == 132 ? "planmap.lgb" : "planlive.lgb";
    var bytes = game.GetFile("bg/" + bgPath[..(bgPath.LastIndexOf('/') + 1)] + file)!.Data;
    var door = Enumerable.Range(48, bytes.Length - 51).Single(i => BitConverter.ToUInt32(bytes, i) == point.Door &&
        BitConverter.ToInt32(bytes, i - 48) == 45);
    Check(Vector3.Distance(point.Entrance, new(BitConverter.ToSingle(bytes, door - 36),
        BitConverter.ToSingle(bytes, door - 32), BitConverter.ToSingle(bytes, door - 28))) < .1f, "军营坐标 " + point.Name);
}
Check(catalog.Length > 2, "国服候选列表");
Check(catalog.DistinctBy(w => w.Name).Count() == catalog.Length && catalog.DistinctBy(w => w.Id).Count() == catalog.Length,
    "候选名称与编号唯一");
Check(catalog.Zip(catalog.Skip(1), (a,b) => PinyinOrder.Compare(a.Name, b.Name) < 0).All(v => v), "拼音排序");
Check(catalog.All(w => worlds.GetRow(w.Id).DataCenter.Value.Region.RowId == 5), "排除非国服记录");
foreach (var candidate in catalog)
{
    Check(WorldVisitCatalog.Resolve(catalog, " " + candidate.Name + " ", 1192) == candidate, "完整服名查找");
    var command = WorldVisitCatalog.Command(candidate.Id);
    Check(command == "/agworld " + candidate.Id, "快捷指令仅含数字编号");
    Check(WorldVisitCatalog.Resolve(catalog, command.Split(' ')[1], 1192) == candidate, "命令反查目标世界");
}
foreach (var pair in new[] { (Id: 1192u, Old: 1074u, Name: "水晶塔"), (Id: 1180u, Old: 1048u, Name: "太阳海岸") })
{
    var target = new VisitWorld(pair.Id, pair.Name);
    Check(WorldVisitCatalog.Resolve(catalog, pair.Name, 0) == target, "国服同名服定位");
    Check(worlds.GetRow(pair.Old).Name.ToString() == pair.Name && catalog.All(w => w.Id != pair.Old), "排除空大区的同名记录");
    Check(WorldVisitCatalog.Resolve(catalog, pair.Old.ToString(), pair.Id) == default, "按编号也拒绝旧服");
    foreach (var token in new[] { "home", " HOME ", "HoMe", "回原服", " 回原服 " })
    {
        Check(WorldVisitCatalog.Resolve(catalog, token, pair.Id) == target, "返回当前角色原服");
        Check(WorldVisitCatalog.Resolve(catalog, token, pair.Old) == default, "旧服不能作为原服");
        Check(WorldVisitCatalog.Resolve(catalog, token, 0) == default, "原服未就绪");
    }
    Check(WorldVisitCatalog.Resolve([target, new VisitWorld(pair.Old, pair.Name)], pair.Name, 0) == default, "同名歧义");
    Check(WorldVisitCatalog.Resolve([target, new VisitWorld(pair.Id, "重复编号")], pair.Id.ToString(), 0) == default, "编号歧义");
    Check(WorldVisitCatalog.Resolve([target, target], "home", pair.Id) == default, "返回原服遇重复");
    Check(!WorldVisitCatalog.Build([worlds.GetRow(pair.Id), worlds.GetRow(pair.Id)]).Any(), "重复有效名称不纳入列表");
}
foreach (var bad in new[] { "", "   ", "太阳", "水晶", "太阳海岸1", "太阳海岸 stop", "home1", "0", "65535", "4294967296", "-1", "1180.0", "/agworld 1192", "水晶塔\n/agworld 1180" })
    Check(WorldVisitCatalog.Resolve(catalog, bad, 1192) == default, "拒绝非完整命令参数");
foreach (var hub in new[] { (Id:8u, Zone:129u), (Id:2u, Zone:132u), (Id:9u, Zone:130u) })
{
    Check(WorldVisitCatalog.Hub(0, hub.Zone) == hub, "优先当前主城");
    Check(WorldVisitCatalog.Hub(777, hub.Zone) == hub, "无效偏好回退当前主城");
    foreach (var here in new uint[] { 0, 129, 132, 130, 177 })
        Check(WorldVisitCatalog.Hub(hub.Id, here) == hub, "指定水晶优先");
}
Check(WorldVisitCatalog.Hub(0, 177) == (8u,129u), "非主城默认海都");
var rooms = TravelCatalog.Rooms(game.Excel.GetSheet<Warp>(), game.Excel.GetSheet<Aetheryte>());
Check(rooms.Select(r => r.Id).SequenceEqual(new uint[] { 177, 178, 179, 429, 629, 843, 990, 1205 }),
    "国服八座旅馆均有零金币入口，目标为实际客房");
var prices = rooms.ToDictionary(r => r.Crystal, r => 100u);
prices[216] = 0;
Check(InnDesk.CanRequest(0, false, 0) && !InnDesk.CanRequest(1, false, 2999) &&
    InnDesk.CanRequest(1, false, 3000) && !InnDesk.CanRequest(2, true, 10000) &&
    !InnDesk.CanRequest(3, false, 10000), "前台仅在完全没有响应时限次重试");
var warps = game.Excel.GetSheet<Warp>();
var keepers = game.Excel.GetSheet<ENpcBase>();
foreach (var room in rooms)
{
    var desk = InnDesk.For(room.Id);
    var warp = warps.GetRow(room.Warp);
    var sheet = warp.WarpLogic.Value.WarpName.ToString();
    Check(warp.TerritoryType.RowId == room.Id && sheet.StartsWith("WarpInn", StringComparison.Ordinal), "对应旅馆脚本");
    var script = InnScript.Read(warp, game.Excel.GetSheet<RawRow>(name: "warp/" + sheet)) ??
        throw new InvalidOperationException("未识别旅馆脚本 " + sheet);
    Check(desk.Zone != 0 && desk.Zone != room.Id && desk.Matches(desk.Keeper, desk.Position) &&
          !desk.Matches(0, desk.Position) && !desk.Matches(desk.Keeper, desk.Position + new Vector3(4, 0, 0)),
          "前台定位和异地排除");
    foreach (var k in new[] { desk.Keeper, desk.Alternate }.Where(x => x != 0))
        Check(keepers.GetRow(k).ENpcData.ToArray().Any(x => x.RowId == room.Warp), "前台实际持有指定客房入口");
    var front = levels.Where(l => l.Type == 8 && (l.Object.RowId == desk.Keeper || l.Object.RowId == desk.Alternate) &&
        l.Territory.RowId == desk.Zone).ToArray();
    if (room.Id is not (178 or 629))
        Check(front.Any(l => desk.Matches(l.Object.RowId, new(l.X, l.Y, l.Z))), "可定位前台与游戏地点表一致");
    Check(script.Entry == (room.Id switch { 843 or 990 => "移动到休息室", 1205 => "去船头小屋", _ => "去客房" }) &&
          script.Select(["取消", script.Entry], false) == 1 &&
          script.Select(["取消", "询问有关客房内的禁止事项"], false) < 0 &&
          script.Select([script.Entry, script.Entry], false) < 0, "仅点选唯一客房项");
    Check(script.Lines.All(script.MatchesLine) && !script.MatchesLine("其他任务对话"), "限定旅馆脚本对白");
    var line = script.Lines[0];
    Check(script.Dialogue("前台", "前台", line) == line && script.Dialogue("前台", line, "前台") == line &&
          script.Dialogue("前台", "其他人", line) == null && script.Dialogue("前台", "前台", "其他对话") == null,
          "前台及对白必须同时匹配");
    if (script.Topic.Length > 0)
        Check(script.Select(["任务", script.Topic], true) == 1 && script.Select(["任务", script.Topic], false) < 0 &&
              script.Select([script.Topic, script.Topic], true) < 0, "兼任任务的前台只进入唯一旅馆话题");
    Check(!script.Confirms("要支付传送费吗？", true, true), "不接受额外支付弹窗");
    if (room.Id == 177)
        Check(desk.Zone == 128 && desk.Keeper == 1000974 &&
              script.MatchesLine("哟，这里是后桅旅店接待处。\n有什么需要帮忙的吗？啊哈哈！") &&
              script.Select(["去客房", "什么是“后桅旅店”？", "取消"], false) == 0, "海都前台对白和入住入口");
    if (room.Id == 990)
        Check(desk.Matches(1046835, new(-101.738f, 4.3575f, .757f)) &&
              script.MatchesLine("冒险者，欢迎回来！要直接进入休息室休息吗？"), "旧萨雷安剧情替换前台及动态称呼");
    Check(TravelCatalog.Choose(rooms, 0, room.City, prices) == room, "主城优先于异地低价");
    Check(TravelCatalog.Choose(rooms, 0, room.Id, prices) == room, "已在客房");
    Check(TravelCatalog.Choose(rooms, room.Id, 1186, prices) == room, "指定客房不改选");
    Check(TravelCatalog.Matches(room.Crystal, room.Town, room.Name, room.Name), "名称检索");
    Check(TravelCatalog.Matches(room.Crystal, room.Town, room.Name, room.Crystal.ToString()), "水晶编号检索");
    Check(TravelCatalog.Exact(rooms.Select(r => (r.Id, r.Name)), room.Name) == room.Id, "旅馆名唯一匹配");
}
Check(TravelCatalog.Choose(rooms, 0, 128, prices).Id == 177 && TravelCatalog.Choose(rooms, 0, 131, prices).Id == 178 &&
    TravelCatalog.Choose(rooms, 0, 133, prices).Id == 179, "三主城上下区均优先本城");
Check(TravelCatalog.Choose(rooms, 0, 1186, prices).Id == 1205 &&
    TravelCatalog.Choose(rooms, 1, 1186, prices).Id == 0 &&
    TravelCatalog.Choose(rooms, 0, 1186, new Dictionary<uint, uint>()).Id == 0, "无效偏好和空报价不猜测");
Check(TravelCatalog.Exact([(8, "同名"), (9, "同名")], "同名") == 0 &&
    TravelCatalog.Exact([(8, "海都")], "海") == 0 && TravelCatalog.Exact([(8, "海都")], "8") == 8,
    "搜索允许部分匹配，命令只接受唯一完整匹配");
Check(!TravelCatalog.Arrived(128, 128, 128, false) && TravelCatalog.Arrived(128, 128, 128, true) &&
    !TravelCatalog.Arrived(128, 177, 128, true) && TravelCatalog.Arrived(128, 177, 177, true),
    "同图传送核实过场，跨图目的地不靠中途换区判断");
Console.WriteLine($"PASS WorldVisitMenu · {checks} 项，国服候选 {catalog.Length} 个");
