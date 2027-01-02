using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

internal sealed unsafe partial class SheathedAutomationModule
{
    internal IPartyList? Party { private get; init; }
    internal PartyAttackWindow PartyAttacks { get; } = new();
    private long nextRoster, lastPartyLog;
    private bool watchingParty;
    private uint rosterOwner, rosterZone;

    private bool CanSync => Enabled && preferences.Current.JoinPartyAttack && client.IsLoggedIn &&
        !client.IsPvP && !preferences.WaitingForCountdown && !preferences.WaitForPreparation &&
        !condition[ConditionFlag.BetweenAreas] && !condition[ConditionFlag.BetweenAreas51] &&
        !condition[ConditionFlag.Mounted] && !condition[ConditionFlag.RidingPillion] &&
        !condition[ConditionFlag.OccupiedInCutSceneEvent] && !condition[ConditionFlag.WatchingCutscene] &&
        !condition[ConditionFlag.WatchingCutscene78] && !condition[ConditionFlag.LoggingOut];

    private void PartyRoster()
    {
        if (!CanSync || Party is not { Length: > 1 } team ||
            objects.LocalPlayer is not { IsDead: false, CurrentHp: > 0, Address: not 0 } player)
        {
            if (watchingParty) PartyAttacks.Set(0, 0, []);
            watchingParty = false;
            return;
        }
        var now = Environment.TickCount64;
        if (watchingParty && now < nextRoster && rosterOwner == player.EntityId && rosterZone == client.TerritoryType) return;
        nextRoster = now + 250;
        Span<uint> ids = stackalloc uint[8];
        int n = 0;
        for (int i = 0; i < Math.Min(8, team.Length); i++)
            if (team[i] is { } member) ids[n++] = member.EntityId;
        PartyAttacks.Set(rosterOwner = player.EntityId, rosterZone = client.TerritoryType, ids[..n]);
        watchingParty = true;
    }

    private bool PartyActive()
    {
        if (!watchingParty || !CanSync || Party is not { Length: > 1 } team ||
            objects.LocalPlayer is not { IsDead: false, CurrentHp: > 0 } player) return false;
        var now = Environment.TickCount64;
        var hit = PartyAttacks.Recent(player.EntityId, client.TerritoryType, now);
        if (hit.Member == 0 || objects.SearchById(hit.Enemy) is not IBattleNpc
            { IsDead: false, IsTargetable: true, CurrentHp: > 0 } enemy ||
            (enemy.StatusFlags & (StatusFlags.Hostile | StatusFlags.InCombat)) !=
            (StatusFlags.Hostile | StatusFlags.InCombat)) return false;
        for (int i = 0; i < Math.Min(8, team.Length); i++)
        {
            if (team[i]?.EntityId != hit.Member) continue;
            if (preferences.Current.JoinPartyAttack && previous != State.PartyAttack && now >= lastPartyLog)
            {
                lastPartyLog = now + 10000;
                log.Information("[收刀暂停] 收到同队对交战敌人的伤害效果，临时放行已开启的自动循环，距今 {Age} 毫秒。", now - hit.At);
            }
            return true;
        }
        return false;
    }
}
