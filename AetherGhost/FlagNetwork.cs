using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Wayfinder;
using Shard = Wayfinder.AetheryteTravel.Shard;

namespace LocalToolkit;

internal sealed partial class FlagTravel
{
    private readonly IGameGui gui;
    private readonly HousingNetwork housing;
    private readonly Dictionary<(ushort, uint), Shard[]> townNodes = [];
    private uint destinationMap;
    private bool networkTried;
    private Connection? connection;
    private RideController? dismount;
    private long dismountUntil;
    private uint TargetMap => destinationMap != 0 ? destinationMap : map;

    private sealed class Connection(uint origin, uint sourceMap, Vector3 source, Vector2 exit, long now)
    {
        internal readonly uint Origin = origin, SourceMap = sourceMap;
        internal readonly Vector3 Source = source;
        internal readonly Vector2 Exit = exit;
        internal HousingNetwork.FlagHop? House;
        internal AetheryteHop City;
        internal AetheryteQuote? Paid;
        internal readonly TownSelection Selection = new();
        internal readonly CrystalOpening Opening = new();
        internal SparrowTravel.Journey? Approach;
        internal Vector3? LivePoint;
        internal long Until = now + 120_000, Stable, RefreshUntil;
        internal bool Opened, Chosen, Sent, ListSeen;
        internal string Title => House != null ? "住宅区传送网" : Paid != null ? "大水晶" : "都市传送网";
    }

    private Shard[] Stations(ushort area, uint layer)
    {
        if (area == 0 || layer == 0) return [];
        if (!townNodes.TryGetValue((area, layer), out var list))
            townNodes[(area, layer)] = list = AetheryteTravel.Network(area,
                data.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>(), data.GetExcelSheet<Lumina.Excel.Sheets.Map>(),
                data.GetSubrowExcelSheet<Lumina.Excel.Sheets.MapMarker>(), layer);
        return list;
    }

    private static unsafe bool Attuned(uint id)
    {
        var state = UIState.Instance();
        return state != null && id > 0 && id < state->UnlockedAetherytes.Length * 8 && state->IsAetheryteUnlocked(id);
    }

    private static Vector2 Xz(Vector3 p) => new(p.X, p.Z);

    private bool OnTargetLayer(AetheryteQuote quote) =>
        data.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>().GetRowOrDefault(quote.Id) is { } row &&
        row.Map.RowId == TargetMap && row.Territory.RowId == territory;

    private unsafe bool TryConnection(Vector3 pos, bool ward, bool primary, long now)
    {
        if (mode != FlagMode.Auto || networkTried || flags[ConditionFlag.InFlight] ||
            flags[ConditionFlag.Swimming] || flags[ConditionFlag.Diving] || gui.GameUiHidden) return false;
        var origin = (ushort)client.TerritoryType;
        var layer = CurrentMap();
        if (layer == 0) return false;
        var local = origin == territory && layer == TargetMap;
        if (origin == territory && !local && !ward) return false;
        var here = Xz(pos);
        var distance = Vector2.Distance(here, target);
        var config = prefs.Current;
        var mount = new RideController(flags, objects, client, data);
        if (mount.Restricted || mount.Transition || mount.Flying) return false;
        bool ride = mount.Stable || config.FlagAutoMount && mount.MayMount;
        bool fly = ride && config.FlagFlight && mount.MayFly;
        float Time(float meters) => FlagRoute.MoveSeconds(meters, ride, fly, mount.Stable);
        float best = local ? Time(distance) : float.PositiveInfinity;
        Connection? option = null;
        if (ward)
        {
            if (housing.PlanFlag(territory, map, target) is not { } plan) return false;
            if (!plan.Cross && Time(plan.Approach) + 4f + Time(plan.Remaining) >= best) return false;
            option = new(origin, layer, plan.From.Position, Xz(plan.To.Arrival), now) { House = plan };
            destinationMap = plan.Map;
        }
        else
        {
            var sources = Stations(origin, layer);
            if (sources.Length > 0 && AgentTelepotTown.MemberFunctionPointers.TeleportToAetheryte != null)
            {
                var from = sources.Where(n => Attuned(n.Id)).ToArray();
                var to = Stations((ushort)territory, map).Where(n => Attuned(n.Id)).ToArray();
                if (AetheryteHop.Best(from, to, origin, (ushort)territory, pos, FlagRoute.Center(target)) is { } hop)
                {
                    var start = from.First(n => n.Id == hop.From).Point;
                    var end = to.First(n => n.Id == hop.To).Point;
                    float via = Vector2.Distance(here, start) / 6f + 4f + Vector2.Distance(end, target) / 6f;
                    if (via < best)
                    {
                        best = via;
                        option = new(origin, layer, new(start.X, pos.Y, start.Y), end, now) { City = hop };
                    }
                }
            }
            // Same-zone teleports need a positional receipt, not just a zone change.
            // Do not pay for a leg when the player asked for the cheapest free walk.
            if (local && primary && !fly && !mount.Mounted && !TeleportIssued && best > 12f)
            {
                foreach (var q in crystals.Read())
                {
                    if (!FlagRoute.LocalCrystal(q, origin, config.FlagFare) || !OnTargetLayer(q)) continue;
                    var exit = Xz(q.Position);
                    var via = 12f + Time(Vector2.Distance(exit, target));
                    if (via >= best || Vector2.Distance(here, exit) < 40) continue;
                    best = via;
                    option = new(origin, layer, pos, exit, now) { Paid = q };
                }
            }
        }
        if (option == null) return false;
        networkTried = true;
        connection = option;
        deadline = now + 900_000;
        Status = $"旗标路线 · {option.Title}";
#if JOURNAL
        JourneyJournal.Note("旗标中转", option.House is { } h ? $"{h.From.Name} → {h.To.Name}" :
            option.Paid is { } paid ? $"{paid.Name}，{paid.Cost} 金币" : $"都市 {option.City.From} → {option.City.To}");
#endif
        return true;
    }

