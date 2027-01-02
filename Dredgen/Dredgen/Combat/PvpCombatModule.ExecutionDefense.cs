using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using GameObjectId = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObjectId;
using Defense = LocalToolkit.PvpExecutionDefense;
using Skill = Lumina.Excel.Sheets.Action;
using static LocalToolkit.PvpAbilityPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly Defense defense = new();
    private readonly Queue<Defense.Signal> incomingLimits = new(32);
    private volatile bool defenseQueued;
    private readonly uint[] ninjaLocks = new uint[16];
    private int ninjaLockCount;
    private (long At, uint Sequence, uint Action) defenseRequest;
    private long nextDefenseSkip;

    private bool ExecutionDefenseEnabled
    {
        get
        {
            var c = Preferences.Current;
            return Defense.CanRespond(AutomaticOffense, !completed, c.PvpAutoGuard, c.PvpAutoRecuperate,
                c.PvpSpiteDefense, c.PvpNinjaDefense, c.PvpNinjaPreheal);
        }
    }

    private void ResetExecutionDefense()
    {
        defense.Reset();
        defenseQueued = false;
        ninjaLockCount = 0;
        defenseRequest = default;
        nextDefenseSkip = 0;
        ResetFocusDefense();
    }

    // Called from the same receiver as QueueArrival. Only copy numeric fields.
    // A covered player's primary and the actual recipient may differ.
    private void QueueExecutionDefense(int generation, uint owner, uint source,
        ActionEffectHandler.Header* header, ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        if (effects == null || targets == null || header->NumTargets != 1) return;
        var action = header->ActionId;
        var primary = header->AnimationTargetId.ObjectId;
        var target = targets[0].ObjectId;
        if (!Defense.ToSelf(owner, source, action, primary, target, 1)) return;
        var result = Defense.Outcome.Warning;
        long damage = 0;
        foreach (var e in effects[0].Effects)
        {
            result = Defense.Decode(action, result, e.Type, e.Param4, e.Value);
            if (e.Type is 3 or 5 or 6 && (e.Param4 & 0x80) == 0)
                damage += e.Value + ((e.Param4 & 0x40) != 0 ? e.Param3 << 16 : 0);
        }
        if (result == Defense.Outcome.Warning && header->SourceSequence == 0) return;
        var signal = new Defense.Signal(Environment.TickCount64, source, action, header->SourceSequence,
            result, damage, primary != owner);
        lock (tacticalQueue)
        {
            if (generation != tacticalGeneration || owner != tacticalSelf) return;
            if (incomingLimits.Count >= 32) incomingLimits.Dequeue();
            incomingLimits.Enqueue(signal);
            defenseQueued = true;
        }
    }

    private void DrainExecutionDefense(long now)
    {
        Span<Defense.Signal> batch = stackalloc Defense.Signal[32];
        var count = 0;
        lock (tacticalQueue)
        {
            while (incomingLimits.TryDequeue(out var hit)) batch[count++] = hit;
            defenseQueued = false;
        }
        if (!ExecutionDefenseEnabled || tacticalZone != client.TerritoryType ||
            objects.LocalPlayer is not { Address: not 0, IsDead: false } player || player.EntityId != tacticalSelf) return;
        var cfg = Preferences.Current;
        foreach (var hit in batch[..count])
        {
            if (now - hit.At > 2000 || !IsDuelOpponent(hit.Source) ||
                !(hit.Action == Defense.Spite ? cfg.PvpSpiteDefense : cfg.PvpNinjaDefense) ||
                !defense.Observe(hit, out var elapsed) || !cfg.PvpOffenseDiagnostics) continue;
            if (hit.Result == Defense.Outcome.Warning)
            {
                log.Information("[斩杀自救] 敌方 {Action} 首段 #{Seq} 指向本人，转移 {Redirected}，当前体力 {Hp}/{Max}，魔力 {Mp}，已有防御 {Guard}。不计伤害。",
                    hit.Action, hit.Sequence, hit.Redirected, player.CurrentHp, player.MaxHp, player.CurrentMp,
                    player.StatusList.Any(s => s.StatusId is 3054 or 3673));
                continue;
            }
            var outcome = hit.Result switch
            {
                Defense.Outcome.Execute => "处决", Defense.Outcome.Damage => "伤害",
                Defense.Outcome.Avoided => "未命中、抵抗或无效", _ => "其他"
            };
            log.Information("[斩杀自救] 敌方 {Action} 效果 {Outcome}，距首段 {Ms} 毫秒，伤害字段 {Damage}，观察体力 {Hp}/{Max}，防御 {Guard}。不据此推算实际扣血。",
                hit.Action, outcome, elapsed, hit.Damage, player.CurrentHp, player.MaxHp,
                player.StatusList.Any(s => s.StatusId is 3054 or 3673));
        }
    }

    private Defense.Signal CurrentExecutionThreat(long now)
    {
        if (!ExecutionDefenseEnabled || tacticalZone != client.TerritoryType) return default;
        var cfg = Preferences.Current;
        var hit = defense.Current(now, cfg.PvpSpiteDefense, cfg.PvpNinjaDefense && cfg.PvpAutoRecuperate);
        return hit.Source != 0 && IsDuelOpponent(hit.Source) ? hit : default;
    }

    // The radar scan contributes candidate IDs only. Re-read allegiance,
    // intent, Guard, Bind, native range and line of sight at decision time.
    private bool NinjaThreat(IPlayerCharacter player, long now, out bool chain)
    {
        chain = false;
        if (ninjaLockCount == 0 || !player.IsTargetable || now - Awareness.SampleTime is < 0 or > 220 ||
            ActionManager.MemberFunctionPointers.GetActionInRangeOrLoS == null ||
            ActionManager.MemberFunctionPointers.ClassifyTarget == null) return false;
        var pending = limitDamage.Owner == player.EntityId && limitZone == client.TerritoryType &&
            limitMax == player.MaxHp && now - lastLimitSample is >= 0 and <= 200 ? limitDamage.Pending(now) : 0;
        if (!Defense.Preheal(player.CurrentHp, player.MaxHp, player.ShieldPercentage, pending, player.CurrentMp, true))
            return false;
        Span<uint> buffer = stackalloc uint[64];
        foreach (var id in ninjaLocks.AsSpan(0, ninjaLockCount))
        {
            if (!IsDuelOpponent(id) || objects.SearchById(id) is not IPlayerCharacter
                { Address: not 0, IsDead: false, IsTargetable: true, CurrentHp: > 0 } other ||
                other.EntityId != id || other.ClassJob.RowId != 30) continue;
            var enemy = InDuel || ActionManager.ClassifyTarget((Character*)other.Address) == ActionManager.TargetCategory.Enemy;
            var states = buffer[..CopyStatuses(other, buffer)];
            chain = states.Contains(PvpNinjaExecution.Ready);
            if (!Defense.CredibleLock(enemy, other.TargetObjectId == player.GameObjectId,
                    Awareness.RecentNinjaLimit(id, now), chain, Edge(player, other), states) ||
                !Defense.Preheal(player.CurrentHp, player.MaxHp, player.ShieldPercentage, pending, player.CurrentMp, chain))
                continue;
            var action = chain ? Defense.Chain : Defense.Opener;
            if (ActionManager.GetActionInRangeOrLoS(action, (GameObject*)other.Address, (GameObject*)player.Address) == 0)
                return true;
        }
        return false;
    }

    private bool TryExecutionDefense(ActionManager* manager, IPlayerCharacter player, long now,
        ReadOnlySpan<uint> self, Defense.Signal hit)
    {
        if (!ExecutionDefenseEnabled || tacticalSelf != player.EntityId || tacticalZone != client.TerritoryType ||
            PvpMitigation.IsInvulnerable(self) || self.Contains(3180u) || self.Contains(895u) ||
            self.Contains(394u) || PvpGuardPolicy.Guarded(self)) return false;
        var cfg = Preferences.Current;
        if (hit.Source != 0)
        {
            if (hit.Action == Defense.Spite && cfg.PvpAutoGuard && now >= stats.GuardReadyAt &&
                GuardAllowed(self) && SubmitDefense(manager, player, Guard, now, "魔弹点名", hit)) return true;
            if (cfg.PvpAutoRecuperate && cfg.PvpSmartRecovery && cfg.PvpRecoveryBudget && AllSkills &&
                FocusCurrent(now) && PvpFocusDefense.SkipRepeatNinja(focusSample, hit.Action is Defense.Opener or Defense.Chain))
            {
                TraceFocus(now, "预回血已恢复到九成以上，未观察到多方来袭，暂缓重复天诛自愈。", budget: true);
                return false;
            }
            if (cfg.PvpAutoRecuperate && Defense.HealWindow(hit, Environment.TickCount64, player.CurrentHp,
                    player.MaxHp, player.CurrentMp) &&
                SubmitDefense(manager, player, Recuperate, now,
                    hit.Action == Defense.Spite ? "魔弹防御不可用" : "天诛首段穿防", hit)) return true;
            var elapsed = Environment.TickCount64 - hit.At;
            var barrier = cfg.PvpAutoAbilities && cfg.PvpSpiteDefense && AllSkills
                ? PvpHealingTiming.Barrier(player.ClassJob.RowId, hit.Action, elapsed, player.ShieldPercentage, self)
                : 0;
            var guardLeft = barrier != 0 ? DefenseRemaining(manager, Guard) : -1;
            var waiting = cfg.PvpAutoGuard && GuardAllowed(self) && guardLeft is > 0 and <= 0.35f &&
                stats.GuardReadyAt <= now + 350;
            if (barrier != 0 && !waiting && !warriorTiming.YieldAttack(now) &&
                SubmitDefense(manager, player, barrier, now, "魔弹点名，改用本人瞬发护盾", hit, exactSelf: true)) return true;
            if (cfg.PvpOffenseDiagnostics && now >= nextDefenseSkip)
            {
                nextDefenseSkip = now + 1200;
                log.Information("[斩杀自救] 敌方 {Action} 首段后 {Ms} 毫秒，未提交。防御允许 {Allowed}，原生冷却 {Cd:F2} 秒（负数未知），退避余 {Wait} 毫秒，自愈冷却 {Heal:F2} 秒，体力 {Hp}/{Max}，魔力 {Mp}，动作锁 {Lock:F2} 秒，职业盾候选 {Barrier}（0 无），检查码 {Status}（负数未查），防御即将转好 {Soon}。",
                    hit.Action, elapsed, cfg.PvpAutoGuard && GuardAllowed(self), DefenseRemaining(manager, Guard),
                    Math.Max(0, stats.GuardReadyAt - now), DefenseRemaining(manager, Recuperate), player.CurrentHp,
                    player.MaxHp, player.CurrentMp, manager->AnimationLock, barrier, barrier == 0 ? -1L :
                    manager->GetActionStatus(ActionType.Action, barrier, player.GameObjectId), waiting);
            }
            return false;
        }
        if (!cfg.PvpNinjaPreheal || !cfg.PvpAutoRecuperate || self.Contains(3190u) ||
            !NinjaThreat(player, now, out var chain)) return false;
        return SubmitDefense(manager, player, Recuperate, now, chain ? "忍者锁定且追击预备" : "忍者锁定预判", default);
    }

    private float DefenseRemaining(ActionManager* manager, uint action)
    {
        if (ActionManager.MemberFunctionPointers.GetRecastGroupDetail == null ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(action) is not { CooldownGroup: > 0 and <= 87 } row) return -1;
        var recast = manager->GetRecastGroupDetail(row.CooldownGroup - 1);
        if (recast == null) return -1;
        return recast->IsActive ? Math.Max(0, recast->Total - recast->Elapsed) : 0;
    }

    private bool SubmitDefense(ActionManager* manager, IPlayerCharacter player, uint action, long now,
        string reason, Defense.Signal hit, bool exactSelf = false)
    {
        var before = manager->LastUsedActionSequence;
        var previous = submitted;
        var consumed = TrySupplement(manager, player, action, now, urgentHeal: action == Recuperate, exactSelf: exactSelf);
        if (submitted != previous && manager->LastUsedActionSequence != before && Preferences.Current.PvpOffenseDiagnostics)
        {
            defenseRequest = (now, manager->LastUsedActionSequence, action);
            if (exactSelf)
                log.Information("[斩杀自救] 护盾兜底，防御原生冷却 {Guard:F2} 秒，自愈原生冷却 {Heal:F2} 秒，魔力 {Mp}，距魔弹预计结算约 {Lead} 毫秒，实际护盾另核。",
                    DefenseRemaining(manager, Guard), DefenseRemaining(manager, Recuperate), player.CurrentMp,
                    Math.Max(0, 1350 - (now - hit.At)));
            log.Information("[斩杀自救] {Reason}，敌方首段 #{EnemySeq}，已请求 {Action} #{Seq}，距点名 {Ms} 毫秒（预判为 -1），体力 {Hp}/{Max}，魔力 {Mp}。等待游戏确认。",
                reason, hit.Sequence, action, defenseRequest.Sequence, hit.Source == 0 ? -1 : now - hit.At,
                player.CurrentHp, player.MaxHp, player.CurrentMp);
        }
        return consumed;
    }

    private void ObserveDefenseReply(PvpMatchStats.Reply reply)
    {
        if (reply.Action == Recuperate && reply.Sequence != 0 && reply.Error == 0)
            lastHealConfirm = reply.At;
        if (defenseRequest.At == 0 || reply.Sequence != defenseRequest.Sequence ||
            reply.At - defenseRequest.At is < 0 or > 3000 ||
            reply.Action != defenseRequest.Action && !(reply.Action == 0 && reply.Error != 0)) return;
        if (Preferences.Current.PvpOffenseDiagnostics)
            log.Information("[斩杀自救] 本人 {Action} #{Seq} {Result}，错误码 {Code}，请求后 {Ms} 毫秒。确认不代表已回血或减伤。",
                defenseRequest.Action, reply.Sequence, reply.Error == 0 ? "游戏确认" : "被拒绝",
                reply.Error, reply.At - defenseRequest.At);
        defenseRequest = default;
    }
}
