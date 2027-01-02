using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

internal sealed partial class QuickWorldVisit
{
    private readonly PathfinderTravel pathfinder;
    private PathfinderResult pathfinderReceipt;
    private long pathfinderStable, pathfinderRetry;
    private bool FollowingPathfinder => pathfinder.Active || pathfinderReceipt != PathfinderResult.None;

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
    private bool TryPathfinder(long now, uint area = 0, Vector3 position = default)
    {
        if (area == 0 ? target.Id == 0 && journey != Trip.House : journey is not (Trip.Inn or Trip.Company))
            return false;
        if (FinishAtHouseDoor()) return true;
        if (pathfinder.Busy || prefs.ManualActions?.Holding == true || flags[ConditionFlag.Casting] ||
            flags[ConditionFlag.Casting87] || gui.GameUiHidden || crystals.ConfirmPending || WorldQueueBusy())
        { End("等待当前操作结束再出发。"); return true; }

        // IPC v1 does not accept a per-trip zero-fare or solo-only constraint.
        if (now < pathfinderRetry || crystals.InParty || prefs.Current.FlagFare == FlagRoute.FreeOnly)
            return false;
        if (!pathfinder.Ready) return false;

        PathfinderResult result;
        if (area != 0) result = pathfinder.GoTo(area, position);
        else if (residence is { } house)
        {
            var address = house.Address;
            // A plot route may finish by the placard. If local walking also
            // failed, retry only the outdoor doorway on this same subdivision.
            result = pathfinderRetry != 0 && InDestinationDivision(house)
                ? pathfinder.GoTo(address.District.Zone, house.Door)
                : pathfinder.GoToPlot(address.District.Zone, address.Ward, address.Plot,
                    player.CurrentWorld.RowId == address.World.Id ? 0u : address.World.Id);
        }
        else result = pathfinder.GoToWorld(target.Id);

        if (result == PathfinderResult.None) return false;
        if (result is PathfinderResult.Busy or PathfinderResult.Interrupted)
        {
            End("等待探路者释放当前行程。");
            return true;
        }
        pathfinderReceipt = result;
        deadline = now + 900_000;
        pathfinderStable = 0;
        next = now + 150;
        var destination = journey switch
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
                if (now < deadline && !crystals.InParty && prefs.Current.FlagFare != FlagRoute.FreeOnly) return;
                pathfinder.Stop();
                result = PathfinderResult.Failed;
#if JOURNAL
                JourneyJournal.Note("已撤回探路者行程", now >= deadline ? "行程超时" : "队伍或费用设置变化");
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

        // Release just this attempt. Recovery rechecks the actual world and
        // keeps the original house even if only the world transfer succeeded.
        pathfinderRetry = now + 30_000;
#if JOURNAL
        JourneyJournal.Note("探路者未抵达目标", "从实际位置改用原有路线", true);
#endif
        End("探路者未抵达目标，改用原有路线。");
    }
}
