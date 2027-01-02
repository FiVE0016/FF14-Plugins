using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using System.Numerics;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly Dictionary<ulong, PvpFinisherPolicy> finisherHistory = new();
    private uint finisherZone;
    private ulong finisherOwner;
    private long lastFinisherSample, nextLateTargetLog, nextRecheckLog, nextOffenseLog;
    private readonly PvpOffensePolicy.Retry localRetry = new();
    private bool AutomaticOffense => RotationEnabled && Mode == PvpControlMode.Automatic &&
        !routing && !pressed && !previewing && InPvpFight;

    private void ResetFinisher()
    {
        finisherHistory.Clear();
        finisherZone = 0;
        finisherOwner = 0;
        lastFinisherSample = 0;
    }

    private void SampleFinisher(IPlayerCharacter player, long now)
    {
        var zone = client.TerritoryType;
        if (!InPvpFight)
        {
            ResetFinisher();
            return;
        }
        if (finisherZone != zone || finisherOwner != player.GameObjectId) ResetFinisher();
        finisherZone = zone;
        finisherOwner = player.GameObjectId;
        if (now - lastFinisherSample is >= 0 and < 75 && lastFinisherSample != 0 &&
            player.ClassJob.RowId != PvpMachinistPolicy.Job) return;
        lastFinisherSample = now;
        var origin = player.Position;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { IsDead: false, IsTargetable: true, Address: not 0 } candidate ||
                candidate.GameObjectId is 0 or 0xE0000000 || candidate.GameObjectId == finisherOwner ||
                !IsDuelOpponent(candidate.EntityId) ||
                Vector3.DistanceSquared(origin, candidate.Position) > 60 * 60) continue;
            if (!finisherHistory.TryGetValue(candidate.GameObjectId, out var policy))
                finisherHistory.Add(candidate.GameObjectId, policy = new());
            policy.Sample(now, candidate.CurrentHp, candidate.MaxHp, candidate.ShieldPercentage);
        }
        foreach (var pair in finisherHistory)
            if (pair.Value.LastSample != now) finisherHistory.Remove(pair.Key);
    }

    private long nextSpiteEstimateLog, nextSpiteBonusLog;

    private int SpiteHorizon() => Math.Max(PvpFinisherPolicy.ImpactMs, GuardImpact(PvpMachinistPolicy.Spite));

    private double SpiteTaken(IBattleChara enemy, ReadOnlySpan<uint> target, ReadOnlySpan<uint> self,
        int delay, long now)
    {
        // Only the current vulnerability modifiers have an expiry-sensitive
        // bonus. Keep the actual guard/redirect/field checks unchanged.
        var taken = PvpMitigation.DamageTaken(PvpMachinistPolicy.Spite, target, self);
        if (delay <= 0 || taken <= 0) return taken;
        for (var i = 0; i < target.Length; ++i)
        {
            var id = target[i];
            var factor = PvpMitigation.Vulnerability(id);
            if (factor <= 1 || target[..i].Contains(id)) continue;
            var left = RemainingEffect(enemy, id);
            if (!PvpImpactProtection.DropSpiteBonus(id, left, delay)) continue;
            taken /= factor;
            if (Preferences.Current.PvpOffenseDiagnostics && now >= nextSpiteBonusLog)
            {
                nextSpiteBonusLog = now + 1800;
                log.Information("[进攻判断] [魔弹斩杀线] 状态 {Id} 剩 {Left:F3} 秒，预计 {Delay} 毫秒后结算，排除即将到期的增伤。", id, left, delay);
            }
        }
        return taken;
    }

    private bool SpiteStillLethal(IPlayerCharacter player, IBattleChara enemy, long now)
    {
        if (!AutomaticOffense || !Preferences.Current.PvpImpactPrediction || enemy is not IPlayerCharacter) return true;
        Span<uint> own = stackalloc uint[64], target = stackalloc uint[64];
        var self = own[..CopyStatuses(player, own)];
        var taken = SpiteTaken(enemy, target[..CopyEnemyStatuses(enemy, target)], self, SpiteHorizon(), now);
        var hp = PvpTargetPolicy.EffectiveHp(enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage, taken);
        return CanFinishAtImpact(enemy, now, hp, 0, self);
    }
    private bool CanFinishAtImpact(IBattleChara enemy, long now, double effectiveHp, int allies, ReadOnlySpan<uint> self)
    {
        if (enemy is not IPlayerCharacter) return PvpMachinistPolicy.CanFinish(effectiveHp);
        var cfg = Preferences.Current;
        var calibrate = AutomaticOffense && cfg.PvpImpactPrediction;
        var zone = client.TerritoryType;
        var job = enemy.ClassJob.RowId;
        var limit = calibrate ? PvpImpactProtection.SpiteLimit(zone, job, self) : 40000;
        if (!(effectiveHp > 0 && effectiveHp <= 40000)) return false;
        if (!finisherHistory.TryGetValue(enemy.GameObjectId, out var policy))
            finisherHistory.Add(enemy.GameObjectId, policy = new());
        policy.Sample(now, enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage);
        var delay = cfg.PvpImpactPrediction ? SpiteHorizon() : PvpFinisherPolicy.ImpactMs;
        var observed = calibrate && cfg.PvpSmartFinisher;
        var pass = policy.CanLand(now, enemy.ShieldPercentage, effectiveHp, allies, limit,
            delay, reserveTick: true, observedRecovery: observed);
        if (calibrate && !pass && cfg.PvpOffenseDiagnostics && now >= nextSpiteEstimateLog)
        {
            nextSpiteEstimateLog = now + 2500;
            log.Information("[进攻判断] [魔弹斩杀线] 暂缓候选，区域 {Zone}，目标职业 {Job}，体力 {Hp}，盾 {Shield}%，有效体力 {Effective:F0}，估算上限 {Limit}，预计 {Delay} 毫秒，未同步治疗回执上限 {Heal}，{Reason}。未提交。",
                zone, job, enemy.CurrentHp, enemy.ShieldPercentage, effectiveHp, limit, delay, observed ? policy.PendingHeal(now) : 0,
                effectiveHp > limit ? "超过斩杀线" : "回血或集火风险");
        }
        return pass;
    }

    private long nextSmartImpactLog;

    private PvpFinisherPolicy.Risk ShortImpactRisk(IBattleChara enemy, long now, int delay,
        PvpFinisherPolicy history)
    {
        var pending = UseArrival && history.Arrival != null
            ? PendingForecast(enemy, now, delay, history) : default;
        return history.ShortRisk(now, enemy.ShieldPercentage, delay,
            PvpMapSheet.Find(client.TerritoryType) is { IsLargeBattle: true }, pending);
    }

    // Shared ranking signal. A fast fallback attack must remain usable even
    // when the preferred victim is unlikely to survive a slower projectile.
    private bool FinisherAtRisk(IBattleChara enemy, uint action, long now, int delay)
    {
        var cfg = Preferences.Current;
        if (!cfg.PvpSmartFinisher || !cfg.PvpImpactPrediction || !cfg.PvpExecute || !AutomaticOffense ||
            enemy is not IPlayerCharacter || !finisherHistory.TryGetValue(enemy.GameObjectId, out var policy))
            return false;
        if (now < policy.LastSample) now = Environment.TickCount64;
        if (now - policy.LastSample is < 0 or > 350) return false;
        if (delay <= 0) delay = PvpOffensePolicy.Delay(action, impactTiming.Typical(action),
            data.GetExcelSheet<Skill>().GetRowOrDefault(action)?.Cast100ms * 100 ?? 0);
        return policy.LikelyGone(now, delay, enemy.ShieldPercentage, out _) ||
            delay >= 950 && ShortImpactRisk(enemy, now, delay, policy) != PvpFinisherPolicy.Risk.Clear;
    }

    private bool HoldLateAttack(IBattleChara enemy, Skill row, long now)
    {
        if (!PvpOffensePolicy.Reserve(row.RowId) || enemy is not IPlayerCharacter || !AutomaticOffense ||
            !Preferences.Current.PvpImpactPrediction || !Preferences.Current.PvpExecute ||
            !finisherHistory.TryGetValue(enemy.GameObjectId, out var history)) return false;

        var delay = PvpOffensePolicy.Delay(row.RowId, impactTiming.Typical(row.RowId), row.Cast100ms * 100);
        history.Sample(now, enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage);
        if (HoldPendingFinish(enemy, row, now, delay, history)) return true;
        // The additional veto is confined to the two slow gauge spenders in
        // large battles. Keep the normal rotation, free chains and CC intact.
        var cfg = Preferences.Current;
        if (cfg.PvpSmartFinisher &&
            (row.RowId == PvpMachinistPolicy.Spite || row.RowId == PvpNinjaExecution.Opener && cfg.PvpNinjaExecution) &&
            PvpMapSheet.Find(client.TerritoryType) is { IsLargeBattle: true } &&
            !PvpTargetPolicy.Preferred(cfg.PvpPreferSelected, visibleTarget(), enemy.GameObjectId) &&
            !(cfg.PvpPrioritizeElixir && DrinkingElixir(enemy)))
        {
            // A Ninja opener keeps its dedicated bounded pending-hit wait.
            // Do not turn a pending Ninja signal into an indefinite hold.
            var forecast = row.RowId == PvpNinjaExecution.Opener
                ? history.ShortRisk(now, enemy.ShieldPercentage, delay, true, default)
                : ShortImpactRisk(enemy, now, delay, history);
            if (PvpFinisherPolicy.DelaySpender(forecast))
            {
                if (cfg.PvpOffenseDiagnostics && now >= nextSmartImpactLog)
                {
                    nextSmartImpactLog = now + 1500;
                    var why = forecast switch
                    {
                        PvpFinisherPolicy.Risk.InFlight => "友方伤害可能先到",
                        PvpFinisherPolicy.Risk.LowAndFalling => "残血仍快速下跌",
                        _ => "多方短时集火"
                    };
                    log.Information("[进攻判断] [结算预测] {Why}，暂缓自动极限技 {Action}，目标 {Hp}/{Max}、盾 {Shield}%，近期其他伤害来源 {Sources}（900 毫秒内 {Fresh}），800 毫秒净掉血 {Loss}，预计 {Delay} 毫秒。未提交，继续普通循环。",
                        why, row.RowId, enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage,
                        history.Sources(now), history.Sources(now, 900), history.RecentLoss(now), delay);
                }
                return true;
            }
        }
        if (!history.LikelyGone(now, delay, enemy.ShieldPercentage, out var sources)) return false;
        if (Preferences.Current.PvpOffenseDiagnostics && now >= nextLateTargetLog)
        {
            nextLateTargetLog = now + 2500;
            log.Information("[进攻判断] 暂缓收割候选 {Action}，目标可能先倒地，体力 {Hp}/{Max}，盾 {Shield}%，近 1.5 秒其他伤害来源 {Sources}（最多计 4），预计 {Delay} 毫秒命中。未提交。",
                row.RowId, enemy.CurrentHp, enemy.MaxHp, enemy.ShieldPercentage, sources, delay);
        }
        return true;
    }

    private bool RecheckFailed(uint action, uint code, long now)
    {
        if (Preferences.Current.PvpOffenseDiagnostics && now >= nextRecheckLog)
        {
            nextRecheckLog = now + 2000;
            var why = code switch
            {
                562 => "视线被挡", 563 => "目标无效", 565 => "方向或范围变化", 566 => "超出射程",
                _ => "本地目标检查未通过"
            };
            log.Information("[进攻判断] 自动技能 {Action} 提交前复核，{Why}，本地分类 {Code}，未发出请求。", action, why, code);
        }
        return false;
    }

    // Only changes the execution preference. A normal attack on the same
    // target remains eligible even when this particular finish looks late.
    private bool CanExecuteAtImpact(IBattleChara enemy, long now, uint action, double effectiveHp, int allies,
        ReadOnlySpan<uint> self, uint zone)
    {
        var mageHit = (PvpGuardRelief.IsStar(action) || action == PvpBlackMagePolicy.Xenoglossy) && AutomaticOffense;
        var damage = mageHit && objects.LocalPlayer is { } mage
            ? PvpExecution.BlackMageHit(action, Health(mage), self, zone)
            : PvpExecution.Estimate(action, self, zone);
        if (!(effectiveHp > 0 && effectiveHp <= damage)) return false;
        if (!Preferences.Current.PvpImpactPrediction ||
            !finisherHistory.TryGetValue(enemy.GameObjectId, out var policy)) return true;
        // The frame may predate a target re-read made later in this same pass.
        var auto = AutomaticOffense;
        if (auto) now = Environment.TickCount64;
        if (now - policy.LastSample is < 0 or > 500) return true;
        var delay = impactTiming.Typical(action);
        if (auto)
        {
            if (delay <= 0)
                delay = PvpOffensePolicy.Delay(action, 0, data.GetExcelSheet<Skill>().GetRowOrDefault(action)?.Cast100ms * 100 ?? 0);
            if ((delay >= 950 || action == 41429) && policy.Arrival != null && UseArrival &&
                data.GetExcelSheet<Skill>().GetRowOrDefault(action) is { } row &&
                ArrivalRisk(enemy, row, now)) return false;
            if (policy.LikelyGone(now, delay, enemy.ShieldPercentage, out _)) return false;
            if (Preferences.Current.PvpSmartFinisher && delay >= 950 &&
                (ShortImpactRisk(enemy, now, delay, policy) != PvpFinisherPolicy.Risk.Clear ||
                 policy.RecoveryRisk(now, delay, enemy.CurrentMp, effectiveHp, damage))) return false;
        }
        return delay <= 0 || policy.CanLand(now, enemy.ShieldPercentage, effectiveHp, allies,
            damage, delay);
    }
}
