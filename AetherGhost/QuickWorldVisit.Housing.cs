using System.Numerics;
using Dalamud.Game.ClientState.Conditions;

namespace LocalToolkit;

internal sealed partial class QuickWorldVisit
{
    private (uint Area, Vector3 Point)? failedSparrowLeg;

    // A failed ticket only swaps the next attempt at this waypoint. A fresh
    // destination, including the next leg of a house trip, starts on SPARROW.
    private bool TryWaypoint(long now, uint area, Vector3 point, float range, string label, uint crystal)
    {
        var retry = failedSparrowLeg is { } old && old.Area == area && Vector3.DistanceSquared(old.Point, point) < 1;
        failedSparrowLeg = null;
        bool Primary() => TrySparrow(area, point, range, label, crystal);
        bool Backup() => TryAlternateWaypoint(now, area, point, range, label, crystal);
        return retry ? Backup() || Primary() : Primary() || Backup();
    }

    private readonly HousingMenu wardMenu;
    private readonly HousingNetwork housingNetwork;
    private enum HouseStep { Start, AtHub, WardMenu, Ward, AtShard, Network, Street, AtDoor }
    private sealed class HouseTrip(HousingAddress address, Vector3 door)
    {
        internal readonly HousingAddress Address = address;
        internal readonly Vector3 Door = door;
        internal HouseStep Step;
        internal int FromDivision;
        internal Vector3 Shard;
        internal bool UsedNetwork, Ready, Optional, SkipStreet;
        internal Vector3 Street;
        internal Wayfinder.RideController? Departure;
        internal uint Mount, Origin;
    }
    private HouseTrip? residence;
    private bool HousingDialog => residence?.Step is HouseStep.WardMenu or HouseStep.Network;
    private bool HousingSubmitted => wardMenu.Submitted || housingNetwork.Submitted;

    private void RequestHouse(HousingAddress address)
    {
        if (disposed) return;
        if (Active || navigation.Flag?.Busy == true) { chat.Print("[AETHER GHOST] 请先停止当前旅行。"); return; }
#if JOURNAL
        TrackVisit("前往住宅");
#endif
        if (!address.Valid)
        { End("请输入服务器全名、主城或住宅区、区号 1–30、房号 1–60。例如 /agtravel house 太阳海岸 海都 1 31"); return; }
        if (!client.IsLoggedIn || player.ContentId == 0 || client.TerritoryType == 0 ||
            objects.LocalPlayer is not { IsDead: false })
        { End("请等待角色和当前地图就绪。"); return; }
        if (HousingPlots.Entrance(data, address.District.Zone, address.Plot) is not { } door)
        { End("未能核实对应门牌的室外落点，未发起旅行。"); return; }
        if (player.CurrentWorld.RowId != address.World.Id)
        {
            Request(address.World.Name);
            if (target.Id != address.World.Id) return;
        }
        else
        {
            BeginTravel(Trip.House);
            if (journey != Trip.House) return;
        }
        residence = new(address, door);
        RememberAddress(player.ContentId, address);
#if JOURNAL
        JourneyJournal.Note("住宅地址已核实", target.Id == 0 ? "同服出发" : "先跨服再续行");
#endif
    }

    private bool PrepareMount(HouseTrip trip, long now)
    {
        var ride = trip.Departure ?? new Wayfinder.RideController(flags, objects, client, data);
        if (ride.Flying || ride.Diving || ride.Restricted || ride.Transition ||
            ride.Mounted && (ride.InWater || !ride.Stable))
        {
            Stage("已保留住宅地址，等待落地、上岸或坐骑状态稳定。");
            requested = now;
            return false;
        }
        trip.Ready = true;
        if (ride.Stable)
        {
            trip.Departure = ride;
#if JOURNAL
            JourneyJournal.Note("住宅出发准备", "核对骑乘并下马");
#endif
            trip.Mount = ride.CurrentMount;
            trip.Origin = client.TerritoryType;
            Stage("正在核对地面骑乘状态，下马后继续前往住宅。");
        }
        return true;
    }

    // Only the mount present at the original request may be released. This
    // runs before the visit or walk, never after changing worlds or zones.
    private void PrepareHouseDeparture(HouseTrip trip, Wayfinder.RideController ride, long now)
    {
        if (client.TerritoryType != trip.Origin || ride.Flying || ride.InWater || ride.Restricted ||
            ride.CurrentMount != 0 && ride.CurrentMount != trip.Mount ||
            navigation.Poll(true).Yield || gui.GameUiHidden || crystals.ConfirmPending)
        { End("出发状态已改变，停止本次住宅行程。"); return; }
        if (prefs.ManualActions?.Holding == true)
        {
            if (now - requested > 5000) End("手动操作尚未结束，已取消住宅行程。");
            return;
        }
        switch (ride.Dismount(now))
        {
            case Wayfinder.TravelState.Waiting:
                Stage(ride.Status);
                return;
            case Wayfinder.TravelState.Arrived when !ride.Mounted && !ride.Transition:
                trip.Departure = null;
#if JOURNAL
                JourneyJournal.Note("住宅出发准备", "已确认步行状态");
#endif
                requested = now;
                Stage("已确认步行状态，继续前往住宅。");
                return;
            default:
                End(ride.Status);
                return;
        }
    }

