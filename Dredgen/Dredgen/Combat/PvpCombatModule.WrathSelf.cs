using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    // Only after Wrath has recommended this exact skill on this enemy. Never
    // use the parent as an action or obtain a new recommendation from it.
    private bool CheckWrathSelf(ActionManager* manager, IPlayerCharacter player, IBattleChara enemy,
        uint button, Skill row, out float radius)
    {
        radius = 0;
        if (row is not { IsPvP: true, IsRoleAction: false, Range: 0, DeadTargetBehaviour: 0,
                CanTargetHostile: false, CanTargetParty: false, CanTargetAlly: false,
                CanTargetAlliance: false, CanTargetOwnPet: false, CanTargetPartyPet: false } ||
            !InPvpSight(enemy)) return false;
        var id = row.RowId;
        var stationary = true;
        var instant = false;
        if (id is >= 39200 and <= 39203 or 39214)
        {
            var map = AgentMap.Instance();
            if (map == null || condition[ConditionFlag.Jumping] || condition[ConditionFlag.Jumping61]) return false;
            stationary = !map->IsPlayerMoving;
            if (!stationary && row.Cast100ms > 0 && ActionManager.MemberFunctionPointers.GetAdjustedCastTime != null)
                instant = ActionManager.GetAdjustedCastTime(ActionType.Action, id, true) == 0;
        }
        Span<uint> buffer = stackalloc uint[64];
        var own = buffer[..CopyStatuses(player, buffer)];
        if (!PvpTargetPolicy.WrathSelfReady(id, wrathMode.Native(pi, button), own, stationary, instant) ||
            manager->GetActionStatus(ActionType.Action, id, player.GameObjectId) != 0) return false;
        radius = PvpTargetPolicy.WrathSelfRadius(id, row.EffectRange,
            client.TerritoryType == PvpTargetPolicy.Den && !InDuel, own);
        return id is not (41442 or 39186) || radius > 0 &&
            Vector3.Distance(player.Position, enemy.Position) <= radius + enemy.HitboxRadius;
    }
}
