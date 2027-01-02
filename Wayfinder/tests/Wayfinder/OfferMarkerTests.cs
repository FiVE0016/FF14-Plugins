using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.STD.ContainerInterface;

namespace Wayfinder.OfflineTests;

internal static partial class Program
{
    private static unsafe void OfferMarkerTests()
    {
        const ushort area = 1185;
        static bool Has(Map* map, CatalogQuest quest) => QuestCatalog.HasOfferMarker(quest, area, map);
        var quest = new CatalogQuest(70701, "未接任务", area, 90, 100001, "发放人",
            default, false, false, false, false, "", "") { IssuerLevel = 1234, AvailableIcon = 71001 };
        var other = quest with { Id = 70702, IssuerLevel = 1235 };

        // Construct the same sentinel list and per-group vectors the native reader walks.
        Map map = default;
        ref var groups = ref map.UnacceptedQuestMarkers.WithOps;
        IStdList<MarkerInfo>.Node* nodes = stackalloc IStdList<MarkerInfo>.Node[3];
        MapMarkerData* items = stackalloc MapMarkerData[10];
        groups.Head = nodes;
        groups.Size = 2;
        for (int i = 0; i < 3; i++)
        {
            nodes[i] = default;
            nodes[i].Previous = nodes + (i + 2) % 3;
            nodes[i].Next = nodes + (i + 1) % 3;
        }
        ref var first = ref nodes[1].Value;
        ref var second = ref nodes[2].Value;
        first.ObjectiveId = 5165;
        second.ObjectiveId = other.Id;
        ref var a = ref first.MarkerData.WithOps;
        ref var b = ref second.MarkerData.WithOps;
        a.First = items;
        a.Last = items + 1;
        a.End = items + 9;
        b.First = items + 9;
        b.Last = b.End = items + 10;
        items[0] = new() { LevelId = quest.IssuerLevel, IconId = quest.AvailableIcon, TerritoryTypeId = area };
        items[9] = new() { ObjectiveId = 5166, LevelId = other.IssuerLevel, IconId = other.AvailableIcon };
        Check(!first.ShouldRender && !second.ShouldRender && Has(&map, quest) && Has(&map, other),
            "未接组显示位均为零时可核对两个有效标记，兼容短编号和未标区域");
        first.ShouldRender = true;
        items[0].ObjectiveId = quest.Id;
        Check(Has(&map, quest), "显示位为真时仍按任务编号和实际图标核验");
        Check(!Has(&map, quest with { IssuerLevel = other.IssuerLevel }) &&
            !Has(&map, quest with { AvailableIcon = 71002 }) && !Has(&map, quest with { Territory = 1186 }) &&
            !Has(&map, quest with { AvailableIcon = 0 }), "区域、任务、发放地点与可接图标必须同时匹配");
        items[0].ObjectiveId = other.Id;
        Check(!Has(&map, quest) && !Has(&map, other with { IssuerLevel = quest.IssuerLevel }),
            "组编号与标记编号冲突时不采用任何一个");
        items[0].ObjectiveId = 0;
        items[0].TerritoryTypeId = 1186;
        Check(!Has(&map, quest), "异区标记不用于当前交互");
        items[0].TerritoryTypeId = area;
        items[0].LevelId = 0;
        Check(!Has(&map, quest), "缺少地点时不按编号和图标放行");
        items[0].LevelId = quest.IssuerLevel;
        items[0].IconId = 0;
        Check(!Has(&map, quest), "图标为零时不放行");

        items[0].IconId = quest.AvailableIcon;
        items[1] = items[2] = items[0];
        a.Last = items + 3;
        Check(Has(&map, quest), "相同标记重复出现不影响核验");
        items[1].IconId++;
        Check(!Has(&map, quest) && !Has(&map, quest with { AvailableIcon = items[1].IconId }) && Has(&map, other),
            "同地点图标冲突后重复标记不能复活任一图标，独立任务仍有效");
        items[1].LevelId++;
        Check(Has(&map, quest), "同任务其他地点的图标不干扰发放地点");

        a.Last = items + 9;
        Check(!Has(&map, quest) && Has(&map, other), "超限向量不读取，后续有效组仍可核对");
        a.Last = items + 1;
        a.End = items;
        Check(!Has(&map, quest), "标记数量超出容量时拒绝读取");
        a.End = a.Last;
        groups.Size = 3;
        Check(!Has(&map, quest), "链表提前回到哨兵，丢弃不完整快照");
        groups.Size = 1;
        Check(!Has(&map, quest), "实际组数超过声明数，丢弃不完整快照");
        groups.Size = 2;
        groups.Head = null;
        Check(!Has(&map, quest) && groups.Head == null, "头节点尚未就绪时原生列表保持不变");
        Check(!Has(null, quest) && !QuestCatalog.HasOfferMarker(quest, 0, &map), "地图和区域未就绪时不放行");
    }
}
