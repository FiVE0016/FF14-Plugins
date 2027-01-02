using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.Interop;
using Probe = LocalToolkit.PvpFrontlineProbe;
using static LocalToolkit.PvpBattlefield;

namespace LocalToolkit;

internal static unsafe partial class Program
{
    // These are synthetic scenes with the counts observed in the CN 1313 duty.
    // The diagnostic log contains no player identity or coordinates.
    private static void CheckFieldSources()
    {
        AgentMap agent = default;
        agent.CurrentTerritoryId = agent.SelectedTerritoryId = 1313;
        agent.CurrentMapId = agent.SelectedMapId = 1119;
        agent.CurrentMapSizeFactor = agent.SelectedMapSizeFactor = 100;
        agent.CurrentMapSizeFactorFloat = agent.SelectedMapSizeFactorFloat = 1;
        agent.AddMapMarker(new(-43, 2, 46), 60474);
        agent.AddMiniMapMarker(new(-44, 3, 47), 60475);
        agent.TempMapMarkerCount = 1;
        agent.TempMapMarkers[0].MapMarker.IconId = 60476;
        agent.TempMapMarkers[0].MapMarker.X = 16;
        agent.TempMapMarkers[0].MapMarker.Y = -32;
        var entries = stackalloc MapMarkerData[38];
        var listed = stackalloc Pointer<MapMarkerData>[38];
        agent.EventMarkers.First = entries;
        agent.EventMarkers.End = agent.EventMarkers.Last = entries + 38;
        agent.EventMarkersPtrs.First = listed;
        agent.EventMarkersPtrs.End = agent.EventMarkersPtrs.Last = listed + 38;
        for (var i = 0; i < 38; i++)
        {
            entries[i] = new() { IconId = 60360, TerritoryTypeId = 1313, Position = new(i, 0, 2) };
            listed[i] = entries + i;
        }
        entries[36].IconId = 60585;
        entries[37].IconId = 60590;
        var map = &agent;
        PvpFieldMarker[] Read(bool area, bool mini, UI3DModule* scene = null) =>
            PvpFieldReader.Collect(1313, 1, PvpRadarTeam.Unknown, [1], null, map, scene, area, mini);

        var both = Read(true, true);
        Check(both.Length == 41 && both.Count(x => x.IconId == 60360) == 36 &&
            both.Any(x => x.IconId == 60585) && both.Any(x => x.IconId == 60590) &&
            both.Any(x => x.IconId == 60476 && x.World == new Vector2(1, -2)),
            "采集实时事件、归属、临时标记和小地图的各路数据");
        var savedSite = entries[37];
        entries[37] = new() { IconId = 60599, TerritoryTypeId = 1313, Position = new(0, 0, 286) };
        Check(Read(true, false).Count(x => x.IconId == 60599 && !x.Person) == 1,
            "已发布基地标记提供本局阵营，不能算作玩家或占领资源");
        entries[37] = savedSite;
        Check(Read(true, false) is { Length: 40 } big && big.All(x => x.IconId != 60475),
            "小地图未刷新时不借用上帧小地图图标");
        Check(Read(false, true) is [{ IconId: 60475, World.X: -44, World.Y: 47 }],
            "关闭大地图后保留当前小图，排除 38 行旧事件、普通和临时大地图标记");
        Check(Read(false, false).Length == 0, "大小地图均关闭时清空过期表");
        var live = Enumerable.Range(1, 33).Select(i => new Probe.Marker(new(i, 60), 60361, (ulong)i)).ToArray();
        var rows = Merge(live, [], Read(false, true), [], [], out var stats);
        Check(stats is { Slots: 33, Linked: 0, Separate: 33, Combined: 34 } &&
            rows.Count(x => x.Person && x.IconId == 60361) == 33 && rows.All(x => x.IconId != 60360),
            "关图后 33 个新位置不与旧事件混用，仍可保留实时小图标记");
        entries[0].Position.X = -97;
        Check(Read(true, false).Count(x => x.World == new Vector2(-97, 2)) == 1,
            "重开地图重新读取已变动坐标");
        agent.CurrentTerritoryId = 888;
        Check(Read(true, true).Length == 0, "离场后一并拦截异区大小图标记");
        agent.CurrentTerritoryId = 1313;

        entries[1] = entries[0];
        listed[2] = entries;
        var pos = entries[0].Position;
        static int Overlapping(PvpFieldMarker[] group) =>
            group.Count(p => p.IconId == 60360 && p.World == new Vector2(-97, 2));
        Check(Overlapping(Read(true, false)) == 2,
            "两个不同事件恰好同位同图标必须保留两点，重复指向同一事件的指针仅计一次");
        agent.AddMapMarker(pos, 60360);
        agent.AddMapMarker(pos, 60360);
        agent.AddMiniMapMarker(pos, 60360);
        agent.AddMiniMapMarker(pos, 60360);
        agent.AddMiniMapMarker(pos, 60360);
        agent.AddMiniMapMarker(pos, 60589);
        Check(Overlapping(Read(true, false)) == 2 && Overlapping(Read(false, true)) == 3,
            "大小图各自保留整批同图标同位置人数，大图与同位事件只合并一次");
        var overlap = Read(true, true);
        Check(Overlapping(overlap) == 3 && overlap.Count(x => x.IconId == 60589) == 1,
            "两张图和事件表三路去重不丢同位的第三人及资源点");
        agent.EventMarkersPtrs.Last = listed;
        Check(Overlapping(Read(true, false)) == 2, "即使失去事件表，大地图本身仍能保留两点");

        UI3DModule scene = default;
        BattleChara member = default;
        member.EntityId = 99;
        member.ObjectKind = ObjectKind.Pc;
        member.Position = new(222, 7, -160);
        fixed (UI3DModule.MemberInfo* info = scene.MemberInfos)
        {
            info->BattleChara = &member;
            info->IconId = 60403;
            info->MapId = 1119;
            scene.MemberInfoPointers[0] = info;
            scene.MemberInfoPointers[1] = info;
            scene.MemberInfoPointers[2] = (UI3DModule.MemberInfo*)((byte*)info + 1);
            scene.MemberInfoCount = 3;
            Check(Read(false, false, &scene) is [{ EntityId: 99, Person: true, IconId: 60403,
                World.X: 222, World.Y: -160 }], "独立成员列表保留远处队员，去重并跳过未对齐条目");
            info->MapId = 568;
            Check(Read(false, false, &scene).Length == 0, "远处成员转到其他地图不保留旧位置");
        }
    }

