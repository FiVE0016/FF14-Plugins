using System.Text;

namespace LocalToolkit;

// Both plugins compile this file into their own assembly. Store text only. The
// caller keeps navigation callbacks in the lifetime of the window they belong to.
internal static class FeatureSearch
{
    internal readonly record struct Entry(string Title, string Path, string Keywords,
        string TitleInitials, string PathInitials, string KeywordInitials);

    internal static Entry Index(string title, string path, string keywords = "") =>
        new(title, path, keywords, Initials(title), Initials(path), Initials(keywords));

    private static string Initials(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= '\u3400' and <= '\u9fff') result.Append(PinyinOrder.Initial(c.ToString()));
            else if (char.IsAsciiLetterOrDigit(c)) result.Append(char.ToUpperInvariant(c));
            // Separate aliases so a prefix from one and suffix from another
            // cannot combine into a non-existent abbreviation.
            else if (result.Length != 0 && result[^1] != ' ') result.Append(' ');
        }
        return result.ToString();
    }

    // A negative result means at least one term is missing. Keep exact names
    // ahead of descriptive text and do not split/allocate per item per query.
    internal static int Score(Entry entry, string query)
    {
        var input = query.AsSpan().Trim();
        if (input.IsEmpty) return 0;
        var score = entry.Title.AsSpan().Equals(input, StringComparison.OrdinalIgnoreCase) ? 1000 : 0;
        while (!input.IsEmpty)
        {
            var i = 0;
            while (i < input.Length && !char.IsWhiteSpace(input[i])) ++i;
            var term = input[..i];
            var value = Math.Max(Rank(entry.Title, term, 150), Rank(entry.Keywords, term, 76));
            value = Math.Max(value, Rank(entry.Path, term, 50));
            if (value < 150 && term.Length >= 2 && char.IsAsciiLetterOrDigit(term[0]))
            {
                value = Math.Max(value, Rank(entry.TitleInitials, term, 105));
                value = Math.Max(value, Rank(entry.PathInitials, term, 28));
                value = Math.Max(value, Rank(entry.KeywordInitials, term, 14));
            }
            if (value < 0) return -1;
            score += value;
            input = input[i..].TrimStart();
        }
        return score;
    }

    private static int Rank(string text, ReadOnlySpan<char> term, int weight)
    {
        var pos = text.AsSpan().IndexOf(term, StringComparison.OrdinalIgnoreCase);
        return pos < 0 ? -1 : weight + (text.Length == term.Length ? 22 : pos == 0 ? 12 : 0);
    }
}
