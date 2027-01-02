using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Wayfinder.OfflineTests;

internal static partial class Program
{
    private static void DutyScriptTests(Lumina.GameData game)
    {
        var custom = game.Excel.GetSheet<CustomTalk>();
        ExcelSheet<RawRow> Lines(uint id) => game.Excel.GetSheet<RawRow>(null, DutyScript.Path(custom.GetRow(id)));
        DutyScript Read(uint id, string player = "") => DutyScript.Read(custom.GetRow(id), Lines(id), player);
        static string Body(ExcelSheet<RawRow> rows, uint id) =>
            QuestInteraction.ScriptBody(rows.GetRow(id).ReadStringColumn(1).AsSpan(), "");

        Check(DutyScript.Path(custom.GetRow(721793)) == "custom/008/CtsOpn70WanderingMinstrel_00897" &&
              DutyScript.Path(custom.GetRow(721519)) == "custom/006/CtsOpn50WanderingMinstrel_00623",
            "按国服 CustomTalk 低位事件号定位副本解锁文本");
        var poet = Read(721793);
        var rows = Lines(721793);
        var hello = Body(rows, 1);
        var farewell = Body(rows, 4);
        var empty = Body(rows, 5);
        Check(poet.Contains(hello) && !poet.NoContent(hello) && !poet.Contains(hello[..^1]) &&
            poet.Contains(farewell) && !poet.NoContent(farewell) && poet.Contains(empty) && poet.NoContent(empty) &&
            !poet.NoContent(empty[..^1]), "图莱尤拉诗人问候、离开及无候选分支逐句区分");
        Check(poet.Heading("要讲述哪个故事？") && poet.Heading("如何作答？") && !poet.Heading("") &&
            !poet.Heading(hello) && !poet.Contains("放弃") && !poet.Contains(Body(rows, 33)) &&
            !poet.Contains(Body(rows, 47)) && !poet.Contains(""), "正文、标题、答案与确认问题互不混用");
        foreach (var (q, count) in new (uint, int)[] { (32, 3), (55, 3), (67, 2), (164, 3) })
        {
            var title = Body(rows, q);
            var names = Enumerable.Range(1, count).Select(i => Body(rows, q + (uint)i)).ToArray();
            Check(poet.Reply(title, names, 0, 1) == 0 && poet.Reply(title, names, 0, 2) == count - 1 &&
                poet.Reply(title, names, 0, 0) < 0 && poet.Reply(title, names, 1, 2) < 0 &&
                poet.Reply(title, names[..^1], 0, 1) < 0 && poet.Reply(title, names.Reverse().ToArray(), 0, 1) < 0 &&
                poet.Reply("", names, 0, 1) < 0 && poet.Reply(title + " ", names, 0, 1) < 0,
                $"诗人剧情问答行 {q} 按连续题组原序匹配，不猜残缺、禁用或错序选项");
        }
        Check(poet.Reply("要讲述哪个故事？", ["艳翼蛇鸟歼殛战", "放弃"], 0, 1) < 0 &&
            poet.Reply(Body(rows, 47), ["是", "否"], 0, 1) < 0 &&
            poet.Reply("如何作答？", [Body(rows, 33), Body(rows, 34), Body(rows, 167)], 0, 2) < 0,
            "副本候选、开放确认和同题号跨组答案不交给普通剧情回复");
        var duplicated = DutyScript.Read(custom.GetRow(721793), rows.Concat(rows), "");
        Check(duplicated.Reply(Body(rows, 32), [Body(rows, 33), Body(rows, 34), Body(rows, 35)], 0, 1) < 0,
            "同表重复的完整题组仍视为歧义");
        var interview = Read(721747, "旅行者");
        Check(interview.Contains("哟，旅行者，谢谢你来找我。") && !interview.Contains("哟，别人，谢谢你来找我。") &&
            !Read(721747).Contains("哟，，谢谢你来找我。"), "九号解决方案采访只接受当前角色名，不能省略替换标记");
        Check(interview.Reply("要说什么？", ["想象力？", "重构？"], 0, 2) == 1 &&
            interview.Reply("要做什么？", ["对话", "取消"], 0, 1) < 0 &&
            Read(721628).Reply("要做什么？", ["确认调查情况", "取消"], 0, 1) < 0 &&
            Read(721686).Reply("要说什么？", ["取消"], 0, 0) < 0,
            "连续不同答案编号可以匹配，服务及单个取消项不能自动选择");
        foreach (var (id, line) in new (uint, uint)[]
        {
            (721519, 5), (721549, 5), (721624, 5), (721552, 5), (721686, 4), (721565, 3)
        })
        {
            var local = Read(id);
            Check(local.NoContent(Body(Lines(id), line)) && !local.NoContent(Body(Lines(id), 1)),
                $"仅识别事件 {id} 的已核对无候选分支");
        }
        Check(!DutyScript.Read(custom.GetRow(721793), Lines(721624), "").Heading("要讲述哪个故事？"),
            "相同菜单文案不能跨事件借用另一位诗人的脚本");
    }
}
