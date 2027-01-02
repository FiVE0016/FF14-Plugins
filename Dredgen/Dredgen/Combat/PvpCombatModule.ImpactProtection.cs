using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Skill = Lumina.Excel.Sheets.Action;
using Reason = LocalToolkit.PvpImpactProtection.Reason;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long nextTimedProtectionLog, nextTimedLimitLog;

    // Restrict this extra check to offensive plans. Never participate in a
    // manual key, one-button preview, rescue, automatic retreat or ground aim.
    private bool ForecastProtection(uint id) =>
        Preferences.Current.PvpProtectionForecast && AutomaticOffense &&
        PvpImpactProtection.Attack(id, PvpTargetPolicy.BasicAttack(CurrentJob)) &&
        !PvpDisplacementCatalog.Get(id).IsMovement;

    private static float RemainingEffect(IBattleChara actor, uint id)
    {
        var longest = 0f;
        foreach (var s in actor.StatusList)
            if (s.StatusId == id && float.IsFinite(s.RemainingTime) && s.RemainingTime > longest)
                longest = s.RemainingTime;
        return longest;
    }

    private bool HoldProtected(IPlayerCharacter player, IBattleChara enemy, uint action,
        ReadOnlySpan<uint> target, ReadOnlySpan<uint> self, long now, bool final)
    {
        if (enemy is not IPlayerCharacter) return false;
        var hasSage = target.Contains(3119u);
        var why = PvpImpactProtection.Current(target, self.Contains(3120u));
        if (!hasSage && why == Reason.None) return false;
        var shield = hasSage ? RemainingEffect(enemy, 3119) : 0;
        var pain = hasSage ? RemainingEffect(player, 3120) : 0;
        var delay = 0;
        if (why == Reason.None && Preferences.Current.PvpImpactPrediction &&
            data.GetExcelSheet<Skill>().GetRowOrDefault(action) is { } row)
        {
            delay = PvpImpactProtection.Delay(action, impactTiming.Typical(action), row.Cast100ms * 100);
            why = PvpImpactProtection.Forecast(pain, shield, delay);
        }
        if (why == Reason.None) return false;
        ref var next = ref (action == PvpMachinistPolicy.Spite ? ref nextTimedLimitLog : ref nextTimedProtectionLog);
        if (Preferences.Current.PvpOffenseDiagnostics && now >= next)
        {
            next = now + 1800;
            var reason = why switch
            {
                Reason.PainExpires => "痛苦将先于命中结束",
                Reason.Sage => "中庸之道生效，本人无痛苦",
                _ => "无敌、锁血、卫护或滞空"
            };
            log.Information("[进攻判断] [保护到期] {Stage} 暂缓技能 {Action}，{Reason}，痛苦剩 {Pain:F3} 秒，保护剩 {Shield:F3} 秒，预计 {Delay} 毫秒（0 表示仅查当前），未提交。",
                final ? "提交前" : "选敌", action, reason, pain, shield, delay);
        }
        return true;
    }
}
