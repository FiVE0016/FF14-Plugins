using System.Globalization;
using System.Text.RegularExpressions;

namespace LocalToolkit;

internal static partial class BattleArchive
{
    // Only closed vocabulary and numeric observations cross the recorder boundary.
    // Check the same vocabulary again on export: journal pages are local input.
    private static bool HealReason(string reason) => reason is
        "开关关闭" or "血量充足" or "魔力不足" or "等待净化" or "受控" or "优先防御" or "优先撤退" or
        "保留魔力" or "等待治疗" or "战士延后" or "等待复唱" or "技能不可用" or "动作锁" or "等待回执" or
        "节流" or "移动中" or "常规" or "提前" or "紧急" or "手动让出" or "自动循环关闭" or "等待可用" or
        "防御中" or "收刀暂停" or "咏唱中" or "技能队列" or "脱战休整" or "等待技能" or "暂不可用" or
        "外部接管" or "骑乘" or "接口暂停" or "输入保护" or "队列占用" or "未启用自动" or "临时目标" or
        "场景限制" or "角色状态" or "技能状态" or "切换保护" or "职能减伤" or "控制权" or "等待确认" or
        "技能替换" or "准备失败" or "施放失败" or "补充技能间隔" or "优先净化" or "优先自救" or
        "移动续行" or "其他";
    private static bool HealResult(string result) => result is "跳过" or "等待" or "尝试" or "已提交" or "被拒绝";

    internal static string MovingText(bool? moving) => moving switch { true => "是", false => "否", _ => "未知" };

    internal static string HealEffect(long amount) => amount is > 0 and <= 99999999
        ? FormattableString.Invariant($"自愈效果 {amount}") : "自愈效果未观测";

    private static readonly Regex ObservedHeal = new(
        @"\A技能 29711，返回码 0，命中 0，伤害效果 0，自愈效果 ([1-9][0-9]{0,7})\z", RegexOptions.CultureInvariant);

    // Validate the raw action and owner before the export replaces skill IDs with labels.
    private static int ObservedRecuperate(JournalRow row)
    {
        if (row.Action is not ("技能确认" or "后续效果") || Source(row.Source) != "DREDGEN" ||
            row.Detail is not { Length: > 0 and <= 220 }) return 0;
        var match = ObservedHeal.Match(row.Detail);
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
    }

    internal readonly record struct HealDecision(uint Hp, uint MaxHp, uint Mp, uint MaxMp,
        bool Enabled, int Threshold, bool Smart, bool Budget, bool? Moving,
        string Reason, uint? Status, float Remaining, string Result)
    {
        internal int Limit => Math.Clamp(Threshold, 10, 90);
        internal int Risk => Hp == 0 || MaxHp == 0 || Hp * 100UL > MaxHp * (ulong)Limit
            ? 0 : Hp * 100UL <= MaxHp * 50UL ? 2 : 1;
        internal string Detail()
        {
            static string Flag(bool value) => value ? "开" : "关";
            string status = Status switch
            {
                0 => "可用（0）",
                > 0 and <= 99999 => FormattableString.Invariant($"不可用（{Status}）"),
                _ => "未知"
            };
            string cooldown = Remaining is >= 0 and <= 600
                ? FormattableString.Invariant($"{(int)MathF.Ceiling(Remaining * 1000)} 毫秒") : "未知";
            var reason = HealReason(Reason) ? Reason : "其他";
            var result = HealResult(Result) ? Result : "未知";
            return string.Create(CultureInfo.InvariantCulture,
                $"体力 {Hp}/{MaxHp}，魔力 {Mp}/{MaxMp}，自动自愈 {Flag(Enabled)}，阈值 {Limit}%，智能恢复 {Flag(Smart)}，恢复预算 {Flag(Budget)}，移动 {MovingText(Moving)}，技能状态 {status}，复唱 {cooldown}，原因 {reason}，结果 {result}");
        }
    }

    private static readonly Regex DecisionFields = new(
        @"\A体力 [0-9]{1,6}/[0-9]{1,6}，魔力 [0-9]{1,6}/[0-9]{1,6}，自动自愈 [开关]，阈值 (?:[1-8][0-9]|90)%，"+
        @"智能恢复 [开关]，恢复预算 [开关]，移动 (?:是|否|未知)，技能状态 (?:未知|可用（0）|不可用（[1-9][0-9]{0,4}）)，"+
        @"复唱 (?:未知|[0-9]{1,6} 毫秒)，原因 ([^，]{1,12})，结果 ([^，]{1,8})\z",
        RegexOptions.CultureInvariant);

    private static bool ValidDecision(string text)
    {
        var match = DecisionFields.Match(text);
        return match.Success && HealReason(match.Groups[1].Value) && HealResult(match.Groups[2].Value);
    }

    // The periodic sample is independent of attempts. A newly low HP band and
    // the result of the same tick's submission must both survive the throttle.
    internal struct HealSampler
    {
        private HealDecision last;
        private long sampledAt, lowAfter, criticalAfter, attemptAfter, resultAfter;
        private bool started;

        internal bool Take(long now, in HealDecision current)
        {
            if (current.Result is "尝试" or "已提交" or "被拒绝")
            {
                ref long after = ref (current.Result == "尝试" ? ref attemptAfter : ref resultAfter);
                if (now < after) return false;
                after = now + 150;
                return true;
            }
            int risk = current.Risk;
            bool urgent = risk > last.Risk && now >= (risk == 2 ? criticalAfter : lowAfter);
            bool changed = risk != last.Risk || current.Enabled != last.Enabled || current.Limit != last.Limit ||
                current.Smart != last.Smart || current.Budget != last.Budget || current.Moving != last.Moving ||
                current.Reason != last.Reason || current.Result != last.Result || current.Status != last.Status ||
                (current.Mp < 2000) != (last.Mp < 2000) || (current.Remaining > 0) != (last.Remaining > 0);
            int period = risk > 0 ? (changed ? 250 : 1000) : (changed ? 1000 : 10000);
            if (started && !urgent && now - sampledAt < period) return false;
            started = true;
            last = current;
            sampledAt = now;
            if (risk == 2) criticalAfter = now + 500;
            if (risk != 0) lowAfter = now + 500;
            return true;
        }
    }
}
