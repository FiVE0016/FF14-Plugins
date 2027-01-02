using System.Numerics;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using LocalToolkit;
using Lumina;
using Lumina.Data;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Entry = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentTelepotTownData.AetheryteEntry;

internal static class HousingTests
{
    internal static void Run(GameData game, VisitWorld[] worlds, System.Action<bool, string> check)
    {
        var api = new Data(game);
        CheckStreets(game, api, check);
        CheckListTiming(check);
        CheckHistory(worlds, check);
        QuickWorldVisit.Replay(api, worlds, check);
        var world = WorldVisitCatalog.Resolve(worlds, "太阳海岸", 0);
        HousingAddress Parse(string s) => HousingAddress.Parse(worlds, world.Id, s);
        check(Parse("太阳海岸 海都 1 31") == Parse("home 利姆萨·罗敏萨 海雾村 1区 31号") &&
            Parse("太阳海岸 海雾村 1 31") is { Division: 2, Valid: true }, "服务器、主城、住宅区和别名");
        foreach (var bad in new[] { "太阳 海都 1 1", "home 海都 高脚孤丘 1 1", "home 海都 0 1", "home 海都 1",
            "home 未知 1 1", "home 海都 31 1", "home 海都 1 0", "home 海都 1 61", "home 海都 1 1 2" })
            check(!Parse(bad).Valid, "拒绝不完整或冲突的地址 " + bad);
        var option = game.Excel.GetSheet<RawRow>(name: "transport/Aetheryte").GetRow(2).ReadStringColumn(1).ToString().Trim();
        check(option == "冒险者住宅区传送" && HousingMenu.Unique(option, ["取消", option]) == 1 &&
            HousingMenu.Unique(option, [option, option]) < 0, "只接受唯一原生入口");
        foreach (var d in HousingDistrict.All)
        {
            var town = game.Excel.GetSheet<TerritoryType>().GetRow(d.Zone);
            check(town.PlaceName.Value.Name.ToString() == d.Name &&
                game.Excel.GetSheet<Aetheryte>().GetRow(d.Hub).Territory.RowId == d.CityZone &&
                HousingMenu.HubCity(d.Hub, d.Zone) == d.CityZone && d.Point != default, "主城与住宅区配对");
            var nodes = HousingNetwork.Nodes(api, d.Zone);
            check(nodes.Length == (d.Zone == 979 ? 18 : 16), "住宅区分区传送网");
            CheckList(game, nodes, check);
            CheckFlags(api, nodes, world.Id, check);
            for (var i = 1; i <= 60; ++i)
            {
                var ward = (i - 1) % 30 + 1;
                var a = Parse($"太阳海岸 {d.City} {d.Name} {ward} {i}");
                var prompt = $"要移动到{d.Name}第{ward}区吗？";
                check(a.InWard(world.Id, d.Zone, ward) && !a.InWard(0, d.Zone, ward) && !a.InWard(world.Id, d.Zone, ward + 1) &&
                    HousingMenu.WardNumber(ward - 1) == ward && HousingMenu.MatchesPrompt(d.Name, ward, prompt, prompt) &&
                    !HousingMenu.MatchesPrompt(d.Name, ward, prompt, prompt + "？"), "复核服务器、区号和确认框");
                var door = HousingPlots.Entrance(api, d.Zone, i)!.Value;
                check(HousingPlots.Placard(api, d.Zone, i) != 0 && HousingPlots.Sign(api, d.Zone, i) != null &&
                    a.Division == (i > 30 ? 2 : 1), "地块与住宅分区");
                var other = 3 - a.Division;
                var point = HousingNetwork.Approach(api, d.Zone, other, door)!.Value;
                check(HousingNetwork.Pair(api, a, other, door, point, out var from, out var to) &&
                    from.Division == other && to.Division == a.Division &&
                    HousingNetwork.Arrived(to, a.Division, to.Arrival) && !HousingNetwork.Arrived(to, other, to.Arrival),
                    "跨分区到达后验证落点");
                var src = Row(from);
                var dest = Row(to);
                int Index(int current, params Entry[] rows) => HousingNetwork.Index(rows, current, from, to, out _);
                check(Index(0, src, dest) == 1 && Index(1, dest, src) == 0 &&
                    Index(0, src, dest with { IsCurrent = true }) == 1 &&
                    Index(1, src with { IsCurrent = true }, dest) < 0 &&
                    Index(-1, src, dest) < 0 && Index(255, src, dest) < 0 && Index(0, src) < 0 &&
                    Index(0, src, dest, dest) < 0 && Index(0, src, dest, src) < 0 &&
                    Index(0, src, dest with { IsLocked = true }) < 0 && Index(0, src, dest with { IsUnusable = true }) < 0 &&
                    Index(0, src with { AetheryteId = (ushort)from.Id }, dest) < 0 &&
                    Index(0, src, dest with { AetheryteId = (ushort)to.Id }) < 0 &&
                    Index(0, src, dest with { TerritoryTypeId = 0 }) < 0 &&
                    Index(0, src, dest with { PlaceNameId2 = src.PlaceNameId }) < 0 &&
                    Index(0, src, dest with { LevelId = from.Level }) < 0, "传送行按实时身份核对");

                var street = HousingPlots.Street(api, d.Zone, i)!.Value;
                var same = nodes.Where(n => n.Division == a.Division).ToArray();
                var nearest = same.OrderBy(n => Vector3.DistanceSquared(n.Arrival, street)).ThenBy(n => n.Id).First();
                var far = same.MaxBy(n => Vector3.DistanceSquared(n.Position, street));
                Vector3? Shortcut(Vector3 here) => HousingNetwork.Shortcut(api, a, a.Division, here, door);
                check(Shortcut(far.Position) == far.Position &&
                    HousingNetwork.Pair(api, a, a.Division, door, far.Position, out var start, out var end) &&
                    start == far && end == nearest && start != end &&
                    Vector3.Distance(street, start.Position) >= 60 + Vector3.Distance(street, end.Arrival),
                    "同分区只允许登乘附近、确实缩短到街道入口步行的中转");
                check(Shortcut(door) == null && Shortcut(street) == null && Shortcut(nearest.Position) == null &&
                    Shortcut(new(float.NaN, 0, 0)) == null && Shortcut(far.Position + new Vector3(0, 80, 0)) == null &&
                    HousingNetwork.Shortcut(api, a, other, far.Position, door) == null &&
                    HousingNetwork.Shortcut(api, a, a.Division, far.Position, street) == null &&
                    !HousingNetwork.Pair(api, a, a.Division, door, nearest.Position, out _, out _),
                    "不绕路、不选本地站、不跨错分区、不接受错误门点");
                var origin = Row(far, true);
                var destination = Row(nearest, false);
                int SameIndex(params Entry[] rows) => HousingNetwork.Index(rows, 0, far, nearest, out _);
                check(SameIndex(origin, destination) == 1 && SameIndex(destination, origin) < 0 &&
                    HousingNetwork.Index([destination, origin], 1, far, nearest, out _) == 0 &&
                    SameIndex(origin, origin with { IsCurrent = false }, destination) < 0 &&
                    SameIndex(origin, destination, destination) < 0 && SameIndex(origin, destination with { IsLocked = true }) < 0 &&
                    SameIndex(origin, destination with { IsUnusable = true }) < 0 &&
                    SameIndex(destination with { IsCurrent = true }, origin with { IsCurrent = false }) < 0,
                    "同分区仍须唯一核实来源、目标、可用状态和菜单行");
                check(HousingNetwork.Arrived(far, nearest, a.Division, nearest.Arrival) &&
                    !HousingNetwork.Arrived(far, nearest, a.Division, far.Position) &&
                    !HousingNetwork.Arrived(far, nearest, a.Division, far.Arrival) &&
                    !HousingNetwork.Arrived(far, nearest, other, nearest.Arrival) &&
                    !HousingNetwork.Arrived(far, far, a.Division, far.Arrival),
                    "同区原地或分区错误不算抵达");
            }
        }
    }