    // Retain the address across the world queue only after the original
    // character and the actual destination world have both been confirmed.
    private void ResumeHouse(long now)
    {
        menu.Reset();
        lastTrace = "";
        target = default;
        started = atHub = submitted = false;
        BeginTravel(Trip.House);
#if JOURNAL
        JourneyJournal.Note("跨服后继续住宅行程");
#endif
        if (journey != Trip.House) { if (residence != null) End("跨服已结束，无法继续住宅行程。"); return; }
        next = now + 1200;
    }

    private bool WardStillMatches(HouseTrip trip) =>
        trip.Address.InWard(player.CurrentWorld.RowId, client.TerritoryType, HousingMenu.CurrentWard());

    private bool HouseLegValid() => residence is not { } trip || trip.Step switch
    {
        HouseStep.AtDoor or HouseStep.Street => WardStillMatches(trip) && HousingMenu.CurrentDivision() == trip.Address.Division,
        HouseStep.AtShard => WardStillMatches(trip) && HousingMenu.CurrentDivision() == trip.FromDivision,
        _ => true
    };

    // Only a failed walking ticket or an unsubmitted optional network shortcut
    // may change the plan. Never treat a player cancellation as a failed leg.
    private bool ChangeHouseLeg(long now)
    {
        if (residence is not { } trip || !WardStillMatches(trip) ||
            HousingMenu.CurrentDivision() != trip.Address.Division) return false;
        if (trip.Step == HouseStep.Street) trip.SkipStreet = true;
        else if (trip.Step is not (HouseStep.AtShard or HouseStep.Network) || !trip.Optional) return false;
        trip.Optional = false;
        trip.Step = HouseStep.Ward;
        housingNetwork.Reset();
        requested = now;
        next = now + 350;
        Stage("当前路段受阻，改从当前位置步行。");
#if JOURNAL
        JourneyJournal.Note("住宅路段受阻", "改从当前位置步行", true);
#endif
        return true;
    }

    // An address trip never opens the door. If the house is unbuilt, locked
    // or cannot be identified, report only the verified outdoor spawn.
    private bool AcceptDoor(HouseTrip trip, Vector3 here)
    {
        var distance = Vector3.DistanceSquared(here, trip.Door);
        if (!(distance <= 9) || MathF.Abs(here.Y - trip.Door.Y) > 1.5f ||
            !WardStillMatches(trip) || HousingMenu.CurrentDivision() != trip.Address.Division) return false;
        bool confirmed = menu.AtDoor(trip.Address) == true;
        if (!confirmed && distance > 1) return false;
        journey = Trip.House;
        Finish(confirmed ? $"已抵达{trip.Address.Label}门外。" :
            $"已到{trip.Address.Label}的室外定位点，未确认房门可交互。");
        return true;
    }

