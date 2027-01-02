using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using static LocalToolkit.PvpAbilityPolicy;
using Heal = LocalToolkit.PvpSelfHeal.Decision;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long nextHealProbe;

    // A short, self-only wake-up between attack polls. Never consume a one-key
    // press, choose a target, start a drink or wake the offensive rotation here.
    private void ProbeCriticalHeal(long now)
    {
        if (now < nextHealProbe || !AutomaticOffense || !Driving || completed || control.Pending ||
            !Preferences.Current.PvpAutoRecuperate || !InPvp() || now < failedUntil) return;
        nextHealProbe = now + PvpSelfHeal.CheckMs;
        if (objects.LocalPlayer is not { IsDead: false, Address: not 0 } p ||
            p.EntityId != statsOwner || statsOwner == 0 || client.TerritoryType != statsZone ||
            PvpSelfHeal.Decide(true, p.CurrentHp, p.MaxHp, p.CurrentMp, Preferences.Current.PvpHealThreshold,
                true, false, false) != Heal.Urgent) return;
        if (!ready() || !CanQueryActions() || WaitingForMount(now)) return;
        var manager = ActionManager.Instance();
        if (manager == null) return;
        var blocked = PvpSelfHeal.Blocked(
            ((Character*)p.Address)->IsWeaponDrawn || Preferences.Current.PvpWhileSheathed,
            p.IsCasting || condition[ConditionFlag.Casting] ||
            manager->CastActionId != 0 && manager->CastTimeTotal > manager->CastTimeElapsed,
            now < holdUntil, manager->ActionQueued,
            manager->AnimationLock > 0 || manager->AreaTargetingActionId != 0, stats.CanProbeHeal(now));
        if (blocked != null) { HealBlocked(p, now, blocked); return; }
        // Leave time-critical counters and control removal to their normal priority path.
        if (CurrentExecutionThreat(now).Source != 0) { HealBlocked(p, now, "优先自救"); return; }
        Span<uint> buffer = stackalloc uint[64];
        var self = buffer[..CopyStatuses(p, buffer)];
        if (PvpGuardPolicy.Guarded(self)) { HealBlocked(p, now, "防御中"); return; }
        if (TryCleanse(manager, p, now, self)) return;
        if (Incapacitated(self)) { HealBlocked(p, now, "受控"); return; }
        TryRecuperate(manager, p, now, condition[ConditionFlag.InCombat], false, false);
    }

    private bool SelfOnlyRecovery(ActionManager* manager, IPlayerCharacter player, long now, bool combat)
    {
        if (!AutomaticOffense || !Driving || completed) return false;
        Span<uint> storage = stackalloc uint[64];
        var self = storage[..CopyStatuses(player, storage)];
        if (!PvpGuardPolicy.Guarded(self) && TryCleanse(manager, player, now, self)) return true;
        if (Incapacitated(self) || PvpGuardPolicy.Guarded(self))
        {
            HealBlocked(player, now, "受控");
            return false;
        }
        return TryRecuperate(manager, player, now, combat, false, false);
    }

    private void HealBlocked(IPlayerCharacter player, long now, string reason)
    {
#if JOURNAL
        if (player.CurrentHp < player.MaxHp && player.CurrentHp > 0 && !pressed && !previewing && InPvpFight)
            JournalHeal(now, player, reason);
#endif
    }

    private void HealReport(IPlayerCharacter player, long now, string reason, uint? status, float remaining, string result)
    {
#if JOURNAL
        if (!pressed && !previewing && InPvpFight)
            JournalHeal(now, player, reason, status: status, remaining: remaining, result: result);
#endif
    }

    private bool TryRecuperate(ActionManager* manager, IPlayerCharacter player, long now, bool combat,
        bool useFocus, bool warned)
    {
        var config = Preferences.Current;
        var hp = player.CurrentHp;
        var max = player.MaxHp;
        var early = useFocus && focusPlan.EarlyHeal;
        var map = AgentMap.Instance();
        bool moving = map != null && map->IsPlayerMoving;
        var decision = PvpSelfHeal.Decide(config.PvpAutoRecuperate, hp, max, player.CurrentMp,
            config.PvpHealThreshold, combat, moving, early);
        if (decision is Heal.Disabled or Heal.Healthy or Heal.Mana or Heal.Rest)
        {
            HealBlocked(player, now, decision switch {
                Heal.Disabled => "开关关闭", Heal.Mana => "魔力不足", Heal.Rest => "脱战休整", _ => "血量充足" });
            return false;
        }
        var urgent = decision == Heal.Urgent;
        if (!urgent && useFocus)
        {
            var pressure = PvpRecoveryPolicy.Assess(config.PvpSmartRecovery && AllSkills, now, Awareness, burst.Threatened);
            var focused = pressure == PvpPressure.Focused || early;
            if (!early && !warned && (focusPlan.SaveMp != PvpFocusDefense.Save.None ||
                PvpRecoveryPolicy.SaveMp(pressure, hp, max, player.CurrentMp)))
            {
                if (focusPlan.SaveMp != PvpFocusDefense.Save.None)
                    TraceFocus(now, focusPlan.SaveMp == PvpFocusDefense.Save.ReserveLast
                        ? "低压时保留最后一次自愈所需魔力。" : "缺口较小，暂缓低收益自愈。", budget: true);
                HealBlocked(player, now, "保留魔力");
                return false;
            }
            if (!warned && config.PvpSmartRecovery && config.PvpRecoveryBudget && AllSkills &&
                AwaitCoveredHeal(player, now, focused || focusPlan.Critical || burst.Threatened))
            {
                HealBlocked(player, now, "等待治疗");
                return false;
            }
            if (player.ClassJob.RowId == PvpWarriorPolicy.Job &&
                warriorTiming.DeferHeal(now, hp, max, burst.Threatened || focused))
            {
                HealBlocked(player, now, "战士延后");
                return false;
            }
        }
        if (useFocus) focusCanHeal = true;
        if (!TrySupplement(manager, player, Recuperate, now, urgentHeal: urgent || early, exactSelf: true)) return false;
        if (early) TraceFocus(now, "优先处理自愈。");
        return true;
    }
}