    private void ClearConnection()
    {
        if (connection is { } c)
        {
            c.Approach?.Release();
            if (c.House != null) housing.Reset();
            connection = null;
        }
        dismount = null;
    }

    private void ContinueFlag(string reason)
    {
#if JOURNAL
        JourneyJournal.Note("旗标中转结束", reason);
#endif
        ClearConnection();
        Status = reason;
        departure = new(Environment.TickCount64);
        next = Environment.TickCount64 + 450;
    }

    private void ConnectionFailed(Connection c, string why)
    {
        if (c.Sent || c.Selection.Submitted || c.House != null && housing.Submitted)
        {
            cancel = true;
            End($"未能核实{c.Title}落点，已停止。{why}");
        }
        else if (c.House is { Cross: true })
        {
            cancel = true;
            End($"未进入目标分区，已停止。{why}");
        }
        else ContinueFlag(why + " 改查直达路线。");
    }

    private void PollConnection(Connection c, Vector3 pos, long now)
    {
        if (!OriginalFlag() || gui.GameUiHidden || flags[ConditionFlag.WatchingCutscene] ||
            flags[ConditionFlag.WatchingCutscene78] || flags[ConditionFlag.InFlight] ||
            flags[ConditionFlag.Swimming] || flags[ConditionFlag.Diving])
        { End("旗标或角色状态已变化。"); return; }
        if (now >= c.Until) { ConnectionFailed(c, "中转超时。"); return; }
        if (c.House != null && c.Opened)
        {
            var state = housing.Poll(now);
            Status = housing.Status;
            c.Sent |= state == HousingMenuState.Submitted || housing.Submitted;
            if (state == HousingMenuState.Blocked) ConnectionFailed(c, Status);
            if (state == HousingMenuState.Complete) ContinueFlag("住宅区传送落点已核实。");
            return;
        }
        if (c.Sent)
        {
            Status = $"等待{c.Title}落点。";
            if (client.TerritoryType != territory || CurrentMap() != TargetMap || crystals.ConfirmPending ||
                flags[ConditionFlag.Casting] || flags[ConditionFlag.Occupied] || flags[ConditionFlag.OccupiedInEvent] ||
                Vector2.Distance(Xz(pos), c.Exit) > (c.Paid != null ? 26 : 16))
            { c.Stable = 0; return; }
            if (c.Stable == 0) c.Stable = now;
            if (now - c.Stable >= 400) ContinueFlag($"{c.Title}落点已核实。");
            return;
        }
        if (client.TerritoryType != c.Origin || CurrentMap() != c.SourceMap ||
            c.House is { } home && !housing.AtSource(home))
        { End("中转途中区域或住宅小区已变化。"); return; }
        if (c.Paid is { } quote)
        {
            if (TeleportIssued || !OnTargetLayer(quote) || !FlagRoute.LocalCrystal(quote, c.Origin, prefs.Current.FlagFare) ||
                navigation.Poll(true).Yield) { ConnectionFailed(c,"传送条件已变化。"); return; }
            visitInputs = prefs.ManualActions?.VisitInputs ?? default;
            if (!crystals.TryTeleport(quote, quote.Cost, out var reason)) { ConnectionFailed(c, reason); return; }
            nativeTeleport = new(now, quote.Origin, visitInputs);
            c.Sent = true;
            c.Until = now + 90_000;
            chat.Print($"[机灵] {reason}");
            return;
        }
        if (!c.Opened)
        {
            var shard = c.House is { } from ? housing.FlagObject(from) : CityObject(c);
            var close = shard != null && (c.House != null ? Vector3.Distance(pos, c.Source) <= 8 :
                Vector3.Distance(pos, shard.Position) <= 12) && InRange(shard.Address);
            if (!close)
            {
                ApproachShard(c, pos, shard?.Position, now);
                return;
            }
            if (c.Approach != null)
            {
                c.Approach.Release();
                c.Approach = null;
                c.RefreshUntil = now + 4000;
                return;
            }
            if (navigation.Poll(true).Yield || crystals.ConfirmPending) return;
            if (flags[ConditionFlag.Mounted] || dismount != null)
            {
                dismount ??= new(flags, objects, client, data);
                var state = dismount.Dismount(now);
                if (state == TravelState.Blocked) { ConnectionFailed(c,dismount.Status); return; }
                if (state != TravelState.Arrived) return;
                dismount = null;
            }
            if (shard is not { IsTargetable: true }) { WaitForShard(c, now); return; }
            if (c.House is { } hop)
            {
                if (!housing.BeginFlag(hop, now)) { ConnectionFailed(c, housing.Status); return; }
            }
            else
            {
                if (CityBusy())
                { ConnectionFailed(c, "未确认可交互的都市水晶。"); return; }
                c.Opening.Begin(shard.GameObjectId, now);
            }
            c.Opened = true;
            c.Until = now + 25_000;
            return;
        }
        PollCity(c, pos, now);
    }

