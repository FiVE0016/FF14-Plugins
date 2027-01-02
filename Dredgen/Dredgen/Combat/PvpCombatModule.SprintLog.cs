using static LocalToolkit.PvpAbilityPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private enum SprintBlock { Mount, Manual, Guard, Cast, Queue, Lock, Pause, Reply, Status, Cooldown, Obstructed, Attack, Unavailable }
    private sealed class SprintReport
    {
        internal readonly int[] Waits = new int[Enum.GetValues<SprintBlock>().Length];
        internal int Checks, Travel, Retreat, Gap, Accepted, Requests, Confirmed, Rejected, Rechecks;
        internal int Measured;
        internal long TotalMs, MaxMs, NextLog, NextException;
        internal uint LastStatus;
    }

    private SprintReport sprintReport = new();
    private bool SprintLogging => statsOwner != 0 && statsZone != PvpTargetPolicy.Den &&
        Preferences.Current.PvpAutoSprint && Preferences.Current.PvpSprintDiagnostics;

    private bool SprintWait(SprintBlock reason, uint code = 0)
    {
        if (RotationEnabled && (sprintMoving || reason == SprintBlock.Mount) && SprintLogging)
        {
            ++sprintReport.Checks;
            ++sprintReport.Waits[(int)reason];
            if (code != 0) sprintReport.LastStatus = code;
        }
        return false;
    }

    private void SprintAttempt(long now, bool accepted, bool numbered)
    {
        if (!SprintLogging) return;
        var r = sprintReport;
        if (sprintChoice == SprintChoice.Retreat) ++r.Retreat;
        else if (sprintChoice == SprintChoice.Gap) ++r.Gap;
        else ++r.Travel;
        if (accepted) ++r.Accepted;
        if (accepted && numbered) ++r.Requests;
        if (r.Travel + r.Gap + r.Retreat == 1 || (!accepted || !numbered) && now >= r.NextException)
        {
            var reason = sprintChoice == SprintChoice.Retreat ? "撤离" : sprintChoice == SprintChoice.Gap ? "战斗空档" : "赶路";
            log.Information("[冲刺] {Reason}提交，本地受理 {Accepted}，观察到新请求 {Request}，游戏确认另计。",
                reason, accepted, accepted && numbered);
            if (!accepted || !numbered) r.NextException = now + 5000;
        }
    }

    private void SprintReply(PvpMatchStats.Reply reply)
    {
        // This runs only after the per-match ledger has matched our request.
        var retry = stats.SprintRetryAt;
        if (retry.HasValue && nextSupplement.TryGetValue(Sprint, out var until))
            nextSupplement[Sprint] = Math.Min(until, retry.Value);
        if (!SprintLogging) return;
        var r = sprintReport;
        if (reply.Error != 0)
        {
            ++r.Rejected;
            if (retry.HasValue) ++r.Rechecks;
            if (reply.At >= r.NextException)
            {
                r.NextException = reply.At + 5000;
                log.Information("[冲刺] 游戏拒绝 {Code}，提前复查 {Retry}。下次仍需通过冷却、队列和状态检查。",
                    reply.Error, retry.HasValue);
            }
            return;
        }
        ++r.Confirmed;
        if (stats.SprintLatency is not { } ms) return;
        ++r.Measured;
        r.TotalMs += ms;
        r.MaxMs = Math.Max(ms, r.MaxMs);
        if (r.Measured == 1)
            log.Information("[冲刺] 首次游戏确认，距自动提交 {Ms} 毫秒。", ms);
    }

    private void ReportSprint(long now, bool final)
    {
        if (!SprintLogging) return;
        var r = sprintReport;
        if (!final)
        {
            if (r.NextLog == 0) r.NextLog = now + 30000;
            if (now < r.NextLog) return;
            r.NextLog = now + 30000;
        }
        var count = r.Travel + r.Retreat + r.Gap;
        if (r.Checks + count == 0) return;
        int W(SprintBlock reason) => r.Waits[(int)reason];
        var timing = r.Measured == 0 ? "无样本" : $"平均 {r.TotalMs / r.Measured}，最长 {r.MaxMs} 毫秒";
        log.Information("[冲刺] {Stage} {Summary}", final ? "结算" : "本场累计",
            $"提交 {count}（撤离 {r.Retreat}、空档 {r.Gap}、赶路 {r.Travel}），本地受理 {r.Accepted}，新请求 {r.Requests}，" +
            $"游戏确认 {r.Confirmed}（{timing}），游戏拒绝 {r.Rejected}，允许提前复查 {r.Rechecks}。" +
            $"等待检查次数　骑乘 {W(SprintBlock.Mount)}、手动 {W(SprintBlock.Manual)}、防御 {W(SprintBlock.Guard)}、" +
            $"读条 {W(SprintBlock.Cast)}、队列 {W(SprintBlock.Queue)}、动作锁或选地 {W(SprintBlock.Lock)}、" +
            $"其他暂停 {W(SprintBlock.Pause)}、等回执 {W(SprintBlock.Reply)}、已有加速或受限 {W(SprintBlock.Status)}、" +
            $"公共冷却或冲刺间隔 {W(SprintBlock.Cooldown)}、遮挡 {W(SprintBlock.Obstructed)}、预留攻击 {W(SprintBlock.Attack)}、" +
            $"游戏暂不可用 {W(SprintBlock.Unavailable)}（最近状态码 {r.LastStatus}）。");
    }
}
