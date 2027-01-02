using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using FocusDefense = LocalToolkit.PvpFocusDefense;
using static LocalToolkit.PvpAbilityPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly FocusDefense.Window focusWindow = new();
    private FocusDefense.Sample focusSample;
    private FocusDefense.Plan focusPlan;
    private long focusAt, lastHealConfirm, nextFocusTrace, nextBudgetTrace;
    private bool focusCanGuard, focusCanHeal;

    private void ResetFocusDefense()
    {
        focusWindow.Reset();
        focusSample = default;
        focusPlan = default;
        focusAt = lastHealConfirm = nextFocusTrace = nextBudgetTrace = 0;
        focusCanGuard = focusCanHeal = false;
    }

    private bool FocusCurrent(long now) => focusAt != 0 && now == focusAt && AutomaticOffense;

    private bool FocusEscape(long now) => FocusCurrent(now) && focusPlan.Retreat;

    private bool FocusAvoidEngage => focusPlan.Retreat && AutomaticOffense && Preferences.Current.PvpFocusDefense &&
        focusAt != 0 && Environment.TickCount64 - focusAt is >= 0 and <= 180;

    // Require the actual Kuzushi source, not just a nearby unrelated Samurai.
    // Keep the user's existing landing, displacement and manual-target checks.
    private bool LiveKuzushi(IPlayerCharacter player, bool checkLanding, Vector3 landing = default)
    {
        foreach (var s in player.StatusList)
        {
            if (s.StatusId != 3202 || s.RemainingTime <= 0) continue;
            foreach (ref readonly var foe in Awareness.Contacts)
            {
                if (!foe.Enemy || foe.Job != 34 || foe.Id != s.SourceId ||
                    foe.DistanceSquared > 23 * 23 || foe.Hp <= 0) continue;
                if (!checkLanding) return true;
                var delta = landing - player.Position;
                var x = delta.X - foe.X;
                var z = delta.Z - foe.Z;
                if (x * x + z * z <= foe.DistanceSquared) return true;
            }
        }
        return false;
    }

    private FocusDefense.Sample ReadFocusSample(IPlayerCharacter player, long now, bool checkMark)
    {
        var fresh = Awareness.Active && player.EntityId == tacticalSelf && tacticalZone == client.TerritoryType &&
            now - Awareness.SampleTime is >= 0 and <= 300;
        var synced = limitDamage.Owner == player.EntityId && limitZone == client.TerritoryType &&
            limitJob == player.ClassJob.RowId && limitMax == player.MaxHp && now - lastLimitSample is >= 0 and <= 220;
        if (synced && (player.CurrentHp != limitHp || player.ShieldPercentage != limitShield))
            SyncLimitHealth(now, player.CurrentHp, player.MaxHp, player.ShieldPercentage);
        return new(player.CurrentHp, player.MaxHp, player.CurrentMp, player.ShieldPercentage,
            synced ? limitDamage.Pending(now) : 0, synced ? focusWindow.Loss : 0, synced ? focusWindow.SpanMs : 0,
            fresh ? Awareness.Attackers : 0, fresh ? Awareness.Targeting : 0, fresh,
            fresh && !Awareness.Danger && Awareness.NearestEnemySquared > 8 * 8,
            fresh && checkMark && LiveKuzushi(player, false),
            lastHealConfirm != 0 && now - lastHealConfirm is >= 0 and <= 1750);
    }

    private void AssessFocusDefense(IPlayerCharacter player, long now, ReadOnlySpan<uint> self)
    {
        var cfg = Preferences.Current;
        focusAt = 0;
        focusCanGuard = focusCanHeal = false;
        focusPlan = default;
        var budget = cfg.PvpSmartRecovery && cfg.PvpRecoveryBudget && AllSkills;
        if (!AutomaticOffense || !client.IsPvPExcludingDen || !cfg.PvpFocusDefense && !budget ||
            PvpMitigation.IsInvulnerable(self) || PvpGuardPolicy.Guarded(self)) return;
        focusAt = now;
        focusSample = ReadFocusSample(player, now, self.Contains(3202u));
        focusPlan = FocusDefense.Decide(focusSample, cfg.PvpFocusDefense, budget);
        if (cfg.PvpFocusDefense && (focusPlan.Marked || focusPlan.Critical))
            TraceFocus(now, focusPlan.Marked ? "崩破来源在附近，优先检查安全撤离。斩铁剑穿防。" : "危急，复核防御与自愈。");
    }

    private bool RiskyDrink(IPlayerCharacter player, long now)
    {
        var cfg = Preferences.Current;
        if (!AutomaticOffense || !(cfg.PvpFocusDefense || cfg.PvpSmartRecovery && cfg.PvpRecoveryBudget && AllSkills))
            return false;
        var sample = ReadFocusSample(player, now, true);
        if (!FocusDefense.Decide(sample, true, false).StopDrink) return false;
        if (cfg.PvpOffenseDiagnostics && now >= nextBudgetTrace)
        {
            nextBudgetTrace = now + 2500;
            log.Information("[反集火] 暂缓新圣灵药读条。近距离锁定 {Locks}，实际命中来源 {Hits}，近期掉血 {Loss}，待同步伤害 {Pending}，崩破威胁 {Marked}。",
                sample.Aimed, sample.Attackers, sample.Loss, sample.Pending, sample.Marked);
        }
        return true;
    }

    // Called after the ordinary survival pass and defensive dash. Yield a
    // fraction of one animation lock, never a whole GCD or an assumed MP tick.
    private bool HoldForFocus(ActionManager* manager, IPlayerCharacter player, long now)
    {
        if (!FocusCurrent(now) || !focusPlan.Critical || !Preferences.Current.PvpFocusDefense ||
            ActionManager.MemberFunctionPointers.GetRecastGroupDetail == null) return false;
        if (!(focusCanGuard && stats.GuardReadyAt <= now + 210 && FocusDue(manager, Guard, now) ||
              focusCanHeal && player.CurrentMp >= 2000 && player.CurrentHp < player.MaxHp &&
              FocusDue(manager, Recuperate, now))) return false;
        state = "集火危急，短暂等候自救技能转好。";
        TraceFocus(now, state);
        return true;
    }

    private bool FocusDue(ActionManager* manager, uint action, long now)
    {
        if (nextSupplement.GetValueOrDefault(action) > now + 210 ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(action) is not { CooldownGroup: > 0 and <= 87 } row) return false;
        var recast = manager->GetRecastGroupDetail(row.CooldownGroup - 1);
        return recast != null && recast->IsActive &&
            FocusDefense.Wait(focusPlan.Critical, true, recast->Total - recast->Elapsed);
    }

    private void TraceFocus(long now, string reason, bool budget = false)
    {
        ref var next = ref (budget ? ref nextBudgetTrace : ref nextFocusTrace);
        if (now < next || !Preferences.Current.PvpOffenseDiagnostics) return;
        next = now + 1400;
        log.Information("[反集火] {Reason} 体力 {Hp}/{Max}，盾 {Shield}%，魔力 {Mp}，锁定 {Locks}，来袭 {Hits}，{Span} 毫秒净掉血 {Loss}，待同步 {Pending}，短期预计有效体力 {Left}。仅为决策，技能确认和实际血量另计。",
            reason, focusSample.Hp, focusSample.Max, focusSample.Shield, focusSample.Mp, focusSample.Aimed,
            focusSample.Attackers, focusSample.SpanMs, focusSample.Loss, focusSample.Pending, focusPlan.Forecast);
    }
}