    private void WaitForShard(Connection c, long now)
    {
        if (c.RefreshUntil == 0) c.RefreshUntil = now + 4000;
        Status = $"等待{c.Title}水晶加载并核实交互范围。";
        if (now >= c.RefreshUntil) ConnectionFailed(c, "未确认可交互的水晶。");
    }

    private void ApproachShard(Connection c, Vector3 pos, Vector3? live, long now)
    {
        // The marker can be several metres from the object. Correct that
        // estimate once, without repeatedly walking into an occupied base.
        if (c.LivePoint == null && live is { } actual)
        {
            c.LivePoint = actual;
            if (Vector2.DistanceSquared(Xz(actual), Xz(c.Source)) > 1)
            {
                c.RefreshUntil = 0;
                if (c.Approach != null)
                {
                    c.Approach.Release();
                    c.Approach = null;
                    return;
                }
            }
        }
        var point = c.LivePoint ?? c.Source;
        if (c.RefreshUntil != 0 || c.Approach == null && live == null && Vector3.Distance(pos, point) <= 2)
        { WaitForShard(c, now); return; }
        c.Approach ??= navigation.Travel.Plan(crystals, c.Origin, c.Origin, point, 2,
            FlagRoute.FreeOnly, c.Title, flag: c.House == null, canTeleport: false);
        if (c.Approach == null) { ConnectionFailed(c, "无法接近水晶。"); return; }
        var step = c.Approach.Poll(now, c.Origin, flags[ConditionFlag.Occupied] ||
            flags[ConditionFlag.Casting], prefs.Current.FlagFare, false);
        Status = $"正在接近{c.Title}。";
        if (step == SparrowTravel.Result.Pending) return;
        if (step == SparrowTravel.Result.Arrived ||
            c.Approach.RouteFailed && Vector2.DistanceSquared(Xz(pos), Xz(point)) <= 64)
        { WaitForShard(c, now); return; }
        ConnectionFailed(c, "未能接近水晶。");
    }

    private Dalamud.Game.ClientState.Objects.Types.IGameObject? CityObject(Connection c)
    {
        Dalamud.Game.ClientState.Objects.Types.IGameObject? match = null;
        foreach (var obj in objects)
        {
            if (obj.ObjectKind != ObjectKind.Aetheryte || obj.Address == 0 ||
                obj.GameObjectId is 0 or 0xE0000000 or ulong.MaxValue ||
                Vector2.DistanceSquared(Xz(obj.Position), Xz(c.Source)) > 36 ||
                obj.BaseId != 0 && obj.BaseId != c.City.From &&
                Stations((ushort)c.Origin, c.SourceMap).Any(n => n.Id == obj.BaseId)) continue;
            if (match != null) return null;
            match = obj;
        }
        return match;
    }

