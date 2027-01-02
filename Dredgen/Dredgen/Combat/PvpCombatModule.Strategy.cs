namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    internal string TacticalStatus => Awareness is { Active: true } a
        ? $"25 米内敌方 {a.Enemies} 人、友方 {a.Allies} 人　30 米内锁定你 {a.Targeting} 人　近 1.2 秒命中你 {a.Attackers} 人"
            + (stats?.Execution.Attempts > 0 ? "　" + stats.ExecutionText : "")
        : "正式 PvP 对局或有效决斗中可查看战术地图威胁提示。自动选敌需开启循环。";

    private bool ShouldAvoidEngage => Preferences.Current.PvpRetreat &&
        (Awareness.Active && Awareness.Retreat || FocusAvoidEngage);

    private bool HasBurstTarget(Field f, bool opening)
    {
        if (!Awareness.Active || ShouldAvoidEngage || f.AttackTarget == null) return false;
        var cfg = Preferences.Current;
        var prefer = f.SelectedEnemy != null && DirectedEdge(f.Player, f.SelectedEnemy) <= 25 &&
            (!cfg.PvpAvoidGuarded || !HasActiveGuard(f.SelectedEnemy));
        foreach (var target in Awareness.Contacts)
        {
            if (!target.Enemy || prefer && target.Id != (uint)f.Visible ||
                target.X * target.X + target.Z * target.Z > 25 * 25) continue;
            if (opening && (target.Focus < 2 || target.Hp > 50)) continue;
            if (PvpTacticalPolicy.Opportunity(Awareness.Exposed(target.Id),
                    cfg.PvpFocusFire ? target.Focus : 0, target.Hp, target.Guarding)) return true;
        }
        return false;
    }
}
