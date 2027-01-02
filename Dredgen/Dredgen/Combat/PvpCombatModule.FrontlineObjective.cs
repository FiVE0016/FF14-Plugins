using Dalamud.Game.ClientState.Objects.SubKinds;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private bool InsideFrontlineObjective(IPlayerCharacter self, uint zone)
    {
        // The live director and local interactions work without either map.
        // Fresh objective icons can supply missed announcements on a late join.
        if (completed || zone is not (431 or 888 or 1273 or 1313) || zone != PvPMapZone ||
            mapDirector is not { } director || director.Zone != zone || self.Address == 0 ||
            self.IsDead || self.CurrentHp == 0) return false;
        if (zone == 431 && sealInteraction != 0 && Environment.TickCount64 < nextResourceScan &&
            PvpFrontlineObjective.NearSeal(self.Position) == sealInteraction) return true;
        return PvpFrontlineObjective.Contains(zone, self.Position, zone == 1273 ? director.Snapshot : ActiveSites(zone));
    }
}
