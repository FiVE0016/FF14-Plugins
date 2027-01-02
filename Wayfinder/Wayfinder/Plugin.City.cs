using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Shard = Wayfinder.AetheryteTravel.Shard;

namespace Wayfinder;

public sealed partial class Plugin
{
    private sealed class CityTrip(AetheryteHop hop, ulong instance, QuestEntry? quest, ulong progress,
        uint offer, ushort area, long now)
    {
        internal readonly AetheryteHop Hop = hop;
        internal readonly ulong Instance = instance, Stamp = progress;
        internal readonly QuestEntry? Quest = quest;
        internal readonly uint Offer = offer;
        internal readonly ushort Origin = area;
        internal long Deadline = now + 45_000, Click, Due;
        internal readonly TownSelection List = new();
        internal bool PickedMenu, Closing;
        internal bool Submitted => List.Submitted;
        internal string Waiting = "等待传送菜单";
        internal int Reports;
    }

    private readonly Dictionary<ushort, Shard[]> cityNodes = [];
    private CityTrip? cityTrip;
    private long nextCityTry;

    private Shard[] CityNodes(ushort area)
    {
        if (cityNodes.TryGetValue(area, out var nodes)) return nodes;
        return cityNodes[area] = AetheryteTravel.Network(area, data.GetExcelSheet<Aetheryte>(),
            data.GetExcelSheet<Lumina.Excel.Sheets.Map>(), data.GetSubrowExcelSheet<Lumina.Excel.Sheets.MapMarker>());
    }

    private static unsafe bool UnlockedShard(uint id)
    {
        var ui = UIState.Instance();
        return ui != null && id != 0 && id < ui->UnlockedAetherytes.Length * 8 && ui->IsAetheryteUnlocked(id);
    }

    // With a local pathfinder, walk to a loaded, unlocked crystal and let the
    // game offer destinations. This route never uses an ordinary paid teleport.
    private unsafe bool BeginCity(Objective goal, long now, bool offer)
    {
        if (now < nextCityTry || ride.Mounted || ride.InWater || ride.Flying || ride.Transition ||
            goal.Territory != zone && !options.CrossZones || !nav.FreeForInteraction(now) ||
            dialog.InEvent || dialog.Active || dialog.RecoveryWindow || dialog.CityWindowOpen || crystals.ConfirmPending ||
            AgentTelepotTown.MemberFunctionPointers.TeleportToAetheryte == null) return false;
        var from = CityNodes(zone);
        if (from.Length == 0) return false;
        var to = CityNodes(goal.Territory);
        if (!from.Any(a => to.Any(b => a.Group == b.Group && a.Id != b.Id))) return false;
        var nearby = new Dictionary<uint, ulong>();
        foreach (var obj in objects)
        {
            if (obj.ObjectKind != ObjectKind.Aetheryte || !obj.IsTargetable || obj.Address == 0 ||
                obj.GameObjectId is 0 or 0xE0000000 or ulong.MaxValue) continue;
            var point = new Vector2(obj.Position.X, obj.Position.Z);
            foreach (var node in from)
            {
                if (Vector2.DistanceSquared(node.Point, point) > 36 || !UnlockedShard(node.Id)) continue;
                if (obj.BaseId != node.Id && obj.BaseId != 0 && from.Any(n => n.Id == obj.BaseId)) continue;
                if (!nearby.TryAdd(node.Id, obj.GameObjectId)) nearby[node.Id] = 0;
            }
        }
        if (AetheryteHop.Best(from.Where(n => nearby.GetValueOrDefault(n.Id) != 0).ToArray(),
            to.Where(n => UnlockedShard(n.Id)).ToArray(), zone, goal.Territory, position, goal.Position) is not { } hop)
            return false;
        var item = offer ? null : selected;
        var stamp = item == null ? 0 : reader.ReadProgress(item);
        if (offer ? seeking == null : item == null || !run.Current(item, stamp)) return false;
        cityTrip = new(hop, nearby[hop.From], item, stamp, offer ? seeking!.Id : 0, zone, now);
#if JOURNAL
        if (options.Diagnostics) WayJournal.Motion("前往都市传送网", $"区域 {zone} → {hop.Area}，水晶 {hop.From} → {hop.To}");
#endif
        Note($"前往免费都市传送网，水晶 {hop.From} → {hop.To}。");
        return true;
    }