    // The native housing branch leaves LevelId at zero. IsCurrent can be clear on every row.
    private static Entry Row(HousingNetwork.Node n, bool marked = false) => new()
    {
        AetheryteId = n.Id, TerritoryTypeId = (ushort)n.Zone, PlaceNameId = (ushort)n.Place,
        PlaceNameId2 = (ushort)n.Place, IsCurrent = marked
    };

    private static void CheckFlags(IDataManager api, HousingNetwork.Node[] nodes, uint world, System.Action<bool, string> check)
    {
        static Vector2 XZ(Vector3 p) => new(p.X, p.Z);
        var zone = nodes[0].Zone;
        var plots = api.GetSubrowExcelSheet<HousingMapMarkerInfo>().GetRow(zone);
        foreach (var division in new[] { 1, 2 })
        {
            var other = 3 - division;
            var map = plots[(ushort)((division - 1) * 30)].Map.RowId;
            var opposite = plots[(ushort)((other - 1) * 30)].Map.RowId;
            var local = nodes.Where(n => n.Division == division).ToArray();
            var streets = Enumerable.Range((division - 1) * 30 + 1, 30).Select(i => HousingPlots.Street(api, zone, i)!.Value);
            var here = streets.MaxBy(p => local.Min(n => Vector3.DistanceSquared(n.Position, p)));
            var start = local.OrderBy(n => Vector3.DistanceSquared(n.Position, here)).ThenBy(n => n.Id).First();
            HousingNetwork.FlagHop? Plan(Vector3 p, uint pinMap, Vector2 pin, int ward = 27) =>
                HousingNetwork.FindFlag(api, 12, world, zone, ward, division, map, p, pinMap, pin);
            foreach (var dest in nodes.Where(n => n.Division == other))
            {
                var pin = XZ(dest.Arrival);
                var hop = Plan(here, opposite, pin) ?? throw new InvalidOperationException("无法规划至 " + dest.Name);
                check(hop.Cross && hop.From == start && hop.To == dest && hop.Map == opposite &&
                    hop.Ward == 27 && hop.Approach > 35 && hop.Remaining == 0 &&
                    Plan(here, map, pin) == (hop with { FlagMap = map }) &&
                    Plan(start.Position, opposite, pin) == (hop with { Approach = 0 }),
                    "五住宅区双向跨分区，远端起点未加载、保留出发地图的旗标仍按唯一世界坐标规划");
                check(hop.Matches(12, world, zone, 27, division, map) &&
                    !hop.Matches(13, world, zone, 27, division, map) &&
                    !hop.Matches(12, world + 1, zone, 27, division, map) &&
                    !hop.Matches(12, world, zone, 28, division, map) &&
                    !hop.Matches(12, world, zone, 27, other, opposite) &&
                    !hop.Matches(12, world, zone, 27, division, opposite),
                    "旗标中转锁定角色、世界、小区、出发分区和地图");
                check(HousingNetwork.Index([Row(dest), Row(start)], 1, hop.From, hop.To, out _) == 0 &&
                    HousingNetwork.Index([Row(start), Row(dest) with { IsUnusable = true }], 0, hop.From, hop.To, out _) < 0 &&
                    HousingNetwork.Arrived(hop.From, hop.To, other, dest.Arrival) &&
                    !HousingNetwork.Arrived(hop.From, hop.To, division, dest.Arrival) &&
                    !HousingNetwork.Arrived(hop.From, hop.To, other, start.Position),
                    "旗标使用真实住宅菜单行序，拒绝不可用站，落地同时核分区及落点");
            }
            foreach (var dest in local)
            {
                var far = local.MaxBy(n => Vector3.DistanceSquared(n.Position, dest.Arrival));
                var pin = XZ(dest.Arrival);
                check(Plan(far.Position, map, pin) is { Cross: false } hop && hop.From == far && hop.To == dest &&
                    Plan(dest.Position, map, pin) == null && Plan(dest.Arrival, map, pin) == null,
                    "本区按进站与出站位置选点，近处或同站不绕行");
            }
            var target = XZ(nodes.First(n => n.Division == other).Arrival);
            check(Plan(here, opposite, target, 0) == null && Plan(here, opposite, target, 31) == null &&
                Plan(here, 0, target) == null && Plan(here, uint.MaxValue, target) == null &&
                Plan(here, opposite, XZ(start.Position)) == null &&
                Plan(here, map, new(-340, -340)) == null && Plan(here, map, new(float.NaN, 0)) == null &&
                Plan(here, map, new(-1800, -1800)) == null && Plan(new(float.NaN, 0, 0), opposite, target) == null,
                "不猜区号，不接受地图冲突、覆盖重叠、越界或无效坐标");
        }
    }

