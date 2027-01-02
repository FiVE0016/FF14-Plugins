using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

internal sealed partial class QuickWorldVisit
{
    private readonly PathfinderTravel pathfinder;
    private PathfinderResult pathfinderReceipt;
    private long pathfinderStable, pathfinderRetry;
    private readonly record struct Waypoint(uint Area, Vector3 Point, float Range, string Label);
    private Waypoint? pathfinderWaypoint;
    private bool FollowingPathfinder => pathfinder.Active || pathfinderReceipt != PathfinderResult.None;

    // Pathfinder 0.5.5 can leave a local party as part of GoToWorld / a
    // cross-world GoToPlot. Delegate the approach only and let the native
    // menu decide whether the player may visit without changing the group.
    internal static bool NativeWorldMenu(uint destination, uint current, Wayfinder.WorldVisitGroup group) =>
        destination != 0 && destination != current && group != Wayfinder.WorldVisitGroup.Solo;

    private bool NeedsWorldHub() => target.Id != 0 &&
        NativeWorldMenu(target.Id, player.CurrentWorld.RowId, Wayfinder.WorldVisitParty.Read(party));

    private static unsafe bool WorldQueueBusy()
    {
        var agent = AgentWorldTravel.Instance();
        return agent != null && agent->IsInQueue;
    }

    private bool InDestinationDivision(HouseTrip house) => WardStillMatches(house) &&
        HousingMenu.CurrentDivision() == house.Address.Division;

    private bool AtTravelPoint(uint area, Vector3 position, float range) =>
        area != 0 && client.TerritoryType == area && objects.LocalPlayer is { IsDead: false } actor &&
        Vector3.DistanceSquared(actor.Position, position) <= range * range;

    private bool FinishAtHouseDoor()
    {
        if (residence is not { } house || !InDestinationDivision(house) ||
            !AtTravelPoint(house.Address.District.Zone, house.Door, 3))
            return false;
        // A combined world + plot request can reach the door without entering
        // the native world menu or starting a second journey.
        journey = Trip.House;
        Finish($"已抵达{house.Address.Label}门外。");
        return true;
    }

    // Only called after departure preparation. Never replace a native menu,
    // submitted transfer, or a leg already entrusted to SPARROW.
    private bool TryAlternateWaypoint(long now, uint area, Vector3 point, float range, string label, uint crystal)
    {
        // A missing approach to the city can use a world/plot request. Inside
        // the ward, keep the selected shard, street or door as the exact goal.
        if (target.Id != 0 || journey == Trip.House && crystal != 0) return TryPathfinder(now);
        return TryPathfinder(now, area, point,
            journey == Trip.House ? new Waypoint(area, point, range, label) : null);
    }

    private bool TryPathfinder(long now, uint area = 0, Vector3 position = default, Waypoint? waypoint = null)
    {
        if (waypoint == null && (area == 0 ? target.Id == 0 && journey != Trip.House : journey is not (Trip.Inn or Trip.Company)))
            return false;
        if (FinishAtHouseDoor()) return true;
        if (pathfinder.Busy || prefs.ManualActions?.Holding == true || flags[ConditionFlag.Casting] ||
            flags[ConditionFlag.Casting87] || gui.GameUiHidden || crystals.ConfirmPending || WorldQueueBusy())
        { End("等待当前操作结束再出发。"); return true; }

        // IPC v1 does not accept a per-trip zero-fare constraint.
        var reason = now < pathfinderRetry ? "本次行程失败，改走备用路线" :
            prefs.Current.FlagFare == FlagRoute.FreeOnly ? "本次行程限免费交通" :
            !pathfinder.Ready ? "探路者暂不可用" : null;
        if (reason != null)
        {
#if JOURNAL
            JourneyJournal.Note("旅行备用选路", reason);
#endif
            return false;
        }

        if (area == 0 && NeedsWorldHub())
        {
            if (!menu.TryHub(hub.Id, out position) && !menu.TryHubPoint(hub.Id, out position)) return false;
            area = hub.Territory;
            waypoint = new(area, position, 5, HubLabel(hub.Id) + "大水晶");
        }

        PathfinderResult result;
        if (area != 0) result = pathfinder.GoTo(area, position);
        else if (residence is { } house)
        {
            var address = house.Address;
            if (InDestinationDivision(house))
            {
                waypoint = new(address.District.Zone, house.Door, 3, "住宅门外");
                result = pathfinder.GoTo(address.District.Zone, house.Door);
            }
            else result = pathfinder.GoToPlot(address.District.Zone, address.Ward, address.Plot,
                    player.CurrentWorld.RowId == address.World.Id ? 0u : address.World.Id);
        }
        else result = pathfinder.GoToWorld(target.Id);

        if (result == PathfinderResult.None) return false;
        if (result is PathfinderResult.Busy or PathfinderResult.Interrupted)
        {
            End("等待探路者释放当前行程。");
            return true;
        }
        pathfinderWaypoint = waypoint;
        pathfinderReceipt = result;
        deadline = now + 900_000;
        pathfinderStable = 0;
        next = now + 150;
        var destination = waypoint?.Label ?? journey switch
        {
            Trip.Inn => "旅馆前台",
            Trip.Company => barracks ? "军营入口" : "人事负责人",
            _ => residence == null ? "目标服务器" : "指定住宅",
        };
        Stage(result == PathfinderResult.Running ? $"探路者正在前往{destination}。" : "正在复核探路者的行程结果。");
#if JOURNAL
        JourneyJournal.Note("请求探路者前往" + destination,
            result.ToString(), result == PathfinderResult.Failed);
#endif
        return true;
    }