    private bool EndCity(long now, string reason)
    {
        if (nav.Running || nav.GroundLeg) nav.StopForInteraction(now);
#if JOURNAL
        if (options.Diagnostics && cityTrip is { } trip)
            WayJournal.Note("都市传送观察结束", trip.Submitted
                ? (client.TerritoryType != trip.Origin || flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51]
                    ? "已观察到转场" : "尚未观察到转场")
                : trip.Click == 0 ? "交互前结束" : $"交互后未提交 · {trip.Waiting} · {reason}");
#endif
        cityTrip = null;
        nextCityTry = now + 30_000;
        next = mapTick = now + 450;
        Note(reason);
        return true;
    }

    private bool WaitCity(CityTrip trip, string reason, bool interrupt = true)
    {
        if (interrupt) trip.List.Interrupt();
        if (trip.Waiting == reason) return true;
        trip.Waiting = reason;
        if (options.Diagnostics && trip.Reports++ < 5)
        {
            log.Information("[WAYFINDER] 都市传送 {From} → {To}，{Reason}", trip.Hop.From, trip.Hop.To, reason);
#if JOURNAL
            WayJournal.Note("都市传送核对", reason);
#endif
        }
        return true;
    }

    private unsafe bool UpdateCity(long now)
    {
        if (cityTrip is not { } trip) return false;
        if (trip.Submitted)
        {
            if (flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51] ||
                client.TerritoryType != trip.Origin || now >= trip.Deadline)
                return EndCity(now, "都市传送已请求，按实际落点重新规划。");
            return true;
        }
        if (now > trip.Deadline)
            return EndCity(now, $"都市传送超时，未提交 · {trip.Waiting}。改查其他路线。");
        if (!Executing || client.TerritoryType != trip.Origin ||
            flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51] ||
            flags[ConditionFlag.InCombat] || flags[ConditionFlag.Casting] || InMovie || gui.GameUiHidden ||
            ride.Mounted || ride.InWater || nav.ManualMovement || recovery.Pending ||
            trip.Hop.Area != trip.Origin && !options.CrossZones || identity.ContentId != ExecutionOwner ||
            objects.LocalPlayer is not { IsDead: false, Address: not 0 } player ||
            objects.SearchById(trip.Instance) is not { ObjectKind: ObjectKind.Aetheryte, Address: not 0 } crystal ||
            (trip.Quest is { } quest ? !run.Active || !run.Current(quest, trip.Stamp) ||
                reader.ReadProgress(quest) != trip.Stamp : seeking?.Id != trip.Offer))
            return EndCity(now, "都市传送条件已变，重新核对任务和路线。");
        if (now < trip.Due) return true;
        trip.Due = now + 180;
        var agent = AgentTelepotTown.Instance();
        if (agent == null || !UnlockedShard(trip.Hop.From) || !UnlockedShard(trip.Hop.To))
            return EndCity(now, "无法核实已解锁的城内水晶，改查其他路线。");
        if (trip.Closing)
        {
            if (dialog.ReadInput() != QuestInteraction.InputState.Clear || !nav.FreeForInteraction(now))
                return EndCity(now, "已让出控制，不重新打开传送网。");
            if (dialog.CityWindowOpen || agent->IsAgentActive() || dialog.InEvent || dialog.RecoveryWindow ||
                !crystal.IsTargetable) return WaitCity(trip, "等待原传送窗口关闭");
            trip.Closing = trip.PickedMenu = false;
            trip.Click = 0;
            trip.Waiting = "等待重新交互";
        }
        if (trip.Click == 0)
        {
            if (dialog.InEvent || dialog.RecoveryWindow || dialog.CityWindowOpen || agent->IsAgentActive() || !crystal.IsTargetable)
                return EndCity(now, "已有交互或传送窗口，未接管都市传送。");
            var events = EventFramework.Instance();
            var src = (NativeObject*)player.Address;
            var dest = (NativeObject*)crystal.Address;
            var target = TargetSystem.Instance();
            if (events == null || target == null || EventFramework.MemberFunctionPointers.CheckInteractRange == null ||
                TargetSystem.MemberFunctionPointers.InteractWithObject == null ||
                dest->GetGameObjectId().Id != trip.Instance)
                return EndCity(now, "无法核实城内水晶对象，改查其他路线。");
            var dist = Vector3.Distance(player.Position, crystal.Position);
            if (nav.Stopping) { if (!ReadyAfterStop(now)) return true; }
            if (dist > 12 || !events->CheckInteractRange(src, dest, 1, false))
            {
                if (trip.List.Reopened) return EndCity(now, "已离开原水晶交互范围，不重新打开传送网。");
                var state = nav.Move(player.Position, crystal.Position, 2f, now, approach: true, adjust: dist < 4,
                    interaction: new WayNavigation.StandTarget(WayNavigation.StandSite.CityCrystal, trip.Instance, crystal.BaseId));
                if (state == TravelState.Blocked) return EndCity(now, "城内水晶暂不可达，改查其他路线。");
                return true;
            }
            if (nav.Running || nav.GroundLeg) { nav.StopForInteraction(now); return true; }
            if (!nav.FreeForInteraction(now) || dialog.ReadInput() != QuestInteraction.InputState.Clear) return true;
            trip.Click = now;
            trip.Deadline = now + 7500;
            trip.Due = now + 500;
            trip.Waiting = "等待传送菜单";
            target->InteractWithObject(dest, false);
#if JOURNAL
            if (options.Diagnostics) WayJournal.Note("都市水晶交互已请求", $"距目标 {dist:F2} 米，等待传送菜单");
#endif
            return true;
        }
        if (dialog.ReadInput() != QuestInteraction.InputState.Clear)
        {
            trip.List.Interrupt(userInput: true);
            return WaitCity(trip, "等待手动输入结束", false);
        }
        if (!nav.FreeForInteraction(now)) return WaitCity(trip, "等待导航释放控制");
        if (!(Vector3.DistanceSquared(player.Position, crystal.Position) <= 12 * 12))
            return EndCity(now, "已离开原水晶，未提交都市传送。");
        if (!dialog.CityWindowOpen)
        {
            if (trip.List.Bound) return EndCity(now, "传送窗口已退出，未重新接管。");
            if (!trip.PickedMenu && (!agent->IsAgentActive() || !agent->IsAddonReady() || agent->Data == null) &&
                dialog.OpenCityNetwork(trip.Instance, trip.Hop.From))
            {
                trip.PickedMenu = true;
#if JOURNAL
                if (options.Diagnostics) WayJournal.Note("都市水晶交互反馈", "已在菜单中选择都市传送网");
#endif
                trip.Due = now + 500;
            }
            return WaitCity(trip, trip.PickedMenu ? "已选择都市传送网，等待窗口" : "等待传送窗口或都市传送网选项");
        }
        if (!agent->IsAgentActive() || !agent->IsAddonReady() || agent->Data == null)
            return WaitCity(trip, "传送代理或列表尚未就绪");
        if (!dialog.CityList(agent->GetAddonId(), out var menu))
            return WaitCity(trip, "窗口尚未就绪、被遮挡或与传送代理不符");
        var rows = agent->Data->Entries;
        int count = agent->Data->AetheryteCount;
        int current = agent->Data->CurrentAetheryte;
        if (count < 1 || count > rows.Length) return WaitCity(trip, $"列表行数异常 {count}/{rows.Length}");
        var action = trip.List.Inspect(trip.Hop, trip.Origin, menu->Id, (nint)menu, rows[..count], current,
            now, options.CloseTaskWindows && now - trip.Click >= 5000, out var index, out var reason);
        if (action == TownAction.Stop) return EndCity(now, $"未提交都市传送 · {reason}。");
        if (action == TownAction.Wait)
        {
            var source = current < count ? $"{rows[current].AetheryteId}/{rows[current].TerritoryTypeId}" : "越界";
            return WaitCity(trip, $"{reason}，共 {count} 行，当前 {current}（{source}），目标行 {index}", false);
        }
        if (action == TownAction.Reopen)
        {
            if (!dialog.CloseCityList(menu))
                return EndCity(now, $"都市传送未提交 · {reason}，未关闭传送窗口。");
            trip.Closing = true;
            trip.Deadline = now + 3500;
            trip.Due = now + 400;
            trip.Reports = 0;
            return WaitCity(trip, $"{reason}，仅重新打开一次本次交互的传送网");
        }
        trip.Deadline = now + 4000;
        agent->TeleportToAetheryte((byte)index);
