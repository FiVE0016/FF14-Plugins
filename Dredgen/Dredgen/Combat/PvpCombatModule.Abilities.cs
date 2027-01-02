using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using Pld = LocalToolkit.PvpPaladinPolicy;
using static LocalToolkit.PvpAbilityPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly Dictionary<uint, long> nextSupplement = [];
    private readonly HashSet<uint> loggedSupplements = [];
    private bool probeObstructed;
    private int supplements;

    private static float GcdRemaining(ActionManager* manager)
    {
        if (ActionManager.MemberFunctionPointers.GetRecastGroupDetail == null) return 0;
        // Sheet group 58 (weaponskills and spells) is zero-based index 57.
        var gcd = manager->GetRecastGroupDetail(57);
        return gcd != null && gcd->IsActive ? Math.Max(0, gcd->Total - gcd->Elapsed) : 0;
    }

    // White Mage's Miracle can be the opener. A self-only cleanse must not
    // depend on an offensive target or the order of combat flag updates.
    private bool TryCleanse(ActionManager* manager, IPlayerCharacter player, long now,
        ReadOnlySpan<uint> statuses)
    {
#if JOURNAL
        if (AutomaticOffense && statuses.Contains(3085u) && JournalDue(Feed.Cleanse, 1200))
            JournalNotice("净化判断", !Preferences.Current.PvpAutoPurify ? "变形时净化关闭" :
                player.CurrentMp < 2000 ? "变形时魔力不足" : statuses.Contains(3248u) ?
                "变形时已有活性" : "变形时检查净化");
#endif
        if (!Preferences.Current.PvpAutoPurify || !NeedsPurify(player.CurrentMp, statuses) ||
            !TrySupplement(manager, player, Purify, now, exactSelf: true)) return false;
        HealBlocked(player, now, "优先净化");
        return true;
    }

    // Survival casts do not require an enemy. Failed readiness checks fall
    // through, but a native UseAction attempt always consumes this tick.
    private bool TrySurvival(ActionManager* manager, IPlayerCharacter player, long now,
        PvpExecutionDefense.Signal warning = default, bool incomingOnly = false)
    {
        var config = Preferences.Current;
        Span<uint> storage = stackalloc uint[64];
        var statuses = storage[..CopyStatuses(player, storage)];
        var hp = player.CurrentHp;
        var max = player.MaxHp;
        if (TryCleanse(manager, player, now, statuses)) return true;
        if (Incapacitated(statuses))
        {
            if (statsOwner != 0) diagnostics.Wait(RotationCheck.Control);
            HealBlocked(player, now, "受控");
            state = "等待眩晕或诱惑解除。";
            return true;
        }
        var paladin = player.ClassJob.RowId == Pld.Job;
        var hallowed = paladin && statuses.Contains(Pld.Hallowed);
        if (!incomingOnly && paladin && !hallowed && TryPhalanx(manager, player, now, statuses))
        {
            HealBlocked(player, now, "职能减伤");
            return true;
        }
        AssessFocusDefense(player, now, statuses);
        if (!hallowed && TryExecutionDefense(manager, player, now, statuses, warning)) return true;
        if (incomingOnly) return false;
        // A confirmed nearby Samurai mark is not a Guard opportunity. Only
        // try an already-authorized retreat, yielding to manual action replies.
        if (focusPlan.Marked && focusPlan.Retreat && !focusPlan.Critical && config.PvpDash.EscapeFocus &&
            !warriorTiming.YieldAttack(now) && !warriorTiming.Waiting(now) &&
            TryDefensiveDash(manager, player, visibleTarget(), now, escapeOnly: true))
        {
            HealBlocked(player, now, "优先撤退");
            return true;
        }
        if (config.PvpAutoGuard && !hallowed)
        {
            var regular = CanGuard(hp, max, config.PvpGuardThreshold, statuses);
            var predicted = config.PvpPredictGuard && (Awareness.Active && Awareness.ShouldGuard || focusPlan.EarlyGuard);
            var early = !regular && (config.PvpBurstGuard && burst.Threatened || predicted) &&
                !PvpMitigation.IsInvulnerable(statuses) && GuardAllowed(statuses);
            focusCanGuard = regular || early;
            if (focusCanGuard && now >= stats.GuardReadyAt && TrySupplement(manager, player, Guard, now, earlyGuard: early))
            {
                HealBlocked(player, now, "优先防御");
                if (early && focusPlan.EarlyGuard) TraceFocus(now, "优先处理提前防御。");
                return true;
            }
        }
        if (TryRecuperate(manager, player, now, true, true, warning.Source != 0)) return true;
        if (hallowed) return false;
        if (paladin && config.PvpAutoRole && client.IsPvPExcludingDen &&
            config.PvpAutoGuard && Low(hp, max, config.PvpGuardThreshold) && !statuses.Contains(4168u) &&
            manager->GetAdjustedActionId(RoleSlot) == Pld.Rampart &&
            TrySupplement(manager, player, Pld.Rampart, now)) return true;
        if (!config.PvpAutoAbilities || paladin && statuses.Contains(3026u)) return false;
        float earth = 0;
        if (statuses.Contains(3171u))
            foreach (var entry in player.StatusList)
                if (entry.StatusId == 3171) { earth = entry.RemainingTime; break; }
        var defense = JobDefense(player.ClassJob.RowId, hp, max, player.ShieldPercentage, statuses, earth);
        return defense != 0 && TrySupplement(manager, player, defense, now);
    }

    private bool TryOffense(ActionManager* manager, IPlayerCharacter player, Plan plan, ulong visible, long now)
    {
        var config = Preferences.Current;
        if (!Weave(GcdRemaining(manager))) return false;
        // Onslaught precedes Orogeny in Wrath's melee weave. The replacement
        // plan already verified a hostile in the 5y combo range (Orogeny: 6y).
        if (config.PvpAutoAbilities && plan.SkippedOnslaught && player.ClassJob.RowId == 21 &&
            !WarriorMovingOut(plan.Enemy, player.HitboxRadius, PvpWarriorPolicy.Orogeny) &&
            resolver?.AllowsOrogeny == true && TrySupplement(manager, player, 29080, now, contact: plan.Enemy)) return true;
        if (config.PvpAutoAbilities && player.ClassJob.RowId == 31 && plan.Action is 29405 or 29407)
        {
            Span<uint> storage = stackalloc uint[64];
            if (BoostTool(plan.Action, storage[..CopyStatuses(player, storage)]) &&
                TrySupplement(manager, player, 29414, now)) return true;
        }
        if (!config.PvpAutoRole || client.TerritoryType == PvpTargetPolicy.Den) return false;
        var action = manager->GetAdjustedActionId(RoleSlot);
        if (action is RoleSlot or SpeedStar or 0 or >= PvpTargetPolicy.SingleTarget ||
            action == plan.Action || data.GetExcelSheet<Skill>().GetRowOrDefault(action) is not { IsRoleAction: true } row ||
            !MatchesRole(row.ClassJobCategory.Value, player.ClassJob.RowId)) return false;
        if (player.ClassJob.RowId is Pld.Job or PvpWarriorPolicy.Job && action == Pld.Rampart) return false;
        if (RoleSelf(action, player.CurrentHp, player.MaxHp))
            return TrySupplement(manager, player, action, now);
        if (action is not (43248 or 43251 or 43254 or 43257 or 43291) ||
            !IsHostile(row, player.ClassJob.RowId, true) ||
            Choose(player, row, visible, true, role: true) is not { } enemy) return false;
        return TrySupplement(manager, player, action, now, enemy.GameObjectId);
    }

    // Check the actual role slot. CC and the Wolves' Den do not offer this action.
    private bool TrySpeedStar(ActionManager* manager, IPlayerCharacter player, bool attacking, long now)
    {
        if (!Preferences.Current.PvpAutoRole || player.ClassJob.RowId is not (23 or 31 or 38) ||
            client.TerritoryType == PvpTargetPolicy.Den || now < nextSupplement.GetValueOrDefault(SpeedStar) ||
            data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(client.TerritoryType)
                is not { IsPvpZone: true, TerritoryIntendedUse.RowId: 18 or 39 } zone ||
            !SpeedStarReady(zone.TerritoryIntendedUse.RowId, manager->GetAdjustedActionId(RoleSlot),
                player.StatusList.Any(x => x.StatusId == SpeedStarBuff), attacking, GcdRemaining(manager))) return false;
        // Casting another ability while running can cancel the stronger Sprint.
        if (!attacking && player.StatusList.Any(x => x.StatusId is 1342 or 2996 or 2997 or 3125 or 4385)) return false;
        return TrySupplement(manager, player, SpeedStar, now);
    }

    private bool TrySupplement(ActionManager* manager, IPlayerCharacter player, uint action, long now, ulong enemy = 0,
        bool earlyGuard = false, ulong contact = 0, bool urgentHeal = false, bool exactSelf = false)
    {
        bool heal = action == Recuperate;
        bool recheck = heal && urgentHeal && stats.CanRecheckHeal(now);
        var delay = nextSupplement.GetValueOrDefault(action) - now;
        var remaining = heal ? DefenseRemaining(manager, action) : -1f;
        if (!recheck && delay > 0)
        {
            if (!heal) return false;
            bool reserve = PvpSelfHeal.Reserve(urgentHeal, delay, remaining);
            HealReport(player, now, "补充技能间隔", null, remaining, reserve ? "等待" : "跳过");
            if (reserve) state = "即将可以自愈，暂缓攻击。";
            return reserve;
        }
        if (PvpFullRotation.UtilityMovement(action) ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(action) is not { IsPvP: true } row ||
            row.TargetArea || row.AffectsPosition || row.ActionCategory.RowId != 4 ||
            (enemy == 0 && !row.CanTargetSelf) ||
            (row.IsRoleAction ? manager->GetAdjustedActionId(RoleSlot) != action :
                action is not (Purify or Guard or Recuperate or Sprint or Elixir) && row.ClassJob.RowId != player.ClassJob.RowId))
        {
            if (heal) HealBlocked(player, now, "技能不可用");
            return false;
        }
        var aid = !heal && !exactSelf && enemy == 0 && contact == 0 && row.CanTargetParty && Preferences.Current.PvpPreferSelected
            ? PreferredSupplement(manager, player, row) : 0;
        var target = enemy != 0 ? enemy : aid != 0 ? aid : player.GameObjectId;
        if (manager->GetAdjustedActionId(action) != action)
        {
            if (heal) HealBlocked(player, now, "技能替换");
            return false;
        }
        var status = manager->GetActionStatus(ActionType.Action, action, target);
        if (status != 0 || heal && remaining > 0)
        {
            if (action == Sprint) SprintWait(SprintBlock.Unavailable, status);
#if JOURNAL
            if (status != 0 && action is Purify or Elixir)
                JournalCheck(action, status, action == Purify ? "净化暂不可用" : "圣灵药暂不可用");
#endif
            if (!heal) return false;
            bool reserve = PvpSelfHeal.Reserve(urgentHeal, 0, remaining);
            HealReport(player, now, remaining > 0 ? "等待复唱" : "技能不可用", status, remaining,
                reserve ? "等待" : "跳过");
            if (reserve) state = "即将可以自愈，暂缓攻击。";
            return reserve;
        }
        if (!Driving || manager->ActionQueued || now < holdUntil || !heal && action != Purify && hasSoftTarget())
        {
            if (heal) HealReport(player, now, !Driving ? "控制权" : now < holdUntil ? "输入保护" : "技能队列",
                status, remaining, "等待");
            return true;
        }
        var earthHeal = action == 29483 && enemy == 0 && contact == 0 && Low(player.CurrentHp, player.MaxHp, 65);
        if (!earthHeal && !GuardAllowsAction(action, enemy != 0 ? enemy : contact))
        {
            if (heal) HealBlocked(player, now, "场景限制");
            return false;
        }
        if (!PrepareAttack(row, enemy, now, out var aim))
        {
            if (heal) HealBlocked(player, now, "准备失败");
            return false;
        }
        if (PvpWhiteMagePolicy.Aid(action) && !PrepareWhiteMageAid(row, target, out aim)) return false;
        var empty = visibleTarget() == 0;
        if (action == Sprint && !SprintSafe(manager, player)) return true;
        if (!TravelAllowsSubmission(manager, action))
        {
            if (action == Sprint) SprintWait(SprintBlock.Queue);
            if (heal) HealReport(player, now, "队列占用", status, remaining, "等待");
            return true;
        }
        submitting = true;
        try
        {
            var before = manager->LastUsedActionSequence;
            var requestAt = Environment.TickCount64;
            var sent = aid != 0 ? SendSelectedAid(manager, action, aid) :
                SendAutomatic(manager, action, target);
            if (sent == null) return !MayScanAfterVeto(manager, aid, before);
            nextTick = now + 200;
            if (!RecordAttempt(manager, action, now, before, sent.Value, enemy != 0 ? enemy : contact, requestAt, aim: aim))
            {
                if (heal) HealReport(player, now, "施放失败", status, remaining, "被拒绝");
                nextSupplement[action] = now + 500;
                Blocked(action, 0, "补充技能提交被拒绝");
                DescribeBlock(now);
                return true;
            }
            if (heal) HealReport(player, now, urgentHeal ? "紧急" : "常规", status, remaining, "已提交");
            if (action != Guard)
                nextSupplement[action] = now + (action == Recuperate ? 1050 : 1500);
            else if (earlyGuard)
            {
                // Keep the recent loss sample until Guard actually takes
                // effect. A rejection should not erase the burst warning.
                ++earlyGuards;
                log.Information("[PvP] 已提交提前防御，近 1 秒损失 {Drop}% 最大体力，当前剩余 {Hp}%，锁定 {Aiming} 人，近 1.2 秒命中 {Incoming} 人。",
                    burst.DropPercent, player.CurrentHp * 100UL / Math.Max(1u, player.MaxHp), Awareness.Targeting, Awareness.Attackers);
            }
            lastCast = now;
            ++submitted;
            ++supplements;
            if (empty && enemy != 0) ObserveEmptyCast(action, true);
            state = $"自动循环中，已提交「{row.Name}」。";
            if (action != Sprint && loggedSupplements.Add(action))
                log.Information("[PvP] 首次补充技能 {Action}，返回时主目标为空 {Empty}。", action, visibleTarget() == 0);
            return true;
        }
        finally { submitting = false; }
    }
}
