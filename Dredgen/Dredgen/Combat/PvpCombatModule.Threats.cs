namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    internal PvpThreatView Threats { get; } = new();
    internal uint ThreatZone => tacticalSelf == 0 ? soundOnlyZone : tacticalZone;
    private const int ObserveCooldowns = 1, ObserveFocus = 2;
    private volatile int threatFeed;
    private readonly record struct ThreatReceipt(long At, uint Source, uint Target, uint Action, ulong Sequence, bool Unnamed);
    private readonly Queue<ThreatReceipt> threatQueue = new(TacticalCapacity);
    private long nextThreatLog, nextPriorityLog;
    private PvpThreatView.Readout lastThreat;
    private readonly record struct WeightChange(uint Action, ulong Target, uint Before, uint After,
        double BeforeHp, double AfterHp, int BeforeWeight, int AfterWeight);
    private WeightChange weightChange;

    private void PrepareThreats(long now, uint owner, uint job, PvpThreatView.Options settings, uint selected)
    {
        var feed = (settings.Cooldowns ? ObserveCooldowns : 0) | (settings.Focus ? ObserveFocus : 0);
        if (feed != threatFeed || threatFeed != 0 && !Threats.Fresh(now))
        {
            lock (tacticalQueue)
            {
                threatFeed = feed;
                threatQueue.Clear();
            }
        }
        if (settings.Enabled) Threats.Begin(now, owner, job, selected, settings);
        else if (Threats.HasFrame) Threats.Reset();
    }

    private void CompleteThreats(long now, PvpThreatView.Options settings, bool diagnostic,
        Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Action> sheet)
    {
        if (threatFeed != 0)
        {
            Span<ThreatReceipt> copy = stackalloc ThreatReceipt[TacticalCapacity];
            var n = 0;
            lock (tacticalQueue)
            {
                while (threatQueue.TryDequeue(out var item)) copy[n++] = item;
            }
            foreach (ref readonly var e in copy[..n])
            {
                // One recipient alone cannot distinguish a direct attack from a point-blank
                // or ground effect. For unnamed primaries insist on a single-target action.
                var main = e.Target != 0 && (!e.Unnamed || sheet.GetRowOrDefault(e.Action) is { } skill && FocusAction(skill));
                Threats.Effect(Math.Min(e.At, now), e.Source, e.Action, e.Sequence, main ? e.Target : 0);
            }
        }
        Threats.Complete();
        if (!diagnostic || now < nextThreatLog) return;
        var row = Threats.Summary;
        if (row.Id == 0 && Threats.ObservedBursts == 0 && Threats.LockCount == 0 && Threats.FocusCount == 0) return;
        var changed = row.Id != lastThreat.Id || row.Burst != lastThreat.Burst || Threats.FocusCount > 0;
        lastThreat = row;
        nextThreatLog = now + (changed ? 5000 : 12000);
        log.Information("[战场威胁] 区域 {Zone}，自动威胁权重 {Priority}，有冷却记录 {Tracked}，爆发 {Windows}，标记 {Marks}，有效锁定 {Locks}，集火目标 {Groups}，候选线 {Lines}。我方被集火 {Incoming} 人。摘要职业 {Job}，状态或读条 {Skill}，防御/净化/职业技能预计剩余 {Guard}/{Purify}/{Key} 秒（0 未知或到期）。集火按近期主目标正伤害效果去重，非实际扣血。",
            ThreatZone, settings.Priority, Threats.CooldownCount, Threats.ObservedBursts, Threats.Bursts.Length,
            Threats.LockCount, Threats.FocusCount, Threats.Links.Length, Threats.IncomingGroups, row.Job,
            row.Burst ?? "无", row.Guard, row.Purify, row.Key);
    }

    private void TraceThreatRequest(long at, uint action, uint sequence, uint target)
    {
        var score = Threats.Priority(target, at);
        if (score == 0) return;
        nextPriorityLog = at + 3000;
        var threat = Threats.Window(target);
        log.Information("[战场威胁] 自动请求 {Action} #{Sequence} 的目标处于 {Name}，威胁等级 {Rank}。仅记录目标状态，不代表由威胁加权转火或已经命中。",
            action, sequence, threat.Name, score);
    }
}
