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
                static Entry Row(HousingNetwork.Node n, bool current) => new() { IsCurrent = current, LevelId = n.Level,
                    TerritoryTypeId = (ushort)n.Zone, AetheryteId = n.Id, PlaceNameId = (ushort)n.Place };
                var src = Row(from, true);
                var dest = Row(to, false);
                int Index(params Entry[] rows) => HousingNetwork.Index(rows, from, to, out _);
                check(Index(src, dest) == 1 && Index(dest, src) == 0 && Index(src, dest, dest) < 0 &&
                    Index(src, dest with { IsLocked = true }) < 0 && Index(src, dest with { IsUnusable = true }) < 0 &&
                    Index(src, dest with { LevelId = from.Level }) < 0, "传送行按实时身份核对");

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
                int SameIndex(params Entry[] rows) => HousingNetwork.Index(rows, far, nearest, out _);
                check(SameIndex(origin, destination) == 1 && SameIndex(destination, origin) == 0 &&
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
