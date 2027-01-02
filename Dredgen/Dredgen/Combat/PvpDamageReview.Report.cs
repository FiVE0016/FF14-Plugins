using System.Globalization;
using System.Text;

namespace LocalToolkit;

internal sealed partial class PvpDamageReview
{
    // Keep a counterexample for each exclusion, rather than logging every attack in a raid.
    private readonly Dictionary<string, (Hit Hit, Skill Skill, float? Edge)> examples = [];

    private void Example(string why, Hit hit, Skill skill, float? edge)
    {
        if (!examples.TryGetValue(why, out var prior) || edge.GetValueOrDefault(-1) > prior.Edge.GetValueOrDefault(-1))
            examples[why] = (hit, skill, edge);
    }

    internal string Report(DateTimeOffset started, long origin, uint zone, string phase, int lost,
        Func<uint, string> jobName)
    {
        string Stamp(long at) => started.AddMilliseconds(at - origin).ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
        string Key(Hit h) => $"{Stamp(h.At)}|{h.Global:X8}|{h.Index}|{h.Action}|{h.Damage}";
        var text = new StringBuilder(2048);
        text.AppendLine($"德瑞捷 · 伤害复核 v1 | 区域 {zone} | 记录开始 {Stamp(origin)} | {phase}");
        text.AppendLine($"疑似作弊玩家（待复核） {Marked} 人 | 独立线索 {Clues} 条 | 伤害回执目标 {hits} 条 | 纳入比对 {eligible} 条");
        text.AppendLine($"重复 {Duplicates} | 队列丢弃或截断 {lost} | 来源不可见 {unidentified} | 非玩家或不可见目标 {nonPlayers}");
        text.AppendLine("只统计本机看到的技能伤害回执，非实际扣血。网络延迟、保护转移、位置同步和中途加载均可能影响判断。");
        text.AppendLine("同一玩家同职业的同类异常至少 3 次、相邻计次间隔至少 3 秒才标记。单段大额仅留样。疑似不代表作弊成立。");
        text.AppendLine("距离按双方水平边距计算，瞬发看命中前至少 1.5 秒，读条再加标称读条时长。最短边距仍超过射程 8 米才记录超距。");
        text.AppendLine("回执过密只看两次不同序号的瞬发基础公共冷却技能相隔不足 450 毫秒，客户端接收间隔不等于施放间隔。");
        var rows = people.Values.Where(p => p.Reasons.Count > 0).OrderByDescending(p => p.Marked).ThenBy(p => p.Number).ToArray();
        foreach (var p in rows)
        {
            var reasons = string.Join("，", p.Reasons.Select(x => $"{x.Key} {x.Value.Count} 次"));
            text.AppendLine($"{(p.Marked ? "【疑似作弊·待复核】" : "【仅线索】")} P{p.Number:D2} {jobName(p.Job)}，纳入比对 {p.Valid} 条，{reasons}");
        }
        if (rows.Length != 0)
        {
            text.AppendLine();
            text.AppendLine("证据|状态|局内编号|本地接收时间|全局序号(十六进制)|目标序位|技能编号|回执伤害|详情（每类保留前 8 次）");
            foreach (var p in rows)
                foreach (var (reason, group) in p.Reasons)
                    foreach (var proof in group.Examples)
                    {
                        var h = proof.Hit;
                        var s = proof.Skill;
                        var r = proof.Range;
                        text.Append($"证据|{(p.Marked ? "疑似" : "线索")}|P{p.Number:D2}|{Key(h)}|{reason}，");
                        text.Append($"{jobName(p.Job)} → P{proof.Victim:D2} {jobName(proof.VictimJob)}，{s.Name}（{jobName(s.Job)}，{s.Method}，效果 {h.Effect}），");
                        text.Append($"射程 {s.Range} 米，近命中 {r.Edge:0.0} 米，最短 {r.Minimum:0.0} 米，");
                        text.Append($"采样 {r.Samples} 帧 / {r.Span} 毫秒，末帧距回执 {r.Age} 毫秒");
                        if (proof.Prior is { } prior)
                            text.Append($"，前次技能 {prior.Action}，序号 {prior.Global:X8}，伤害 {prior.Damage}，间隔 {h.At - prior.At} 毫秒");
                        text.AppendLine();
                    }
        }
        text.AppendLine();
        text.AppendLine("未用于标记的机制与数据缺口（每类仅留一个样本，距离为近命中边距）");
        foreach (var (why, count) in excluded.OrderByDescending(k => k.Value)) text.AppendLine($"{why} {count} 条");
        foreach (var (why, sample) in examples)
        {
            var edge = sample.Edge is { } e ? $"{e:0.0} 米" : "无可靠距离";
            text.AppendLine($"排除|{why}|{Key(sample.Hit)}|{sample.Skill.Name}，{sample.Skill.Method}，{edge}");
        }
        return text.ToString();
    }
}