    private unsafe bool InRange(nint address)
    {
        var fw = EventFramework.Instance();
        return fw != null && address != 0 && EventFramework.MemberFunctionPointers.CheckInteractRange != null &&
            objects.LocalPlayer is { Address: not 0 } me &&
            fw->CheckInteractRange((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)me.Address,
                (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address, 1, false);
    }

    private unsafe AtkUnitBase* Dialog(string name, int index = 1)
    {
        var window = gui.GetAddonByName(name, index);
        return window.IsNull || !window.IsVisible || window.Name != name ? null : (AtkUnitBase*)window.Address;
    }

    private static unsafe bool Usable(AtkUnitBase* unit) => unit != null && unit->IsReady &&
        unit->RootNode != null && unit->RootNode->IsVisible() && unit->UiFlagsHideCount == 0 &&
        unit->Alpha != 0 && unit->NumBlockingAddons == 0;

    private unsafe bool CityBusy(bool opening = false) =>
        Dialog("TelepotTown", 2) != null || Dialog("SelectIconString") != null || Dialog("SelectYesno") != null ||
        Dialog("SelectOk") != null || Dialog("Talk") != null || Dialog("Request") != null ||
        Dialog("WorldTravelSelect") != null || Dialog("ContentsFinderConfirm") != null ||
        !opening && (Dialog("TelepotTown") != null || Dialog("SelectString") != null ||
            flags[ConditionFlag.OccupiedInQuestEvent] || flags[ConditionFlag.OccupiedInEvent]);

    private unsafe void PollCity(Connection c, Vector3 pos, long now)
    {
        if (navigation.Poll(true).Yield || CityBusy(true) || !Attuned(c.City.From) || !Attuned(c.City.To) ||
            objects.SearchById(c.Opening.Instance) is not { ObjectKind: ObjectKind.Aetheryte, Address: not 0 } obj ||
            Vector3.Distance(pos, obj.Position) > 12 || Vector2.Distance(Xz(obj.Position), Xz(c.Source)) > 6)
        { ConnectionFailed(c, "原水晶或交互条件已变化。"); return; }
        var agent = AgentTelepotTown.Instance();
        if (agent == null || AgentTelepotTown.MemberFunctionPointers.TeleportToAetheryte == null)
        { ConnectionFailed(c, "都市传送接口未就绪。"); return; }
        var menu = Dialog("SelectString");
        var list = Dialog("TelepotTown");
        // Our own SelectString callback can leave a short gap before the list
        // opens. A dismissed list or unchosen menu must never be reacquired.
        if (list == null && (c.ListSeen || c.Opening.Seen && !c.Chosen && menu == null) ||
            c.Selection.Bound && (menu != null || !Usable(list) || !agent->IsAgentActive() ||
                !agent->IsAddonReady() || agent->GetAddonId() != list->Id))
        { ConnectionFailed(c, "都市传送窗口已关闭或变更。"); return; }
        c.ListSeen |= list != null;
        var action = c.Opening.Poll(now, flags, objects, menu != null || list != null, 0);
        if (action == CrystalOpening.Decision.Stop) { ConnectionFailed(c, "水晶交互已结束。"); return; }
        Status = c.Opening.WaitingFor(c.Title);
        if (action != CrystalOpening.Decision.Observe) return;
        if (menu != null && list == null && !c.Chosen && Usable(menu))
        {
            if (SelectTownEntry(c, menu)) c.Chosen = true;
            return;
        }
        if (menu != null || !Usable(list) || !agent->IsAgentActive() || !agent->IsAddonReady() ||
            agent->Data == null || agent->GetAddonId() != list->Id)
        { c.Selection.Interrupt(); return; }
        var entries = agent->Data->Entries;
        int count = agent->Data->AetheryteCount;
        if (count <= 0 || count > entries.Length) { c.Selection.Interrupt(); return; }
        var decision = c.Selection.Inspect(c.City, (ushort)c.Origin, list->Id, (nint)list, entries[..count],
            agent->Data->CurrentAetheryte, now, false, out int index, out var reason);
        if (decision == TownAction.Wait) { Status = reason; return; }
        if (decision != TownAction.Submit) { ConnectionFailed(c, reason); return; }
        c.Sent = true;
        c.Until = now + 30_000;
        agent->TeleportToAetheryte((byte)index);
#if JOURNAL
        JourneyJournal.Note("已请求免费都市传送", $"站点 {c.City.From} → {c.City.To}");
#endif
    }

    private unsafe bool SelectTownEntry(Connection trip, AtkUnitBase* menu)
    {
        var instance = trip.Opening.Instance;
        var fw = EventFramework.Instance();
        var expected = ((uint)EventHandlerContent.Aetheryte << 16) | trip.City.From;
        if (fw == null || fw->EventState1.EventId.Id != expected && fw->EventState2.EventId.Id != expected &&
            fw->SceneGameObjectId.Id != instance && fw->EventState1.ObjectId.Id != instance &&
            fw->EventState2.ObjectId.Id != instance) return false;
        var popup = &((AddonSelectString*)menu)->PopupMenu.PopupMenu;
        if (popup->List == null || popup->EntryNames == null || popup->EntryCount is < 1 or > 32 ||
            popup->List->GetItemCount() != popup->EntryCount) return false;
        var label = data.GetExcelSheet<Lumina.Excel.RawRow>(name: "transport/Aetheryte").GetRow(1);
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
        if (selected < 0) return false;
        AtkValue row = new() { Type = AtkValueType.Int, Int = selected };
        menu->FireCallback(1, &row, true);
        return true;
    }
}
