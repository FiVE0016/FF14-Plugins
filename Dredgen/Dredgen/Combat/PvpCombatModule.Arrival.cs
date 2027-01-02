using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using GameObjectId = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObjectId;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly Queue<PvpArrivalPolicy.Signal> arrivals = new(TacticalCapacity);
    private volatile bool collectArrivals;
    private volatile bool collectNinja;
    private volatile bool collectSpiteHeals;
    private readonly Queue<(long At, uint Target, int Amount)> spiteHeals = new(64);

    // Only short-lived target-side healing effects. This also admits an
    // enemy's self-heal, which is intentionally excluded from hostile hits.
    private void QueueSpiteHeals(int generation, uint owner, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        if (effects == null || targets == null) return;
        Span<(uint Target, int Amount)> batch = stackalloc (uint, int)[32];
        var n = 0;
        for (var i = 0; i < Math.Min(32, (int)header->NumTargets); ++i)
        {
            var id = targets[i].ObjectId;
            if (id is 0 or 0xE0000000 || id == owner) continue;
            foreach (var e in effects[i].Effects)
            {
                if (e.Type != 4 || (e.Param4 & 0x80) != 0) continue;
                var amount = e.Value + ((e.Param4 & 0x40) != 0 ? e.Param3 << 16 : 0);
                if (amount <= 0) continue;
                batch[n++] = (id, amount);
                break;
            }
        }
        if (n == 0) return;
        var at = Environment.TickCount64;
        lock (tacticalQueue)
        {
            if (!collectSpiteHeals || generation != tacticalGeneration || owner != tacticalSelf) return;
            foreach (var receipt in batch[..n])
            {
                if (spiteHeals.Count >= 64) spiteHeals.Dequeue();
                spiteHeals.Enqueue((at, receipt.Target, receipt.Amount));
            }
        }
    }

    private void DrainSpiteHeals(long now)
    {
        Span<(long At, uint Target, int Amount)> batch = stackalloc (long, uint, int)[64];
        var n = 0;
        lock (tacticalQueue)
            while (spiteHeals.TryDequeue(out var receipt)) batch[n++] = receipt;
        foreach (var hit in batch[..n])
            if (now - hit.At <= 240 && finisherHistory.TryGetValue(hit.Target, out var hp))
                hp.ObserveHeal(hit.At, hit.Amount);
    }
    private long nextArrivalLog, nextPendingHoldLog;
    private bool UseArrival => Preferences.Current.PvpArrivalPriority && Preferences.Current.PvpImpactPrediction &&
        Preferences.Current.PvpExecute && AllSkills && AutomaticOffense;

    // Network receiver. Only copy numeric fields. A source-only combo flag
    // is not a hit, but any additional victim effect settles the action.
    private void QueueArrival(int generation, uint owner, uint source, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        if (!collectArrivals || effects == null || targets == null || header->NumTargets == 0) return;
        var ninja = collectNinja && PvpNinjaExecution.Tracks(header->ActionId);
        if (!ninja && !PvpArrivalPolicy.Tracks(header->ActionId)) return;
        var count = Math.Min(32, (int)header->NumTargets);
        var now = Environment.TickCount64;
        Span<PvpArrivalPolicy.Signal> batch = stackalloc PvpArrivalPolicy.Signal[32];
        var n = 0;
        for (var i = 0; i < count; ++i)
        {
            var target = targets[i].ObjectId;
            if (target is 0 or 0xE0000000 || target == source || target == owner) continue;
            var settled = false;
            var primary = PvpArrivalPolicy.Primary(source, owner, target, header->AnimationTargetId.ObjectId,
                count, header->SourceSequence);
            foreach (var e in effects[i].Effects)
            {
                if (!PvpArrivalPolicy.Settles(primary, header->ActionId, e.Type, e.Param4, e.Value)) continue;
                settled = true;
                break;
            }
            if (!settled && !primary) continue;
            batch[n++] = new(now, source, target, header->ActionId, header->SourceSequence, settled);
        }
        if (n == 0) return;
        lock (tacticalQueue)
        {
            if (!collectArrivals || generation != tacticalGeneration || owner != tacticalSelf) return;
            foreach (var hit in batch[..n])
            {
                if (arrivals.Count >= TacticalCapacity) arrivals.Dequeue();
                arrivals.Enqueue(hit);
            }
        }
    }

    // Drain at decision cadence, independent of the map and 100 ms focus scan.
    private void DrainArrivals(long now)
    {
        if (collectSpiteHeals) DrainSpiteHeals(now);
        if (!collectArrivals || !UseArrival) return;
        var ninja = Preferences.Current.PvpNinjaExecution && CurrentJob == 30;
        collectNinja = ninja;
        Span<PvpArrivalPolicy.Signal> batch = stackalloc PvpArrivalPolicy.Signal[TacticalCapacity];
        var n = 0;
        lock (tacticalQueue)
            while (arrivals.TryDequeue(out var signal)) batch[n++] = signal;
        if (n == 0) return;
        var sheet = data.GetExcelSheet<Skill>();
        foreach (var hit in batch[..n])
        {
            if (now - hit.At > 1600 || !finisherHistory.TryGetValue(hit.Target, out var hp)) continue;
            var track = ninja && PvpNinjaExecution.Tracks(hit.Action);
            if (hit.Settled)
            {
                hp.Arrival?.Observe(hit);
                if (track) hp.Arrival?.Ninja?.Observe(hit);
                continue;
            }
            // A front-line opponent may be targeting the third team. Never
            // estimate their attack as friendly fire from our own party.
            if (InDuel || ActionManager.MemberFunctionPointers.ClassifyTarget == null ||
                objects.SearchById(hit.Source) is not IPlayerCharacter { Address: not 0 } sender ||
                sender.EntityId != hit.Source ||
                ActionManager.ClassifyTarget((Character*)sender.Address) is not
                    (ActionManager.TargetCategory.Party or ActionManager.TargetCategory.Alliance or ActionManager.TargetCategory.Friendly) ||
                objects.SearchById(hit.Target) is not IPlayerCharacter { Address: not 0, IsDead: false, IsTargetable: true } victim ||
                victim.EntityId != hit.Target ||
                ActionManager.ClassifyTarget((Character*)victim.Address) != ActionManager.TargetCategory.Enemy ||
                sheet.GetRowOrDefault(hit.Action) is not { IsPvP: true, CanTargetHostile: true, TargetArea: false } skill ||
                skill.CanTargetAlly || skill.CanTargetParty || skill.CanTargetAlliance || skill.CanTargetSelf) continue;
            var ledger = hp.Arrival ??= new();
            ledger.Observe(hit);
            if (track) (ledger.Ninja ??= new()).Observe(hit);
        }
    }

    private PvpArrivalPolicy.Forecast PendingForecast(IBattleChara enemy, long now, int delay, PvpFinisherPolicy hp)
    {
        if (delay < 950 || hp.Arrival is not { } ledger || !ledger.HasPending(now)) return default;
        Span<uint> buffer = stackalloc uint[64];
        return ledger.Assess(now, enemy.EntityId, enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage,
            delay, buffer[..CopyEnemyStatuses(enemy, buffer)], client.TerritoryType, hp.RecentLoss(now));
    }

    // Called only for reserved, slow single-target finishes. The dedicated
    // Ninja opener has its own bounded observation and chain deadline.
    private bool HoldPendingFinish(IBattleChara enemy, Skill row, long now, int delay, PvpFinisherPolicy hp)
    {
        if (!UseArrival || row.RowId == PvpNinjaExecution.Opener || !PvpOffensePolicy.Reserve(row.RowId) ||
            row.TargetArea || row.AffectsPosition || row.EffectRange > 0 || !row.CanTargetHostile ||
            hp.Arrival == null || delay < 950 ||
            PvpTargetPolicy.Preferred(Preferences.Current.PvpPreferSelected, visibleTarget(), enemy.GameObjectId) ||
            Preferences.Current.PvpPrioritizeElixir && DrinkingElixir(enemy)) return false;
        var risk = PendingForecast(enemy, now, delay, hp);
        if (!risk.Strong) return false;
        if (Preferences.Current.PvpOffenseDiagnostics && now >= nextPendingHoldLog)
        {
            nextPendingHoldLog = now + 1400;
            log.Information("[进攻判断] 友方待结算，暂缓自动收割 {Action}，目标 {Hp}/{Max}，盾 {Shield}%，本人预计 {Delay} 毫秒，友方 {Count} 人预计 {Estimate}，最晚约 {Last} 毫秒，近 800 毫秒净掉血 {Loss}，快速集火 {Focus}。未提交，预计值不计作伤害。",
                row.RowId, enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage, delay, risk.Sources,
                risk.Estimated, risk.LastMs, hp.RecentLoss(now), risk.Focus);
        }
        return true;
    }

    private bool ArrivalRisk(IBattleChara enemy, Skill row, long now)
    {
        if (!UseArrival || enemy is not IPlayerCharacter || !row.CanTargetHostile || row.TargetArea ||
            row.AffectsPosition || row.EffectRange > 0 || row.Range <= 0 || PvpDisplacementCatalog.Get(row.RowId).IsMovement ||
            !PvpArrivalPolicy.Tracks(row.RowId) || !finisherHistory.TryGetValue(enemy.GameObjectId, out var hp) ||
            now - hp.LastSample is < 0 or > 500) return false;
        var delay = PvpArrivalPolicy.Delay(row.RowId, impactTiming.Typical(row.RowId), row.Cast100ms * 100);
        if (delay < 950) return false;
        var count = 0;
        var execute = false;
        var signal = hp.Arrival != null && hp.Arrival.AtRisk(now, enemy.EntityId, enemy.CurrentHp, enemy.MaxHp,
            enemy.ShieldPercentage, delay, out count, out execute);
        var risk = signal ? default : PendingForecast(enemy, now, delay, hp);
        var recovery = false;
        if (!signal && !risk.Strong && !hp.LikelyGone(now, delay, enemy.ShieldPercentage, out _))
        {
            if (!Preferences.Current.PvpSmartFinisher) return false;
            if (row.RowId == PvpMachinistPolicy.Spite && objects.LocalPlayer is { } player)
            {
                Span<uint> own = stackalloc uint[64], target = stackalloc uint[64];
                var self = own[..CopyStatuses(player, own)];
                var effects = target[..CopyEnemyStatuses(enemy, target)];
                var effective = PvpTargetPolicy.EffectiveHp(enemy.CurrentHp, enemy.MaxHp,
                    enemy.ShieldPercentage, SpiteTaken(enemy, effects, self, SpiteHorizon(), now));
                var limit = PvpImpactProtection.SpiteLimit(client.TerritoryType, enemy.ClassJob.RowId, self);
                recovery = hp.RecoveryRisk(now, delay, enemy.CurrentMp, effective, limit);
            }
            if (!recovery && hp.ShortRisk(now, enemy.ShieldPercentage, delay,
                    PvpMapSheet.Find(client.TerritoryType) is { IsLargeBattle: true }, risk)
                == PvpFinisherPolicy.Risk.Clear) return false;
        }
        if (Preferences.Current.PvpOffenseDiagnostics && now >= nextArrivalLog)
        {
            nextArrivalLog = now + 1800;
            log.Information("[进攻判断] 落点风险，技能 {Action}，预计 {Delay} 毫秒，目标 {Hp}/{Max}，盾 {Shield}%，待结算来源 {Sources}，低血处决 {Execute}，依据 {Why}。仅调整优先级，保留手选与唯一可用目标。",
                row.RowId, delay, enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage, Math.Max(count, risk.Sources), execute,
                signal ? "已确认动作尚无效果" : risk.Strong ? "友方待结算" :
                recovery ? "可自愈或近期获盾，斩杀余量不足" : "短时集火或近期连续掉血");
        }
        return true;
    }

    private long nextNinjaArrivalLog, nextNinjaWaitLog, nextNinjaChainLog;

    private bool HoldNinjaChain(IPlayerCharacter player, uint action)
    {
        if (action != PvpNinjaExecution.Chain || !Preferences.Current.PvpNinjaExecution ||
            !AutomaticOffense || player.ClassJob.RowId != 30) return false;
        var seconds = 0f;
        foreach (var status in player.StatusList)
        {
            if (status.StatusId != PvpNinjaExecution.Ready) continue;
            seconds = status.RemainingTime;
            break;
        }
        if (!PvpNinjaExecution.Expiring(action, seconds)) return false;
        var now = Environment.TickCount64;
        if (Preferences.Current.PvpOffenseDiagnostics && now >= nextNinjaChainLog)
        {
            nextNinjaChainLog = now + 1500;
            log.Information("[进攻判断] 星遁天诛追击预备剩余 {Ms:F0} 毫秒，未满足 {Margin:F0} 毫秒请求余量，跳过自动追击。未提交。",
                seconds * 1000, PvpNinjaExecution.ChainMargin * 1000);
        }
        return true;
    }

    private bool NinjaArrivalRisk(IBattleChara enemy, uint action, long now) =>
        CheckNinjaArrival(enemy, action, now, false, 0);

    private bool HoldNinjaOpener(IBattleChara enemy, uint action, ulong visible) =>
        action == PvpNinjaExecution.Opener && CheckNinjaArrival(enemy, action, Environment.TickCount64, true, visible);

    private bool CheckNinjaArrival(IBattleChara enemy, uint action, long now, bool final, ulong visible)
    {
        if (action is not (PvpNinjaExecution.Opener or PvpNinjaExecution.Chain) ||
            !Preferences.Current.PvpNinjaExecution || !UseArrival || CurrentJob != 30 ||
            enemy is not IPlayerCharacter || !finisherHistory.TryGetValue(enemy.GameObjectId, out var hp) ||
            now - hp.LastSample is < 0 or > 500 || hp.Arrival?.Ninja is not { } ninja) return false;
        Span<uint> buffer = stackalloc uint[64];
        var risk = ninja.Assess(now, enemy.EntityId, enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage,
            buffer[..CopyEnemyStatuses(enemy, buffer)], client.TerritoryType, impactTiming.Typical(action));
        // The effect may have arrived a frame before HP synchronised. Keep
        // comparing other eligible targets without opening a second wait.
        var decision = final
            ? ninja.Hold(now, action, PvpDisplacementPolicy.HasTarget(visible),
                Preferences.Current.PvpPrioritizeElixir && DrinkingElixir(enemy), risk)
            : risk.Late || ninja.Watching(now, action);
        if (!decision) return false;
        ref var next = ref (final ? ref nextNinjaWaitLog : ref nextNinjaArrivalLog);
        if (risk.Late && Preferences.Current.PvpOffenseDiagnostics && now >= next)
        {
            next = now + 1200;
            log.Information("[进攻判断] 星遁天诛 {Action}，{Decision}，目标 {Hp}/{Max}，盾 {Shield}%，本人预计 {Delay} 毫秒落地，其他来源 {Sources}，魔弹 {Sniper}，天诛 {Execution}，预估 {Amount}，最晚约 {Last} 毫秒。预测不计作实际扣血。",
                action, final ? "暂缓自动首发，继续普通循环" : "优先比较其他同级目标",
                enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage, risk.Delay, risk.Sources,
                risk.Sniper, risk.Execution, risk.Estimate, risk.LastImpact);
        }
        return true;
    }
}
