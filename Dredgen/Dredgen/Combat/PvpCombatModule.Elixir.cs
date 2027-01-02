using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using static LocalToolkit.PvpAbilityPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpRestWindow restWindow = new();
    private ElixirCheck? lastRestCheck;
    private long lastRestAt;
    internal string RestStatus => !RotationEnabled || !InPvpFight || completed ||
        Environment.TickCount64 - lastRestAt > 2000 ? "" : lastRestCheck switch
    {
        ElixirCheck.Moving => "移动或跳跃中",
        ElixirCheck.Player => "25 米内有敌方玩家",
        ElixirCheck.Npc => "25 米内有敌对单位",
        ElixirCheck.Waiting => $"安全站定 {restWindow.ElapsedMs / 1000f:0.0} / 1 秒",
        ElixirCheck.NotReady => "等待技能或接口就绪",
        ElixirCheck.Busy => "当前动作或威胁优先",
        ElixirCheck.Submitted => "已提交，等待读条完成",
        ElixirCheck.Full => "体力和魔力已满",
        _ => "",
    };

    private bool SkipElixir(ElixirCheck reason, bool reset = true)
    {
        if (reset) restWindow.Reset();
        lastRestAt = Environment.TickCount64;
        lastRestCheck = Preferences.Current.PvpAutoElixir ? reason : ElixirCheck.Disabled;
        if (statsOwner != 0) diagnostics.Observe(lastRestCheck.Value, restWindow.ElapsedMs);
#if JOURNAL
        if (AutomaticOffense && lastRestCheck is not (ElixirCheck.Disabled or ElixirCheck.Busy or ElixirCheck.Full) &&
            (reason == ElixirCheck.Submitted || JournalDue(Feed.Rest, 2500)))
            JournalNotice("圣灵药判断", reason == ElixirCheck.Waiting ? "等待安全站定" : RestStatus);
#endif
        return false;
    }

    private bool TryElixir(ActionManager* manager, IPlayerCharacter player, long now)
    {
        if (!Preferences.Current.PvpAutoElixir || client.TerritoryType == PvpTargetPolicy.Den)
            return SkipElixir(ElixirCheck.Disabled);
        if (!PvpRestWindow.NeedsRecovery(player.CurrentHp, player.MaxHp, player.CurrentMp, player.MaxMp))
            return SkipElixir(ElixirCheck.Full);
        if (now < nextSupplement.GetValueOrDefault(Elixir) ||
            ActionManager.MemberFunctionPointers.ClassifyTarget == null)
            return SkipElixir(ElixirCheck.NotReady);
        var map = AgentMap.Instance();
        if (map == null) return SkipElixir(ElixirCheck.NotReady);
        if (map->IsPlayerMoving || condition[ConditionFlag.Jumping] || condition[ConditionFlag.Jumping61])
            return SkipElixir(ElixirCheck.Moving);
        var position = player.Position;
        if (!float.IsFinite(position.LengthSquared())) return SkipElixir(ElixirCheck.NotReady);
        if (ThreatNearby(player, position) is { } threat) return SkipElixir(threat);
        if (RiskyDrink(player, now)) return SkipElixir(ElixirCheck.Busy);
        if (!restWindow.Ready(now, position, false, false, resting: true))
        {
            SkipElixir(ElixirCheck.Waiting, false);
            if (!PvpRestWindow.ReserveRest(condition[ConditionFlag.InCombat], player.CurrentHp,
                player.MaxHp, player.CurrentMp, player.MaxMp) ||
                manager->GetActionStatus(ActionType.Action, Elixir, player.GameObjectId) != 0) return false;
            state = "准备使用军用圣灵药，" + RestStatus + "。";
            return true;
        }
        // Do not turn or move the player, nor attempt to force a cast to finish.
        if (map->IsPlayerMoving) return SkipElixir(ElixirCheck.Moving);
        var before = submitted;
        if (!TrySupplement(manager, player, Elixir, now)) return SkipElixir(ElixirCheck.NotReady, false);
        SkipElixir(submitted != before ? ElixirCheck.Submitted : ElixirCheck.NotReady, false);
        restWindow.Reset();
        return true;
    }

    private ElixirCheck? ThreatNearby(IPlayerCharacter player, Vector3 origin)
    {
        // Include hostile NPCs and players regardless of line of sight, facing,
        // Guard, invulnerability or whether they are presently targetable.
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IBattleChara { IsDead: false, CurrentHp: > 0, Address: not 0 } actor ||
                actor.EntityId == player.EntityId) continue;
            if (!PvpRestWindow.Nearby(actor.Position - origin, player.HitboxRadius, actor.HitboxRadius)) continue;
            if (actor is IBattleNpc npc && (PvpRestWindow.Harmless(client.TerritoryType, npc.BaseId, npc.NameId) ||
                PvpRestWindow.NeutralStone(client.TerritoryType, npc.BaseId, npc.NameId, npc.OwnerId, npc.MaxHp)))
                continue;
            if (ActionManager.ClassifyTarget((Character*)actor.Address) == ActionManager.TargetCategory.Enemy)
                return actor is IPlayerCharacter ? ElixirCheck.Player : ElixirCheck.Npc;
        }
        return null;
    }
}
