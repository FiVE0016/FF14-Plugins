using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using Heal = LocalToolkit.PvpWhiteMageHeal;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private Heal.Member WhiteMageCureTarget(ActionManager* manager, Field f, Skill row,
        ReadOnlySpan<uint> self, ulong preferred)
    {
        if (f.Job != PvpWhiteMagePolicy.Job || row.RowId != Heal.CureIII || !self.Contains(Heal.Ready)) return default;
        Span<Heal.Member> members = stackalloc Heal.Member[9];
        Span<uint> effects = stackalloc uint[64];
        var count = 0;
        for (var i = -1; i < Math.Min(8, party.Length); ++i)
        {
            if (PartyMember(f.Player, i) is not { } ally) continue;
            var mine = i == -1;
            var hp = Health(ally);
            if (hp is < 1 or > 85 || !Heal.CanReceive(mine ? self : effects[..CopyStatuses(ally, effects)]))
                continue;
            var edge = mine ? 0 : Edge(f.Player, ally);
            // The 30m targeting check applies to the center, not every party
            // member in its 10m effect. Keep out-of-range patients in the list.
            var eligible = (mine ? row.CanTargetSelf : row.CanTargetParty && CanAid(f.Player, ally, row)) &&
                manager->GetActionStatus(ActionType.Action, row.RowId, ally.GameObjectId) == 0;
            members[count++] = new(ally.GameObjectId, ally.Position, hp, edge, eligible, mine);
        }
        return Heal.Select(members[..count], f.Hp, self, preferred, row.EffectRange, ActiveOffset,
            GroundLineClear, Preferences.Current.PvpWhiteMageCureArea);
    }
}