    private static void CheckBattlefieldJoin()
    {
        Vector2 at = new(51.5f, -32);
        PvpFieldMarker Symbol(uint icon = 60360, uint id = 0, uint tint = 0) =>
            new(at, icon, 0, 0, PvpRadarTeam.Unknown, id, false) { Person = id != 0, Tint = tint };
        var slots = Enumerable.Range(1, 48).Select(i => new Probe.Marker(at, 60360, (ulong)i)).ToArray();
        Identity[] loaded = [new(101, 1, 999), new(102, 998, 2), new(103, 997, 996)];
        var points = Enumerable.Repeat(Symbol(), 48).ToArray();
        var area = points.Select((p, n) => p with { Published = true, Tint = 0xFF000001u + (uint)n }).ToArray();
        var result = Merge(slots, loaded, points, area, points, out var coverage);
        Check(coverage == new Coverage(48, 2, 46, 48, 48, 48) && result.Length == 48 &&
            result.All(x => x.Person && x.FromSlot && x.Published && x.World == at && x.IconId == 60360),
            "同图标同位置 48 人逐批与场地、大图、小图一一合并，保留地图备份位置");
        Check(result[0].EntityId == 101 && result[1].EntityId == 102 &&
            result.Skip(2).All(x => x.EntityId == 0), "仅精确标识可关联实体，未匹配点不臆测身份");
        Check(result.Select(x => x.Tint).Order().SequenceEqual(area.Select(x => x.Tint)),
            "未染色的小地图不会抹掉 48 份原生颜色");
        result = Merge(slots.AsSpan(0, 2), loaded, [],
            [Symbol(id: 102, tint: 0xFFFF0000), Symbol(id: 101, tint: 0xFF0000FF)], [], out coverage);
        Check(coverage.Combined == 2 && result[0].Tint == 0xFF0000FF && result[1].Tint == 0xFFFF0000,
            "同位同图标且发布顺序颠倒时，按已知身份对应颜色");
        result = Merge(slots.AsSpan(0, 1), loaded, [Symbol(id: 102), Symbol(60589)], [], [], out _);
        Check(result.Length == 3 && result.Count(x => x.Person) == 2 && result.Count(x => x.IconId == 60589) == 1,
            "不同已知实体及同一位置的资源图标各自保留");
        result = Merge([], [], [Symbol()], [Symbol(), Symbol()], [Symbol(), Symbol(), Symbol()], out coverage);
        Check(result.Length == 3 && coverage is { Slots: 0, Area: 2, Mini: 3, Combined: 3 },
            "缺少 48 槽时按各批最大重叠人数保留所有位置");
        result = Merge(slots.AsSpan(0, 1), [], [],
            [Symbol() with { World = at + new Vector2(.0625f, .0625f), Radius = 60, SecondaryIconId = 60931 }],
            [Symbol() with { World = at + new Vector2(.125f, 0) }], out _);
        Check(result.Length == 2 && result[0] is { FromSlot: true, SecondaryIconId: 60931, Radius: 0 },
            "容忍十六分之一米投影误差，保留副图标，人员不带范围，另一位置单独保留");
        result = Merge([], [], [], [Symbol(60442), Symbol(60561), Symbol(60474), Symbol(60936)],
            [Symbol(60442, id: 1), Symbol(63904)], out _);
        Check(result.Select(x => x.IconId).Order().SequenceEqual(new uint[] {60442, 60474, 60936, 63904}),
            "排除非人员地名和另绘旗标，保留场景标记与人员");
        result = Merge([], [], [Symbol()], [Symbol(id: 53) with { Dead = true }], [], out _);
        Check(result is [{ Person: true, EntityId: 53, Dead: true, Radius: 0 }],
            "原生匿名位置与补充身份合并后保留人员、阵亡信息");
        Check(Merge([], [], [], [], [], out coverage).Length == 0 && coverage == default,
            "空帧彻底移除之前的候选点与覆盖统计");
    }
}
