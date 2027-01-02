using System.Globalization;
using System.Text.RegularExpressions;

namespace LocalToolkit;

internal static partial class BattleArchive
{
    // Positive list only. No catch-all for new events, identifiers, arbitrary
    // diagnostic strings, paths, coordinates or a recorded actor's display name.
    private static readonly HashSet<string> KnownEvents=new(StringComparer.Ordinal)
    {
        "PvP 对局","狼狱单挑","对局完成","单挑结束","离开战场","退出登录","插件卸载","现场",
        "本人伤害效果","职业变化","本人倒地","本人恢复行动","选敌候选","技能复核未通过","自愈判断","圣灵药判断","净化判断",
        "技能确认","后续效果","游戏拒绝","自动技能尝试","一键技能尝试","位移尝试","本场技能统计",
        "动作输入暂让","输入保护期结束","外部循环开启或状态不明，暂让出招","外部循环限制解除",
        "自动循环","自动骑乘","停止执行","等待出招","面板操作","战斗检查异常","手动标记",
        "出现撤退提示","撤退提示解除","外部技能","辅助位移","外部位移","圣灵药追击","结束圣灵药追击",
        "暂让追击移动","恢复追击检查","已确认地面追击路线","地面追击"
    };
    private static string Source(string? source)=>source switch
    {
        "Dredgen" or "DREDGEN"=>"DREDGEN", "Sparrow" or "SPARROW"=>"SPARROW",
        "Wayfinder" or "WAYFINDER"=>"WAYFINDER", "LocalToolkit"=>"AETHER GHOST",
        "TanLuZhe" or "Navex" or "vnavmesh" or "MTR"=>"其他插件",
        "玩家输入"=>"玩家输入", "混合输入"=>"混合输入", _=>"来源未明"
    };

