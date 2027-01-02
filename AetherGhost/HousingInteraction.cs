using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

internal sealed unsafe partial class WorldVisitMenu
{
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