    private void PollPathfinder(long now)
    {
        if (player.ContentId != 0 && player.ContentId != character)
        { End("角色变化，等待原角色恢复。"); return; }
        if (now < next) return;
        next = now + 150;
        if (!client.IsLoggedIn || player.ContentId == 0 || player.CurrentWorld.RowId == 0 ||
            client.TerritoryType == 0 || objects.LocalPlayer is not { IsDead: false } ||
            flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51] || flags[ConditionFlag.LoggingOut])
        { pathfinderStable = 0; return; }
        if (pathfinderReceipt == PathfinderResult.Running || pathfinder.Active)
        {
            var result = pathfinder.Poll();
            if (result == PathfinderResult.Running)
            {
                if (now >= deadline && WorldQueueBusy()) { deadline = now + 90_000; return; }
                var switchToHub = pathfinderWaypoint == null && NeedsWorldHub();
                if (now < deadline && !switchToHub && prefs.Current.FlagFare != FlagRoute.FreeOnly) return;
                pathfinder.Stop();
                result = PathfinderResult.Failed;
#if JOURNAL
                JourneyJournal.Note("已撤回探路者行程", now >= deadline ? "行程超时" :
                    switchToHub ? "改用原生跨界菜单" : "费用设置变化");
#endif
            }
#if JOURNAL
            else JourneyJournal.Note("探路者行程回执", result.ToString(), result == PathfinderResult.Failed,
                source: "TanLuZhe");
#endif
            if (result is not (PathfinderResult.Arrived or PathfinderResult.Failed))
            {
                End("探路者已让出行程，等待恢复。");
                return;
            }
            pathfinderReceipt = result;
            Stage("等待跨区或传送结束，核对探路者的实际落点。");
        }

        // A callback may precede the new world's objects, ward or queue state.
        // Do not send another transfer during this gap, even on failure.
        if (gui.GameUiHidden || flags[ConditionFlag.Casting] || flags[ConditionFlag.Casting87] || WorldQueueBusy())
        {
            pathfinderStable = 0;
            return;
        }
        if (pathfinderStable == 0) pathfinderStable = now;
        if (now - pathfinderStable < 900) return;
        if (residence == null && target.Id != 0 && player.CurrentWorld.RowId == target.Id)
        { Finish($"已确认抵达{target.Name}。"); return; }
        if (FinishAtHouseDoor()) return;
        if (pathfinderWaypoint is { } leg && player.CurrentWorld.RowId == source &&
            HouseLegValid() && AtTravelPoint(leg.Area, leg.Point, leg.Range))
        {
            pathfinderWaypoint = null;
            pathfinderReceipt = PathfinderResult.None;
            pathfinderStable = 0;
            visitInputs = prefs.ManualActions?.VisitInputs ?? default;
            requested = stable = now;
            if (journey != Trip.House) atHub = true;
            Stage($"已核实抵达{leg.Label}，继续原行程。");
#if JOURNAL
            JourneyJournal.Note("探路者分段抵达", leg.Label, source: "TanLuZhe");
#endif
            return;
        }
        if (player.CurrentWorld.RowId == source && journey is Trip.Inn or Trip.Company)
        {
            var desk = InnDesk.For(destinationRoom.Id);
            if (journey == Trip.Inn ? AtTravelPoint(desk.Zone, desk.Position, 2.75f) :
                AtTravelPoint(company.Zone, barracks ? company.Entrance : company.Desk, 3.5f))
            {
                // Resume the existing interaction controller on the next tick.
                // Arrival at the counter is not a successful check-in.
                pathfinderReceipt = PathfinderResult.None;
                pathfinderStable = 0;
                visitInputs = prefs.ManualActions?.VisitInputs ?? default;
                requested = now;
                deadline = now + 900_000;
                return;
            }
        }
        if (pathfinderReceipt == PathfinderResult.Arrived && now - pathfinderStable < 3000) return;

        // A successful plot trip can end by the placard, not at the door.
        // Only request the final approach once, on the verified world/ward/division.
        if (pathfinderReceipt == PathfinderResult.Arrived && pathfinderWaypoint == null &&
            residence is { } trip && InDestinationDivision(trip))
        {
            if (target.Id != 0) ResumeHouse(now);
            if (journey != Trip.House) return;
            // Clear the receipt before the normal controller selects a new
            // engine. The approach to the door has its own SPARROW priority.
            pathfinderReceipt = PathfinderResult.None;
            pathfinderStable = 0;
            visitInputs = prefs.ManualActions?.VisitInputs ?? default;
            trip.Step = HouseStep.Ward;
            trip.SkipStreet = true;
            requested = now;
            Stage("已核实住宅分区，继续前往房门外。");
            return;
        }

        // Release just this attempt. Recovery rechecks the actual world and
        // keeps the original house even if only the world transfer succeeded.
        pathfinderRetry = now + 30_000;
#if JOURNAL
        JourneyJournal.Note("探路者未抵达目标", "从实际位置改用原有路线", true);
#endif
        End("探路者未抵达目标，改用原有路线。");
    }
}
