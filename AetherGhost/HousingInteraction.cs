using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Lumina.Excel.Sheets;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

internal sealed unsafe partial class WorldVisitMenu
{
    // Proximity is only a filter. Let the native event system decide if
    // the unique, targetable object can be reached. Never interact here.
    private bool? Reachable(Func<IGameObject, bool> matches)
    {
        IGameObject? found = null;
        foreach (var obj in objects)
        {
            if (obj.Address == 0 || obj.GameObjectId is 0 or ulong.MaxValue or 0xE0000000 || !matches(obj)) continue;
            if (found != null) return null;
            found = obj;
        }
        return found == null ? null : InRange(found);
    }

    internal bool? AtDoor(HousingAddress address)
    {
        if (!address.InWard(player.CurrentWorld.RowId, client.TerritoryType, HousingMenu.CurrentWard()) ||
            HousingMenu.CurrentDivision() != address.Division ||
            data.GetExcelSheet<EObj>().GetRowOrDefault(2002737)?.Data.RowId != 131148) return null;
        return Reachable(obj => obj.ObjectKind is ObjectKind.EventObj or ObjectKind.HousingEventObject &&
            obj.BaseId == 2002737 && HousingPlots.MatchesDoor(data, address, obj.Position));
    }

    internal bool AtWardHub(HousingAddress address) =>
        client.TerritoryType == address.District.CityZone && player.CurrentWorld.RowId == address.World.Id &&
        Reachable(o => o.ObjectKind == ObjectKind.Aetheryte && o.BaseId == address.District.Hub) == true;

    internal bool AtWardShard(HousingAddress address, int division, Vector3 point)
    {
        if (!address.InWard(player.CurrentWorld.RowId, client.TerritoryType, HousingMenu.CurrentWard()) ||
            HousingMenu.CurrentDivision() != division) return false;
        var nodes = HousingNetwork.Nodes(data, address.District.Zone);
        return nodes.Where(n => n.Division == division && n.Position == point).Take(2).ToArray() is [var shard] &&
            Reachable(o => o.ObjectKind == ObjectKind.EventObj && o.BaseId == shard.BaseId &&
                Vector3.DistanceSquared(o.Position, point) <= 4) == true;
    }

    internal bool AtInn(InnDesk desk) => client.TerritoryType == desk.Zone &&
        Reachable(o => o.ObjectKind == ObjectKind.EventNpc && o.IsTargetable && desk.Matches(o.BaseId, o.Position)) == true;

    internal bool AtCompany(CompanyStop stop, bool barracks) =>
        client.TerritoryType == stop.Zone && Reachable(obj =>
            obj.ObjectKind == (barracks ? ObjectKind.EventObj : ObjectKind.EventNpc) &&
            obj.BaseId == (barracks ? stop.Door : stop.Officer) &&
            Vector3.DistanceSquared(obj.Position, barracks ? stop.Entrance : stop.Desk) <= 16) == true;

    // Residential transfers also use Kugane and Foundation, which are not
    // world visit hubs. Keep the world travel allowlist separate.
    internal bool StartWard(HousingMenu ward, HousingAddress address, long now, CrystalPage page = CrystalPage.None)
    {
        var city = address.District;
        if (!address.Valid || client.TerritoryType != city.CityZone || player.CurrentWorld.RowId != address.World.Id ||
            Unsafe || Other || Visible("WorldTravelSelect") != null) return false;
        var agent = AgentWorldTravel.Instance();
        var system = TargetSystem.Instance();
        if (agent == null || agent->IsInQueue || system == null ||
            TargetSystem.MemberFunctionPointers.InteractWithObject == null) return false;
        var crystals = objects.Where(obj => obj.ObjectKind == ObjectKind.Aetheryte && obj.BaseId == city.Hub &&
            obj.Address != 0 && obj.GameObjectId is not (0 or ulong.MaxValue or 0xE0000000)).Take(2).ToArray();
        if (crystals.Length != 1 || !(page == CrystalPage.None ? InRange(crystals[0]) : AtOpenCrystal(crystals[0])) ||
            !ward.Begin(city.Hub, city.Zone, address.Ward, crystals[0].GameObjectId, now, page)) return false;
        return true;
    }
}