    private void ContinueHouse(long now)
    {
        if (residence is not { } trip || trip.Address.World.Id != source || objects.LocalPlayer is not { } actor)
        { End("住宅目的地或角色已改变。"); return; }
        var address = trip.Address;
        var city = address.District;
        if (navigation.Poll(true).Yield) { End("其他导航正在运行或状态不明，已停止住宅行程。"); return; }
        if (HousingDialog)
        {
            var ward = trip.Step == HouseStep.WardMenu;
            var lastStateError = prefs.ManualActions?.LastStateError ?? 0;
            var sent = HousingSubmitted;
            var result = ward ? wardMenu.Poll(now, lastStateError) : housingNetwork.Poll(now, lastStateError);
            var message = ward ? wardMenu.Status : housingNetwork.Status;
            if (result == HousingMenuState.Blocked)
            {
                if (!ward && !sent && ChangeHouseLeg(now)) return;
                End(message);
                return;
            }
            Stage(message);
            if (result != HousingMenuState.Complete) return;
            wardMenu.Reset();
            housingNetwork.Reset();
            trip.Step = HouseStep.Ward;
            trip.UsedNetwork = !ward;
            trip.Optional = false;
            requested = now;
            next = now + 900;
            return;
        }
        if (flags[ConditionFlag.Mounted] || flags[ConditionFlag.InFlight] || flags[ConditionFlag.Diving] ||
            flags[ConditionFlag.Mounting] || flags[ConditionFlag.Mounting71])
        { End("骑乘或移动状态已改变，已停止住宅行程。"); return; }
        if (prefs.ManualActions?.Holding == true || flags[ConditionFlag.Casting] || flags[ConditionFlag.Casting87] ||
            flags[ConditionFlag.Occupied] || flags[ConditionFlag.OccupiedInEvent] || flags[ConditionFlag.OccupiedInQuestEvent] ||
            flags[ConditionFlag.OccupiedInCutSceneEvent] || gui.GameUiHidden || crystals.ConfirmPending)
        {
            if (now - requested > 5000) End("当前交互尚未结束，重新核对窗口。");
            return;
        }

        if (trip.Step == HouseStep.Start)
        {
            if (client.TerritoryType == city.Zone && HousingMenu.CurrentWard() == 0)
            {
                if (now - requested > 5000) End("未能核实当前住宅区区号。");
                return;
            }
            if (client.TerritoryType == city.Zone && WardStillMatches(trip))
                trip.Step = HouseStep.Ward;
            else
            {
                trip.Step = HouseStep.AtHub;
#if JOURNAL
                JourneyJournal.Note("住宅行程", "前往主城大水晶");
#endif
                if (client.TerritoryType != city.CityZone ||
                    Vector3.Distance(actor.Position, city.Point) > 5 && !menu.AtWardHub(address))
                {
                    if (!TryWaypoint(now, city.CityZone, city.Point, 5, city.City + "大水晶", city.Hub))
                        End("未找到前往主城的可用路线，请检查寻路插件、传送解锁和费用设置。");
                    return;
                }
            }
        }
        if (trip.Step == HouseStep.AtHub)
        {
            if (!menu.StartWard(wardMenu, address, now))
            {
                if (wardMenu.Status.Length != 0) End(wardMenu.Status);
                else if (now - requested > 5000) End("未找到范围内可交互的指定主城大水晶。");
                return;
            }
            trip.Step = HouseStep.WardMenu;
            Stage(wardMenu.Status);
            return;
        }
        if (!WardStillMatches(trip))
        { End("住宅区或区号与目的地不符，停止前往门牌。"); return; }
        var division = HousingMenu.CurrentDivision();
        if (division == 0)
        {
            if (now - requested > 5000) End("无法核实当前住宅分区。");
            return;
        }
        if (trip.Step == HouseStep.Ward)
        {
            var cross = division != address.Division;
            var approach = trip.UsedNetwork ? null : cross
                ? HousingNetwork.Approach(data, city.Zone, division, actor.Position)
                : HousingNetwork.Shortcut(data, address, division, actor.Position, trip.Door);
            if (approach is { } shard)
            {
                trip.UsedNetwork = true;
                trip.Optional = !cross;
                trip.Shard = shard;
                trip.FromDivision = division;
                trip.Step = HouseStep.AtShard;
#if JOURNAL
                JourneyJournal.Note("住宅行程", cross ? "跨分区中转" : "同分区捷径");
#endif
                if (Vector3.Distance(actor.Position, shard) > 2 &&
                    !(Vector3.DistanceSquared(actor.Position, shard) <= 64 && menu.AtWardShard(address, division, shard)))
                {
                    if (!TryWaypoint(now, city.Zone, shard, 2, "住宅区小水晶", 0) && !ChangeHouseLeg(now))
                    { trip.UsedNetwork = false; End("未找到前往住宅区小水晶的地面路线。"); }
                    return;
                }
            }
            else if (cross)
            {
                trip.UsedNetwork = false;
                End("尚未核实换分区的小水晶。");
                return;
            }
            else if (!trip.SkipStreet && HousingPlots.Street(data, city.Zone, address.Plot) is { } street &&
                Vector3.Distance(actor.Position, trip.Door) > Vector3.Distance(street, trip.Door) + 1 &&
                Vector3.DistanceSquared(actor.Position, street) > 3 * 3)
            {
                trip.Step = HouseStep.Street;
#if JOURNAL
                JourneyJournal.Note("住宅行程", "前往街道入口");
#endif
                trip.Street = street;
                if (!TryWaypoint(now, city.Zone, street, 2, "住宅街道入口", 0)) ChangeHouseLeg(now);
                return;
            }
        }
        if (trip.Step == HouseStep.AtShard)
        {
            if (division != trip.FromDivision) { End("原分区已变化，未提交中转。"); return; }
            if (!housingNetwork.Begin(address, trip.Door, trip.Shard, now))
            { if (!ChangeHouseLeg(now)) End(housingNetwork.Status); return; }
            trip.Step = HouseStep.Network;
            Stage(housingNetwork.Status);
            return;
        }
        if (division != address.Division) { End("分区变化，重新核对。"); return; }
        if (trip.Step is HouseStep.Ward or HouseStep.Street)
        {
            if (trip.Step == HouseStep.Street && Vector3.DistanceSquared(actor.Position, trip.Street) > 3 * 3)
            { End("未抵达住宅街道入口。"); return; }
            trip.Step = HouseStep.AtDoor;
#if JOURNAL
            JourneyJournal.Note("住宅行程", "前往门外");
#endif
            if (AcceptDoor(trip, actor.Position)) return;
            if (!TryWaypoint(now, city.Zone, trip.Door, 1, $"{city.Name} {address.Plot} 号门外", 0))
                End("未找到前往房屋门外的地面路线。");
            return;
        }
        if (trip.Step == HouseStep.AtDoor && !AcceptDoor(trip, actor.Position))
            End("尚未进入房门交互范围或抵达室外定位点，重新核对。");
    }
}
