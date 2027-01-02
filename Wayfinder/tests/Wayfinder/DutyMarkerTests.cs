using FFXIVClientStructs.STD.ContainerInterface;
using Lumina.Excel.Sheets;
using NativeMap = FFXIVClientStructs.FFXIV.Client.Game.UI.Map;
using MarkerInfo = FFXIVClientStructs.FFXIV.Client.Game.UI.MarkerInfo;
using MapMarkerData = FFXIVClientStructs.FFXIV.Client.Game.UI.MapMarkerData;

namespace Wayfinder.OfflineTests;

internal static partial class Program
{
    private static unsafe void DutyMarkerTests(Lumina.GameData game)
    {
        var excel = game.Excel;
        var sheets = new QuestCatalog.DutySources(excel.GetSheet<Level>(), excel.GetSheet<ENpcBase>(),
            excel.GetSheet<ENpcResident>(), excel.GetSheet<EObj>(), excel.GetSheet<EObjName>(),
            excel.GetSheet<ArrayEventHandler>(), excel.GetSheet<CustomTalk>(), excel.GetSheet<OpenContent>(),
            excel.GetSheet<InstanceContent>());
        static bool Locked(InstanceContent _) => false;

        // Real CN Level links, including the object routed via ArrayEventHandler.
        foreach (var (level, zone, mapId, evt, count) in new (uint, ushort, uint, uint, int)[]
        {
            (6980315,628,370,721549,10), (6986114,635,366,721565,3), (8013732,815,493,721518,3),
            (8030564,819,497,721519,4), (8264282,621,369,721552,3), (8278510,915,603,721563,1),
            (8958065,962,693,721624,9), (8980102,956,695,721628,3), (9324729,962,693,721686,7),
            (10439008,1186,856,721747,3), (10765293,1185,855,721793,11)
        })
        {
            var service = sheets.Resolve(zone, level, evt, mapId, Locked);
            Check(service != null && service.Choices.Length == count && service.Item.IssuerName.Length > 0 &&
                service.Item.DutyEventId == evt && service.Item.IssuerLevel == level &&
                service.Choices.All(c => c.Instance != 0 && c.Label.Length != 0 && c.Group == service.Choices[0].Group),
                $"国服副本解锁事件 {evt} 校对地图、发放人、菜单及实例");
        }
        Check(sheets.Resolve(154, 4678141, 721167, 7, Locked) == null &&
            sheets.Resolve(132, 9906629, 721716, 2, Locked) == null &&
            sheets.Resolve(153, 6286408, 721717, 0, Locked) == null &&
            sheets.Resolve(1185, 10765293, 721747, 855, Locked) == null &&
            sheets.Resolve(1185, 10765293, 721793, 856, Locked) == null &&
            sheets.Resolve(1186, 10765293, 721793, 855, Locked) == null,
            "排除复制品商店、任务传送、死宫入口、异地同类服务和不匹配的地图");

        NativeMap map = default;
        ref var groups = ref map.CustomTalkMarkers.WithOps;
        IStdList<MarkerInfo>.Node* nodes = stackalloc IStdList<MarkerInfo>.Node[3];
        nodes[0] = nodes[1] = nodes[2] = default;
        nodes[0].Next = nodes[0].Previous = nodes + 1;
        nodes[1].Next = nodes[1].Previous = nodes;
        groups.Head = nodes;
        groups.Size = 1;
        ref var group = ref nodes[1].Value;
        group.ObjectiveId = 721793;
        MapMarkerData* items = stackalloc MapMarkerData[2];
        ref var list = ref group.MarkerData.WithOps;
        list.First = items;
        list.Last = list.End = items + 2;
        items[0] = items[1] = new()
        {
            ObjectiveId = 721793, IconId = 71141, LevelId = 10765293, TerritoryTypeId = 1185,
            MapId = 855, Flags = 64, EventState = -1
        };
        var catalog = new QuestCatalog();
        catalog.SetOwner(7);
        Check(catalog.PollDutyOffers(1185, 1000, true) && !catalog.PollDutyOffers(1185, 1100, true),
            "副本解锁标记按快照节流");
        catalog.PublishDuties(&map, sheets, Locked);
        var item = catalog.DutyOffers.Single();
        var intro = QuestCatalog.Describe(excel.GetSheet<Quest>().GetRow(70540), excel.GetSheet<ENpcResident>(),
            excel.GetSheet<EObjName>())!;
        var series = new QuestSeries(excel.GetSheet<QuestRedo>(), excel.GetSheet<QuestRedoChapterUI>(),
            excel.GetSheet<QuestAcceptAdditionCondition>(), excel.GetSheet<Quest>());
        var finished = QuestCatalog.Evaluate(intro, new(38, 100, 1, 3, 5, 1, 16, 1185),
            new() { [70540] = intro }, [70495, 70540], [], [], 0, series);
        Check(finished.Completed && !finished.CanOffer && finished.Issuer == item.Issuer && finished.Id != item.Id,
            "异国的诗人首次对话已完成时，持续提供的解锁服务仍有独立入口");
        Check(!group.ShouldRender && item.Id == (0x80000000u | 10765293u) &&
            item is { Issuer: 1048548, IssuerName: "异国的诗人", MarkerConfirmed: true, Expansion: 5 } &&
            catalog.Rows.Length == 0 && catalog.TryDutyOffer(item, out var offer) && offer.Choices.Length == 11 &&
            QuestCatalog.DutyAvailableHere(item, 1185, &map) && !QuestCatalog.HasOfferMarker(item, 1185, &map),
            "图莱尤拉现场标记去重，特殊对话不依赖普通任务或显示位，不进入任务进度");
        int version = catalog.DutyVersion;
        catalog.PublishDuties(&map, sheets, Locked);
        Check(catalog.DutyVersion == version && ReferenceEquals(catalog.DutyOffers[0], item),
            "不变的候选保持同一发布对象和版本");
        catalog.PublishDuties(&map, sheets, i => i.RowId != 20094);
        Check(catalog.DutyVersion != version && !catalog.TryDutyOffer(item, out _) &&
            catalog.TryDutyOffer(catalog.DutyOffers.Single(), out var one) && one.Choices is [{ Instance: 20094 }],
            "只保留未解锁项目，旧候选不能继续提交");
        catalog.PublishDuties(&map, sheets, _ => true);
        Check(catalog.DutyOffers.Length == 0, "全部解锁后即使标记未刷新也不派发");

        items[1].IconId = 71151;
        Check(!QuestCatalog.DutyAvailableHere(item, 1185, &map), "同地红锁冲突不能启动解锁");
        items[1] = items[0];
        items[1].ObjectiveId = 721747;
        Check(!QuestCatalog.DutyAvailableHere(item, 1185, &map), "组和标记事件冲突不能启动解锁");
        items[1] = items[0];
        Check(!QuestCatalog.DutyAvailableHere(item with { DutyEventId = 721747 }, 1185, &map) &&
            !QuestCatalog.DutyAvailableHere(item with { IssuerLevel = 6980315 }, 1185, &map) &&
            !QuestCatalog.DutyAvailableHere(item, 1186, &map), "到场复核实际事件、地点与区域");
        nodes[1].Next = null;
        Check(!QuestCatalog.DutyAvailableHere(item, 1185, &map), "现场链表不完整则丢弃整批标记");
        nodes[1].Next = nodes;
        catalog.PublishDuties(&map, sheets, Locked);
        Check(!catalog.PollDutyOffers(1185, 1150, false) && catalog.DutyOffers.Length == 0 &&
            catalog.PollDutyOffers(1185, 1151, true), "窗口隐藏时清空，重新显示立即读取");
        catalog.PublishDuties(&map, sheets, Locked);
        Check(catalog.PollDutyOffers(1186, 1152, true) && catalog.DutyOffers.Length == 0,
            "换区取消先前服务候选");
        groups.Size = 2;
        nodes[1].Next = nodes[0].Previous = nodes + 2;
        nodes[2].Previous = nodes + 1;
        nodes[2].Next = nodes;
        list.Last = list.End = items + 1;
        nodes[2].Value.MarkerData.WithOps.First = items + 1;
        nodes[2].Value.MarkerData.WithOps.Last = nodes[2].Value.MarkerData.WithOps.End = items + 2;
        group.ObjectiveId = 721624;
        nodes[2].Value.ObjectiveId = 721686;
        items[0] = new() { ObjectiveId = 721624, IconId = 71141, LevelId = 8958065, TerritoryTypeId = 962, MapId = 693 };
        items[1] = new() { ObjectiveId = 721686, IconId = 71141, LevelId = 9324729, TerritoryTypeId = 962, MapId = 693 };
        catalog.PollDutyOffers(962, 1153, true);
        catalog.PublishDuties(&map, sheets, Locked);
        Check(catalog.DutyOffers is [{ DutyEventId: 721624 }, { DutyEventId: 721686 }],
            "旧萨雷安同图两个入口均保留且顺序稳定");
        catalog.SetOwner(0);
        Check(catalog.DutyOffers.Length == 0 && !catalog.PollDutyOffers(962, 1154, true),
            "登出不能继续使用上个角色的解锁入口");
    }
}