#if JOURNAL
        if (options.Diagnostics) WayJournal.Motion("请求原生都市传送", $"行 {current} → {index}，水晶 {trip.Hop.From} → {trip.Hop.To}");
#endif
        Note($"已请求免费都市传送至水晶 {trip.Hop.To}，等待落点。");
        return true;
    }
}

internal sealed unsafe partial class QuestInteraction
{
    private bool SecondCityWindow
    {
        get
        {
            var second = gui.GetAddonByName("TelepotTown", 2);
            return !second.IsNull && second.IsVisible;
        }
    }

    internal bool CityWindowOpen => Find("TelepotTown") != null || SecondCityWindow;

    internal bool CityList(uint addon, out AtkUnitBase* menu)
    {
        menu = Find("TelepotTown");
        return addon != 0 && ReadyDialogue(menu) && menu->Id == addon && menu->NumBlockingAddons == 0 &&
            !SecondCityWindow && Find("SelectString") == null &&
            Find("SelectIconString") == null && Find("SelectYesno") == null && Find("SelectOk") == null &&
            Find("Talk") == null && Find("WorldTravelSelect") == null && Find("Request") == null;
    }

    internal bool CloseCityList(AtkUnitBase* menu) =>
        CityList(menu->Id, out var current) && current == menu && Dismiss(menu, WindowExit.Close);

