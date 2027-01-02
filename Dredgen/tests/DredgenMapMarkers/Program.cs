using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.Interop;
using Probe = LocalToolkit.PvpFrontlineProbe;

namespace LocalToolkit;

// Stand-ins only for the unrelated player layer and the map window.
// WindowGroups exercises the complete game-map projection and territory aliases.
internal enum PvpRadarTeam { Unknown }
internal static class PvpAwareness { internal readonly record struct Contact(uint Id, float X, float Z, bool Enemy = false, int Hp = 100); }
internal static class PvpNativeMaps
{
    internal static bool MatchesTerritory(uint zone, uint other, uint mapId) =>
        zone == other || (zone, other, mapId) == (1273, 376, 167);
}

internal static unsafe partial class Program
{
    private static int checks;

    private static void Check(bool success, string name)
    {
        if (!success) throw new InvalidOperationException(name);
        checks++;
    }

    public static void Main()
    {
        const string game = "2026.11.25.0000.0000";
        Check(Probe.Supported(game), "本机国服版本与 API 结构");
        Check(PvpClientCompatibility.LimitLayout, "本机极限槽窗口和槽量字段布局");
        Check(!PvpClientCompatibility.Matches<LimitBreakController>(16, (nameof(LimitBreakController.IsPvP), 14)) &&
              !PvpClientCompatibility.Matches<LimitBreakController>(17, (nameof(LimitBreakController.IsPvP), 15)) &&
              !PvpClientCompatibility.Matches<LimitBreakController>(16, ("missing", 0)),
            "字段错位、结构大小改变或字段缺失时拒绝原生读取");
        foreach (int revision in new[] { 9744, 9794, 9870, 9871 })
            Check(PvpClientCompatibility.SupportsLayout(game, new(7, 58, 1, revision)), $"核实的客户端结构 {revision}");
        Check(!PvpClientCompatibility.SupportsLayout(game, new(7, 58, 1, 9745)) &&
              !PvpClientCompatibility.SupportsLayout(game, new(7, 58, 1, 9872)) &&
              !PvpClientCompatibility.SupportsLayout(game, new(7, 58, 2, 9871)) &&
              !PvpClientCompatibility.SupportsLayout("2026.11.26.0000.0000", new(7, 58, 1, 9871)) &&
              !PvpClientCompatibility.SupportsLayout(game, new(7, 58, 2, 9870)) &&
              !PvpClientCompatibility.SupportsLayout(game, null), "未知版本不能启用标记或极限槽读取");
        Check(!Probe.Supported("2026.11.26.0000.0000") && !Probe.Supported(null), "未知版本停止读取");
        Check(sizeof(Probe.Slot) == 24 && Marshal.OffsetOf<Probe.Slot>("Icon") == 8 &&
              Marshal.OffsetOf<Probe.Slot>("Z") == 20, "位置记录布局");
        var memory = stackalloc byte[13248];
        new Span<byte>(memory, 13248).Clear();
        var director = (ContentDirector*)memory;
        var slots = (Probe.Slot*)(memory + 0x2048);
        var agent = stackalloc AgentMap[1];
        *agent = default;
        Span<Probe.Marker> markers = stackalloc Probe.Marker[Probe.Capacity];
        Check(!Probe.TryMeasure("unknown", 1313, (ContentDirector*)1, (AgentMap*)1, [], out _),
            "版本不符时不解引用");
        Check(!Probe.TrySnapshot("unknown", 1313, (ContentDirector*)1, (AgentMap*)1, markers, out var count) &&
            count == 0, "绘图快照拒绝未知版本");
        Check(!Probe.TrySnapshot(game, 1313, null, agent, markers, out _) &&
            !Probe.TrySnapshot(game, 1313, director, null, markers, out _), "未取得战场或地图时不读取");
        foreach (var zone in new uint[] { 0, 729, 791, 1032, 1058, 250 })
        {
            Check(!Probe.TryMeasure(game, zone, (ContentDirector*)1, (AgentMap*)1, [], out _),
                $"非前线区域 {zone} 不尝试读取");
            Check(!Probe.TrySnapshot(game, zone, (ContentDirector*)1, (AgentMap*)1, markers, out _),
                $"非前线区域 {zone} 不进入绘图快照");
        }
        foreach (var (zone, map, content) in new (uint, uint, uint)[]
                 { (376, 167, 0xA029), (1273, 167, 0xA029), (431, 242, 0xA02C), (554, 296, 0xA02D),
                   (888, 568, 0xA02E), (1313, 1119, 0xA02F) })
        {
            director->ContentId = content;
            agent->CurrentTerritoryId = zone == 1273 ? 376u : zone;
            agent->CurrentMapId = map;
            Check(Probe.TryMeasure(game, zone, director, agent, [], out var empty) && empty == default,
                $"区域 {zone} 合法空表");
            Check(Probe.TrySnapshot(game, zone, director, agent, markers, out count) && count == 0,
                $"区域 {zone} 空快照");
            director->ContentId++;
            Check(!Probe.TryMeasure(game, zone, director, agent, [], out _), "跨场战场编号不匹配");
            Check(!Probe.TrySnapshot(game, zone, director, agent, markers, out _), "绘图拒绝战场编号不匹配");
            director->ContentId--;
            agent->CurrentMapId++;
            Check(!Probe.TryMeasure(game, zone, director, agent, [], out _), "当前地图不匹配");
            Check(!Probe.TrySnapshot(game, zone, director, agent, markers, out _), "绘图拒绝当前地图不匹配");
            agent->CurrentMapId--;
        }

        MapMarkerData* events = stackalloc MapMarkerData[52];
        Pointer<MapMarkerData>* published = stackalloc Pointer<MapMarkerData>[52];
        agent->EventMarkers.First = events;
        agent->EventMarkers.Last = agent->EventMarkers.End = events + 52;
        agent->EventMarkersPtrs.First = published;
        agent->EventMarkersPtrs.Last = agent->EventMarkersPtrs.End = published + 52;
        for (var i = 0; i < 48; ++i)
        {
            slots[i] = new() { Key = (ulong)i + 1, Icon = 60001, X = 20 + i, Z = 0 };
            events[i] = new() { IconId = 60001, TerritoryTypeId = 1313, Position = new(20 + i, 0, 0) };
            published[i] = events + i;
        }
        events[48] = new() { IconId = 60572, TerritoryTypeId = 1313, Position = new(10, 1, 2) };
        events[49] = new() { IconId = 70001, MapId = 1119, Radius = 5 };
        events[50] = new() { IconId = 70001, TerritoryTypeId = 888 };
        events[51] = new() { IconId = 70001, TerritoryTypeId = 1313, EndTimestamp = 1 };
        for (var i = 48; i < 52; ++i) published[i] = events + i;
        Probe.Known[] actors = [new(1, 0, true), new(100, 3, true), new(6, 0, false), new(48, 0, true)];
        Check(Probe.TryMeasure(game, 1313, director, agent, actors, out var full) &&
            full is { Occupied: 48, Valid: 48, Enemy: 3, Unconfirmed: 45, PublishedMatches: 48,
                Backing: 52, Published: 52, Current: 50, Points: 49, ByTerritory: 49 },
            "48 个有效位置不等于 48 名已确认敌人，基地、异区、范围和过期事件分开统计");
        Check(!Probe.TrySnapshot(game, 1313, director, agent, markers[..47], out count) && count == 0,
            "空间不足时不静默截断尾部人员");
        Check(Probe.TrySnapshot(game, 1313, director, agent, markers, out count) && count == 48 &&
            markers[0].Matches(1) && markers[2].Matches(100, 3) && markers[47].Matches(48) &&
            markers[47].IconId == 60001 && markers[47].World == new System.Numerics.Vector2(67, 0),
            "保留所有 48 个图标和坐标，支持对象及角色两种标识");
        agent->CurrentTerritoryId = 888;
        Check(!Probe.TrySnapshot(game, 1313, director, agent, markers, out count) && count == 0 &&
            markers[0].IconId == 0 && !markers[47].Matches(48), "区域错配后不残留任何旧位置或匹配键");
        agent->CurrentTerritoryId = 1313;
        slots[1].X = slots[0].X;
        Check(Probe.TrySnapshot(game, 1313, director, agent, markers, out count) && count == 48 &&
            markers[0].World == markers[1].World && markers[1].Matches(2), "同一图标同一位置的不同人员不合并");
        slots[1].Key = slots[0].Key;
        slots[2].Icon = 0;
        slots[3].Z = float.NaN;
        slots[4].X = float.PositiveInfinity;
        slots[5].Y = float.NaN;
        slots[6].X = -1025;
        slots[7].Key = 0xE0000000;
        published[8] = events + 9;
        published[9] = (MapMarkerData*)1;
        published[10] = (MapMarkerData*)((byte*)events + 1);
        published[11] = events + 52;
        Check(Probe.TryMeasure(game, 1313, director, agent, actors, out var mixed) &&
            mixed is { Occupied: 47, Valid: 43, Enemy: 2, Unconfirmed: 41, Published: 49, PublishedMatches: 39 },
            "单次匹配、重复发布、未对齐地址、越界地址、异常坐标和空槽");
        agent->EventMarkersPtrs.Last = published + 53;
        Check(!Probe.TryMeasure(game, 1313, director, agent, [], out _), "无效事件向量不能当作合法零人");
        Check(Probe.TrySnapshot(game, 1313, director, agent, markers, out count) && count == 42 &&
            markers[0].Matches(1) && !markers[1].Matches(0xE0000000) && markers[1].IconId != 0,
            "快照与事件表解耦，重复标识合并，异常位置略过，无身份的有效图标照常保留");
        agent->EventMarkersPtrs.Last = published;
        Check(Probe.TryMeasure(game, 1313, director, agent, [], out var unlisted) &&
            unlisted is { Published: 0, PublishedMatches: 0, Valid: 43, Unconfirmed: 43 },
            "未发布和有效槽位分开统计");
        new Span<Probe.Slot>(slots, Probe.Capacity).Clear();
        slots[0] = new() { Key = 17, Icon = 60360, X = 22, Z = -50 };
        slots[1] = new() { Key = 17, Icon = 60361, X = 23, Z = -51 };
        slots[2] = new() { Key = 17, Icon = 60360, X = float.NaN };
        slots[3] = new() { Icon = 60442 };
        slots[4] = new() { Icon = 1_000_000 };
        slots[5] = new() { Key = 0, Icon = 60360 };
        slots[6] = new() { Key = 0, Icon = 60360 };
        slots[7] = new() { Key = uint.MaxValue, Icon = 60360 };
        slots[8] = new() { Key = ulong.MaxValue, Icon = 60360 };
        Check(Probe.TrySnapshot(game, 1313, director, agent, markers, out count) && count == 5 &&
            markers[0].IconId == 60361 && markers[0].World == new System.Numerics.Vector2(23, -51) &&
            !markers[1].Matches(0) && !markers[3].Matches(uint.MaxValue) && !markers[4].Matches(ulong.MaxValue),
            "键迁移只保留一份有效图标，哨兵键不参与身份匹配，无关图标不发布");
        for (var i = 0; i < 9; i++) slots[i].Icon = 0;
        Check(Probe.TrySnapshot(game, 1313, director, agent, markers, out count) && count == 0 &&
            markers[0].IconId == 0 && !markers[0].Matches(17), "图标撤销立即失效，即使游戏仍保留旧坐标和角色键");
        CheckFieldSources();
        CheckBattlefieldJoin();
        CheckMovingDots();
        Console.WriteLine($"德瑞捷前线标记专项通过，共 {checks} 项。");
    }
}
