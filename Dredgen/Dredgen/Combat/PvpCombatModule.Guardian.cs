using Dalamud.Game.ClientState.Objects.SubKinds;
using Link = LocalToolkit.PvpGuardianLink;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private Link.Request guardianRequest;

    // Resolve once per attack search, then re-read the live pair just before
    // submitting. Never substitute the selected ally or a different PLD's link.
    private Link GuardianLinkFor(IPlayerCharacter player, uint action, bool automatic)
    {
        if (!Link.Applies(player.ClassJob.RowId, action, automatic)) return default;
        var owner = player.EntityId;
        var pending = guardianRequest.Pending(owner, client.TerritoryType, Environment.TickCount64);
        var status = player.StatusList.FirstOrDefault(s => s.StatusId == Link.Protecting);
        if (status == null && pending) return Link.Resolve(owner, true, false, 0, []);
        Span<Link.Partner> partners = stackalloc Link.Partner[8];
        var count = 0;
        var slots = Math.Min(party.Length, partners.Length);
        for (var slot = 0; slot < slots; ++slot)
        {
            if (party[slot] is not { EntityId: > 0 and not 0xE0000000 } member || member.EntityId == owner ||
                objects.SearchById(member.EntityId) is not IPlayerCharacter { Address: not 0 } ally ||
                ally.EntityId != member.EntityId) continue;
            foreach (var buff in ally.StatusList)
            {
                if (buff.StatusId != Link.Protected || buff.SourceId != owner) continue;
                partners[count++] = new(ally.EntityId, buff.SourceId, !ally.IsDead && ally.CurrentHp > 0,
                    ally.Position);
                break;
            }
        }
        return Link.Resolve(owner, pending, status != null, status?.SourceId ?? 0, partners[..count]);
    }
}
