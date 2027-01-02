namespace LocalToolkit;

// A small trusted index lives in the plugin. Only the chosen segment of the
// companion PCM file is read, on the existing audio worker, even for preview.
internal static partial class SoundPack
{
    internal const string FileName = "Destiny2.dpack";
    internal sealed record Entry(string Group, string Name, string Id, int Offset, int Size)
    {
        internal readonly string Label = $"{Group} · {Name}";
        internal readonly string Duration = $"{Size / 192000f:0.0} 秒";
    }

    private static class Index
    {
        internal static readonly Dictionary<string, Entry> ById = Entries.ToDictionary(x => x.Id, StringComparer.Ordinal);
    }

    internal static Entry? Find(string? id) => id is { Length: 64 } ? Index.ById.GetValueOrDefault(id) : null;
}