    private static void CheckList(GameData game, HousingNetwork.Node[] nodes, System.Action<bool, string> check)
    {
        var sheet = game.Excel.GetSheet<HousingAethernet>();
        var ordered = nodes.OrderBy(n => sheet.GetRow(n.Id).Order).ToArray();
        var rows = ordered.Select(n => Row(n)).ToArray();
        var reversed = rows.Reverse().ToArray();
        for (int i = 0; i < rows.Length; ++i)
        for (int j = 0; j < rows.Length; ++j)
        {
            var from = ordered[i];
            var to = ordered[j];
            var allowed = from.Division != to.Division || (i != j && Vector3.DistanceSquared(from.Position, to.Arrival) >= 60 * 60);
            var index = HousingNetwork.Index(rows, i, from, to, out var reason);
            var other = HousingNetwork.Index(reversed, rows.Length - i - 1, from, to, out _);
            check(index == (allowed ? j : -1) && other == (allowed ? rows.Length - j - 1 : -1),
                $"住宅列表 {from.Id} → {to.Id} 顺序与倒序，{reason}");
        }
        if (ordered[0].Zone != 340) return;
        int bridge = Array.FindIndex(ordered, n => n.Id == 1966103);
        int southwest = Array.FindIndex(ordered, n => n.Id == 1966101);
        int extension = Array.FindIndex(ordered, n => n.Id == 1966108);
        rows[southwest].IsCurrent = true;
        var source = ordered[bridge];
        var target = ordered[extension];
        check(source.Division == 1 && target.Division == 2 && ordered[southwest].Division == 1 &&
            HousingNetwork.Index(rows, bridge, source, target, out _) == extension &&
            HousingNetwork.Index(rows, southwest, source, target, out _) < 0,
            "紫水栈桥到扩建区西南区，忽略普通区西南区的独立标记");
        rows[extension].IsLocked = true;
        check(HousingNetwork.Index(rows, bridge, source, target, out _) < 0,
            "扩建区西南区不可用时不改选普通区西南区");
    }

