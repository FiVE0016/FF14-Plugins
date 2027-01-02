using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using GameObjectId = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObjectId;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpLimitSafety limitSafety = new();
    private readonly PvpLimitSafety.DamageWindow limitDamage = new();
    private uint limitJob, limitZone, limitHp, limitMax;
    private int limitShield;
    private long lastLimitSample, nextLimitWarning;

    private void ResetLimitSafety()
    {
        if (limitJob == 0) return;
        limitDamage.Bind(0);
        limitSafety.Reset();
        ResetFocusDefense();
        limitJob = limitZone = limitHp = limitMax = 0;
        limitShield = 0;
        lastLimitSample = nextLimitWarning = 0;
    }

    // Keep this observation independent of the automatic Guard and healing
    // switches. No network callback reads client objects or configuration.
    private void SampleLimitSafety(IPlayerCharacter player, long now, bool active)
    {
        var job = player.ClassJob.RowId;
        var hp = player.CurrentHp;
        var max = player.MaxHp;
        var cfg = Preferences.Current;
        var blmHealth = job == PvpBlackMagePolicy.Job && cfg.PvpAllSkills &&
            (cfg.PvpBlackMageDrain || cfg.PvpBlackMageElements);
        var melee = job is 30 or 41 && cfg.PvpMeleeRetreat && cfg.PvpAutoDash ||
            job == PvpViperPolicy.Job && cfg.PvpAllSkills && cfg.PvpViperLimit;
        var tracked = cfg.PvpLimitSafety && job is 25 or 27 or 30 or 31 or 34 or 35;
        var preheal = cfg.PvpNinjaPreheal && cfg.PvpAutoRecuperate;
        var survival = cfg.PvpFocusDefense || cfg.PvpSmartRecovery && cfg.PvpRecoveryBudget && cfg.PvpAllSkills;
        if (!active || !RotationEnabled || pressed || previewing || !(tracked || blmHealth || melee || preheal || survival) ||
            completed || !client.IsPvPExcludingDen ||
            player.EntityId is 0 or 0xE0000000 || hp == 0 || max == 0 || hp > max)
        {
            ResetLimitSafety();
            return;
        }
        if (limitJob != job || limitZone != client.TerritoryType || limitDamage.Owner != player.EntityId ||
            limitMax != max || now - lastLimitSample is < 0 or > 550)
        {
            ResetLimitSafety();
            limitJob = job;
            limitZone = client.TerritoryType;
            limitMax = max;
            limitDamage.Bind(player.EntityId);
        }
        SyncLimitHealth(now, hp, max, player.ShieldPercentage);
    }

    private void SyncLimitHealth(long now, uint hp, uint max, int shield)
    {
        var loss = (long)limitHp - hp + (long)(limitShield - shield) * max / 100;
        if (loss > 0) limitDamage.Sync(now, loss);
        limitHp = hp;
        limitShield = shield;
        limitSafety.Sample(now, hp, max);
        focusWindow.Observe(now, hp, max);
        lastLimitSample = now;
    }

    private bool HoldOffensiveLimit(IPlayerCharacter player, uint id, long now, bool enemy = false)
    {
        if (!PvpLimitSafety.Offensive(id, enemy) || limitJob == 0 || limitJob != player.ClassJob.RowId ||
            !RotationEnabled || pressed || previewing || !Preferences.Current.PvpLimitSafety ||
            !client.IsPvPExcludingDen || limitDamage.Owner != player.EntityId || limitZone != client.TerritoryType)
            return false;

        var at = Environment.TickCount64;
        if (at - lastLimitSample is < 0 or > 300) return false;
        var fresh = Awareness.Active && at - Awareness.SampleTime is >= 0 and <= 300;
        var attackers = fresh ? Awareness.Attackers : 0;
        var aimed = fresh ? Awareness.Targeting : 0;
        var hp = player.CurrentHp;
        var max = player.MaxHp;
        var shield = player.ShieldPercentage;
        if (max != limitMax || hp == 0) return false;
        if (hp != limitHp || shield != limitShield) SyncLimitHealth(at, hp, max, shield);
        var pending = limitDamage.Pending(at);
        var observed = Preferences.Current.PvpImpactPrediction ? impactTiming.Safety(id) : 0;
        var delay = Math.Min(1800, PvpGuardImpact.EstimateMs(id, 0, observed));
        var reason = limitSafety.Assess(at, hp, max, shield, pending, delay, attackers, aimed,
            burst.Threatened, AutomaticOffense && Preferences.Current.PvpSmartFinisher &&
            Preferences.Current.PvpImpactPrediction);
        if (reason == PvpLimitSafety.Reason.Clear) return false;
        // Do not treat a protected player as exposed for the full horizon.
        // A positive pending effect may already predate that protection.
        if (pending == 0)
            foreach (var s in player.StatusList)
                if (s.StatusId is 1301 or 1302 or 3039 or 895 or 394 &&
                    s.RemainingTime * 1000 > delay) return false;
        if (Preferences.Current.PvpOffenseDiagnostics && now >= nextLimitWarning)
        {
            nextLimitWarning = now + 3000;
            var why = reason switch
            {
                PvpLimitSafety.Reason.Pending => "待同步伤害已达有效血量",
                PvpLimitSafety.Reason.Critical => "低血量仍在受压",
                PvpLimitSafety.Reason.Collapse => "遭多人集火且血量快速下降，可能无法撑到结算",
                _ => "近期掉血和集火提示可能提前倒地"
            };
            log.Information("[进攻判断] 暂缓自动极限技候选 {Action}，{Reason}。体力 {Hp}/{Max}，护盾 {Shield}%，近 1.6 秒净损失 {Loss}，待同步伤害效果 {Pending}，来袭 {Attackers}，锁定 {Aimed}，观察窗口 {Delay} 毫秒。未提交，继续检查其他技能。",
                id, why, hp, max, shield, limitSafety.Loss, pending, attackers, aimed, delay);
        }
        return true;
    }

    private void QueueLimitDamage(uint source, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        var generation = limitDamage.Generation;
        var owner = limitDamage.Owner;
        if (owner == 0 || source == owner || source is 0 or 0xE0000000 ||
            header == null || header->ActionType != 1 || header->GlobalSequence == 0 ||
            effects == null || targets == null) return;
        var count = Math.Min((int)header->NumTargets, 32);
        for (var i = 0; i < count; ++i)
        {
            if (targets[i].ObjectId != owner) continue;
            long damage = 0;
            foreach (var e in effects[i].Effects)
                if (e.Type is 3 or 5 or 6 && (e.Param4 & 0x80) == 0)
                    damage += e.Value + ((e.Param4 & 0x40) != 0 ? e.Param3 << 16 : 0);
            if (damage > 0)
                limitDamage.Observe(generation, owner, Environment.TickCount64, header->GlobalSequence, i, damage);
        }
    }

    private void SettleLimitDamage(uint target, uint global, int index) => limitDamage.Applied(target, global, index);
}
