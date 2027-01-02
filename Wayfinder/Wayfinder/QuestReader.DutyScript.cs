using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Wayfinder;

// OpenContent candidates come from the live event. The localized CustomTalk
// sheet supplies dialogue, menu headings and separate in-scene questions.
internal sealed class DutyScript
{
    private readonly HashSet<string> dialogue = new(StringComparer.Ordinal);
    private readonly HashSet<string> empty = new(StringComparer.Ordinal);
    private readonly HashSet<string> headings = new(StringComparer.Ordinal);
    private readonly List<(string Question, string[] Answers)> groups = [];

    internal static string Path(CustomTalk script) => $"custom/{(script.RowId & 0xffff) / 100:000}/{script.Name}";

    internal static DutyScript Read(CustomTalk script, IEnumerable<RawRow> lines, string player)
    {
        var result = new DutyScript();
        if (script.RowId >> 16 != 11 || script.Name.IsEmpty) return result;
        var prefix = $"TEXT_{script.Name.ToString().ToUpperInvariant()}_";
        string question = "";
        List<string> answers = [];
        uint next = 0;
        void Finish()
        {
            if (question.Length != 0 && answers.Count is > 0 and <= 16 && answers.All(Safe) &&
                answers.Distinct(StringComparer.Ordinal).Count() == answers.Count)
                result.groups.Add((question, answers.ToArray()));
            question = "";
            answers.Clear();
        }

        foreach (var line in lines)
        {
            // Q5 occurs twice in 721793. Conversely 721747 uses A1 and A2
            // for one question. Only consecutive rows form an answer group.
            var key = line.ReadStringColumn(0).ToString();
            if (line.RowId != next || !key.StartsWith(prefix, StringComparison.Ordinal))
            {
                question = "";
                answers.Clear();
            }
            next = line.RowId + 1;
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var suffix = key[prefix.Length..];
            var body = QuestInteraction.ScriptBody(line.ReadStringColumn(1).AsSpan(), player);
            var parts = suffix.Split('_');
            bool numbered = parts.Length == 3 && uint.TryParse(parts[1], out _) && uint.TryParse(parts[2], out _);
            bool option = numbered && parts[0].Length >= 2 && uint.TryParse(parts[0].AsSpan(1), out _);
            if (option && parts[0][0] == 'A')
            {
                if (question.Length != 0) answers.Add(body);
                continue;
            }
            Finish();
            if (body.Length is 0 or > 2048 || body.Contains("未使用") || body.Contains("削除予定")) continue;
            if (option && parts[0][0] == 'Q')
            {
                result.headings.Add(body);
                if (QuestAnswers.StoryPrompt(body) && Safe(body)) question = body;
                continue;
            }
            if (parts[0] == "SYSTEM" || !numbered && suffix is not
                ("MINSTREL_GREETING_000" or "MINSTREL_NOSELECT_000" or "MINSTREL_NOCONTENT_000" or
                 "WEAPONSGIENGINEER_COMP" or "NOSELECT_000")) continue;
            result.dialogue.Add(body);
            // These CN rows are reached on the no-content paths. A normal
            // farewell or a cancelled menu is not evidence of an empty list.
            if ((script.RowId, suffix) is
                (721793, "WANDERINGMINSTREL_000_003") or
                (721519 or 721549 or 721624, "MINSTREL_NOCONTENT_000") or
                (721552, "WEAPONSGIENGINEER_000_000") or
                (721686, "OSMON_000_002") or
                (721565, "OMEGATERMINAL_000_100"))
                result.empty.Add(body);
        }
        Finish();
        return result;
    }

    private static bool Safe(string text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 256 &&
        !QuestAnswers.Sensitive(text) && !QuestAnswers.Operation(text) && !text.Any(char.IsDigit) &&
        text is not ("对话" or "交谈" or "阅读报告" or "解锁" or "开放");

    internal bool Contains(string body) => dialogue.Contains(body);
    internal bool NoContent(string body) => empty.Contains(body);
    internal bool Heading(string title) => headings.Contains(title);

    internal int Reply(string question, string[] labels, uint disabled, int preference)
    {
        if (disabled != 0 || labels.Length is < 1 or > 16 || preference is < 0 or > 2 ||
            preference == 0 && labels.Length != 1) return -1;
        int result = -1;
        foreach (var group in groups)
        {
            if (question != group.Question || !labels.AsSpan().SequenceEqual(group.Answers)) continue;
            if (result >= 0) return -1;
            result = preference == 2 ? labels.Length - 1 : 0;
        }
        return result;
    }
}