    internal bool OpenCityNetwork(ulong instance, uint source)
    {
        var menu = Find("SelectString");
        if (!ReadyDialogue(menu) || Data == null || Find("Talk") != null || Find("SelectYesno") != null) return false;
        var fw = EventFramework.Instance();
        var expected = ((uint)EventHandlerContent.Aetheryte << 16) | source;
        if (fw == null || fw->EventState1.EventId.Id != expected && fw->EventState2.EventId.Id != expected &&
            fw->SceneGameObjectId.Id != instance && fw->EventState1.ObjectId.Id != instance &&
            fw->EventState2.ObjectId.Id != instance) return false;
        var popup = &((AddonSelectString*)menu)->PopupMenu.PopupMenu;
        if (popup->List == null || popup->EntryNames == null || popup->EntryCount is < 1 or > 32 ||
            popup->List->GetItemCount() != popup->EntryCount) return false;
        var label = Data.GetExcelSheet<Lumina.Excel.RawRow>(name: "transport/Aetheryte").GetRow(1);
        if (label.ReadStringColumn(0).ToString() != "TEXT_AETHERYTE_TOWN_WARP") return false;
        var text = label.ReadStringColumn(1).ToString().Trim();
        var selected = -1;
        for (var i = 0; i < popup->EntryCount; i++)
        {
            var entry = popup->EntryNames[i];
            if (entry.Value == null || MemoryHelper.ReadSeStringNullTerminated((nint)entry.Value).TextValue.Trim() != text)
                continue;
            if (selected >= 0 || popup->List->GetItemDisabledState(i)) return false;
            selected = i;
        }
        return selected >= 0 && SubmitMenu(menu, null, selected);
    }
}