    private static string EventSource(JournalRow row)
    {
        var source=Source(row.Source);
        if(row.Action=="已确认地面追击路线")
        {
            // Earlier recordings stored the actual active driver in Detail
            // and used the recorder as Source. Reject conflicting evidence.
            var driver=Source(row.Detail);
            return driver is "SPARROW" or "其他插件" && (source=="DREDGEN" || row.Source==row.Detail ||
                driver=="SPARROW" && source=="SPARROW")
                ? driver : "来源未明";
        }
        if(row.Action is "外部技能" or "外部位移" or "辅助位移" && source=="玩家输入")
            return "来源未明";
        return source;
    }
    private static readonly HashSet<string> Terms=new(StringComparer.Ordinal)
    {
        "变形时净化关闭","变形时魔力不足","变形时已有活性","变形时检查净化","净化暂不可用","圣灵药暂不可用",
        "移动或跳跃中","25 米内有敌方玩家","25 米内有敌对单位","等待安全站定","等待技能或接口就绪","等待读条完成",
        "一键","推荐","自动","未出招","倒地","骑乘","让出循环","接口暂停","动作暂让","读条","战斗","脱战",
        "防御中","咏唱中","收刀暂停","输入保护期","动作锁定","技能队列或场景限制","等待上次技能回执",
        "当前目标优先","圣灵药读条","极限技优先","预计可击倒","团队优先","集火","综合排序",
        "已转向","有遮挡风险","可能过晚","地面施放","本地未受理","本地受理","已提交","等待确认",
        "未见新序号","被集火","追击","撤退","接近","防御位移","视线通畅","视线受阻","已观察到提交","提交未确认",
        "开始出招","等待适用场景","停止出招","启动循环","停止循环","单次连招","已停用自动循环并释放追击",
        "前台移动输入","动作或队列占用","无法核实输入","路线中断或归属变化","当前追击目标或条件已失效",
        "危急保命","优先打断","射程内等待出手","保持站位","向喝药者位移","移动按键接管","其他操作接管",
        "无法确认输入状态","未找到有效通路","已抵达","接续下一段","SPARROW","等待骑乘",
        "本轮已让出","等待重新核实","提交前目标或技能状态已变化","最终技能检查","重新选敌",
        "位移未启用、间隔未到或手选目标已变化","战士战技回执延迟","等待公共冷却","忍术或连段状态已经变化",
        "祖灵变招已经变化","施法前复查移动状态或同技能退避","没有本人可展开的鼓舞或蛊毒",
        "白魔等候站定或重新检查变身目标","贤者技能已关闭","技能已变换","移动中等待瞬发或站定",
        "目标防御、无敌或暂无可用的交防窗口","自身回复效果未观测","自愈效果未观测"
    };
    private static readonly Regex Field=new(
        @"\A(?:(?:尝试|自动尝试|一键尝试|本地未受理|编号确认|游戏拒绝|倒地|返回码|命中|状态码|未确认) [0-9]{1,5}|"+
        @"(?:伤害效果|自身回复效果|总伤害) [0-9]{1,8}|(?:附近敌方|友方|被锁定|锁定|集火|覆盖|威胁) [0-9]{1,3}|"+
        @"(?:体力|魔力) [0-9]{1,6}/[0-9]{1,6}|移动 (?:是|否|未知)|敌友 [0-9]{1,3}/[0-9]{1,3}|盾 [0-9]{1,3}%|"+
        @"(?:距离|预计) -?[0-9]{1,3}[.,][0-9](?:/[0-9]{1,3})? 米|剩余 [0-9]{1,3}[.,][0-9] 秒|延迟 [0-9]{1,6} 毫秒)\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex SkillOrJob=new(@"\A(技能|源技能|职业) ([0-9]{1,5})\z");
    private static readonly Regex Effect=new(@"\A(承受|造成) ([0-9]{1,8})（([0-9]{1,4}) 次，末次技能 ([0-9]{1,5})）\z");
    private static readonly Regex JobChange=new(@"\A([0-9]{1,2}) → ([0-9]{1,2})\z");

    private static string Details(JournalRow row,Labels names,out bool omitted)
    {
        omitted=false;
        if(row.Action=="已确认地面追击路线")
        {
            omitted=EventSource(row)=="来源未明";
            return "";
        }
        if(row.Action=="自愈判断")
        {
            if(row.Detail is {Length:>0 and <=220} && ValidDecision(row.Detail)) return row.Detail;
            omitted=true;
            return "";
        }
        if(row.Action is "PvP 对局" or "狼狱单挑" or "手动标记" || string.IsNullOrEmpty(row.Detail)) return "";
        uint Number(Group group)=>uint.Parse(group.Value,CultureInfo.InvariantCulture);
        string Job(Group id)=>names.Jobs.GetValueOrDefault(Number(id),"未知职业");
        string Skill(Group id)=>names.Skills.GetValueOrDefault(Number(id),"未知技能");
        if(row.Detail.Length>220) { omitted=true;return ""; }
        if(row.Action=="职业变化" && JobChange.Match(row.Detail) is {Success:true} change)
            return $"{Job(change.Groups[1])} → {Job(change.Groups[2])}";
        var parts=new List<string>();
        if(row.Action=="本人伤害效果")
        {
            foreach(string part in row.Detail.Split("，造成 ",StringSplitOptions.None).Select((s,i)=>i==0?s:"造成 "+s))
            {
                var hit=Effect.Match(part);
                if(!hit.Success) {omitted=true;continue;}
                var g=hit.Groups;
                parts.Add($"{g[1].Value} {Number(g[2])}（{Number(g[3])} 次，末次技能 {Skill(g[4])}）");
            }
        }
        else foreach(string part in row.Detail.Split('，'))
        {
            if(Terms.Contains(part) || Field.IsMatch(part) ||
               part.StartsWith("自愈效果 ",StringComparison.Ordinal) && ObservedRecuperate(row)>0) parts.Add(part);
            else if(SkillOrJob.Match(part) is {Success:true} refName)
            {
                var g=refName.Groups;
                parts.Add(g[1].Value+" "+(g[1].Value=="职业"?Job(g[2]):Skill(g[2])));
            }
            else omitted=true;
        }
        return string.Join('，',parts);
    }
}