    private static void CheckHistory(VisitWorld[] worlds, System.Action<bool, string> check)
    {
        var saved = new Dictionary<ulong, string[]>();
        HousingAddress[] Read(ulong owner = 1) => HousingHistory.Read(saved, owner, worlds);
        var first = new HousingAddress(worlds[0], HousingDistrict.All[1], 17, 44);
        for (var i = 1; i <= 12; ++i)
            saved[1] = HousingHistory.Prepend(Read(), first with { Plot = i });
        check(Read().Length == 10 && Read()[0].Plot == 12 && Read()[9].Plot == 3, "默认保留最近 10 个地址");
        var again = Read()[5];
        saved[1] = HousingHistory.Prepend(Read(), again);
        check(Read()[0] == again && Read()[1].Plot == 12 && Read()[9].Plot == 3 &&
            Read().Distinct().Count() == 10, "重复地址置顶，不挤掉其他记录");
        saved[2] = [first.HistoryKey, (first with { World = worlds[1] }).HistoryKey];
        check(Read(2).Length == 2 && Read(2)[0].Division == 2 && Read(2)[1].World == worlds[1] &&
            Read()[0] == again && Read(3).Length == 0 && Read(0).Length == 0, "按角色隔离、同门牌区分具体服务器");
        saved[1] = [null!, "", "1/340/17/44", "bad", (first with { Plot = 61 }).HistoryKey, first.HistoryKey, first.HistoryKey];
        check(Read().SequenceEqual([first]), "过滤无效服务器、无效门牌及重复记录");

        var previous = Enumerable.Range(1, 15).Select(plot => first with { Plot = plot }).ToArray();
        saved[1] = HousingHistory.Prepend(previous, first, 13);
        check(saved[1].Length == 13 && HousingHistory.Read(saved, 1, worlds, 13)
            .SequenceEqual(previous.Prepend(first).Take(13)), "上限可超过 10，写入时淘汰最旧的地址");
        saved[1] = ["bad", first.HistoryKey, .. saved[1]];
        check(HousingHistory.Read(saved, 1, worlds, 3).SequenceEqual([first, previous[0], previous[1]]),
            "调低上限后只读最近的有效地址，重复项不占名额");
        check(HousingHistory.Read(saved, 1, worlds, 0).SequenceEqual([first]) &&
            HousingHistory.Prepend(previous, first, -1).SequenceEqual([first.HistoryKey]),
            "非正数上限按 1 处理，保留最新地址");
        saved[1] = HousingHistory.Prepend([previous[0], first, .. previous], first, int.MaxValue);
        check(saved[1].Length == previous.Length + 1 && HousingHistory.Read(saved, 1, worlds, int.MaxValue)
            .SequenceEqual(previous.Prepend(first)), "最大上限按实际条目数处理，置顶并去重后保留全部地址");
    }

    private static void CheckListTiming(System.Action<bool, string> check)
    {
        var list = new HousingNetwork.ListCheck();
        check(!list.Ready(0, 6, 11, 16) && !list.Ready(150, 6, 11, 16) && list.Ready(300, 6, 11, 16) &&
            !list.Ready(450, 6, -1, 16) && !list.Ready(600, 6, 11, 16) &&
            !list.Ready(900, 6, 10, 16) && !list.Ready(1200, 5, 10, 16) &&
            !list.Ready(1500, 5, 10, 15) && !list.Ready(1749, 5, 10, 15) && list.Ready(1750, 5, 10, 15),
            "当前站、目标行或行数变化时重新计时");
        list.Reset();
        check(!list.Ready(2100, 5, 10, 15) && !list.Ready(2400, 5, 5, 15), "重新开窗不继承上次核验结果");
    }

    private static void CheckStreets(GameData game, IDataManager api, System.Action<bool, string> check)
    {
        check(HousingPlots.Street(api, 340, 0) == null && HousingPlots.Street(api, 340, 61) == null &&
            HousingPlots.Street(api, 132, 1) == null, "无效地块或非住宅区没有街道入口");
        foreach (uint zone in new uint[] { 339, 340, 341, 641, 979 })
        {
            var bg = game.Excel.GetSheet<TerritoryType>().GetRow(zone).Bg.ToString();
            var layout = game.GetFile<LgbFile>("bg/" + bg[..(bg.LastIndexOf('/') + 1)] + "planmap.lgb")!;
            var seen = new HashSet<Vector3>();
            foreach (var half in new[] { 0, 1 })
            {
                var layer = (zone == 341 ? "LVD_escape_0" : "LVD_stackpop_0") + (half + 1);
                var entries = layout.Layers.Single(l => l.Name == layer).InstanceObjects;
                var plots = Enumerable.Range(1 + half * 30, 30).ToArray();
                foreach (var plot in plots)
                {
                    var original = entries[(plot - 1) % 30];
                    var p = original.Transform.Translation;
                    var door = HousingPlots.Entrance(api, zone, plot)!.Value;
                    var sign = HousingPlots.Sign(api, zone, plot)!.Value;
                    check(original.AssetType == LayerEntryType.PopRange &&
                        HousingPlots.Street(api, zone, plot) is { } street && street == new Vector3(p.X, p.Y, p.Z) &&
                        seen.Add(street) && Vector3.Distance(street, door) is >= 6 and <= 25 &&
                        Vector3.Distance(street, sign) is >= 2 and <= 8 &&
                        plots.MinBy(i => Vector3.DistanceSquared(HousingPlots.Sign(api, zone, i)!.Value, street)) == plot,
                        "五区本区及扩建区均使用与告示牌唯一对应的原生街道点");
                }

                // Mutate only the offline fixture. New service instances must re-read
                // it and keep the independent door, shard and opposite division intact.
                var level = game.Excel.GetSheet<HousingAethernet>().First(x => x.TerritoryType.RowId == zone).Level.RowId;
                var other = half == 0 ? 31 : 1;
                var first = entries[0];
                var second = entries[1];
                void Reject(string why)
                {
                    var invalid = new Data(game, layout);
                    check(HousingPlots.Street(invalid, zone, plots[0]) == null &&
                        HousingPlots.Street(invalid, zone, other) == HousingPlots.Street(api, zone, other) &&
                        HousingPlots.Entrance(invalid, zone, plots[0]) == HousingPlots.Entrance(api, zone, plots[0]) &&
                        HousingPlots.Shard(invalid, zone, level) == HousingPlots.Shard(api, zone, level), why);
                }
                try
                {
                    (entries[0], entries[1]) = (second, first);
                    Reject("拒绝错序街道点");
                    (entries[0], entries[1]) = (first, second);
                    entries[0].InstanceId = second.InstanceId;
                    Reject("街道点编号重复不影响门口和水晶");
                    entries[0] = first;
                    entries[0].Transform.Translation.Y = float.NaN;
                    Reject("拒绝无效街道高度");
                    entries[0] = first;
                    entries[0].AssetType = LayerEntryType.EventObject;
                    Reject("拒绝将场景物当作街道点");
                }
                finally { (entries[0], entries[1]) = (first, second); }
            }
        }
    }

    private sealed class Data(GameData game, LgbFile? layout = null) : IDataManager
    {
        public ClientLanguage Language => default;
        public GameData GameData => game;
        public ExcelModule Excel => game.Excel;
        public bool HasModifiedGameDataFiles => false;
        public ExcelSheet<T> GetExcelSheet<T>(ClientLanguage? language = null, string? name = null)
            where T : struct, IExcelRow<T> => Excel.GetSheet<T>(name: name);
        public SubrowExcelSheet<T> GetSubrowExcelSheet<T>(ClientLanguage? language = null, string? name = null)
            where T : struct, IExcelSubrow<T> => Excel.GetSubrowSheet<T>(name: name);
        public FileResource? GetFile(string path) => game.GetFile<FileResource>(path);
        public T? GetFile<T>(string path) where T : FileResource => layout as T ?? game.GetFile<T>(path);
        public Task<T> GetFileAsync<T>(string path, CancellationToken cancellationToken) where T : FileResource =>
            throw new NotSupportedException();
        public bool FileExists(string path) => game.FileExists(path);
    }
}
