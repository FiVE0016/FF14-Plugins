namespace LocalToolkit;

// A bookmark outlives its history entry. Keep the note and favorite state
// independent so that removing either never removes the other.
public sealed record HousingBookmark
{
    public bool Favorite { get; init; }
    public string Note { get; init => field = value?.Trim() ?? ""; } = "";
    internal bool Empty => !Favorite && Note.Length == 0;
    internal static readonly HousingBookmark None = new();
}

public sealed class HousingAddressBook
{
    public Dictionary<string, HousingBookmark> Entries { get; init => field = value ?? []; } = [];

    internal HousingAddressBook Copy() => new() { Entries = new(Entries, StringComparer.Ordinal) };

    internal static void Store(Configuration config, ulong owner, HousingAddress address, HousingBookmark value)
    {
        if (owner == 0 || !address.Valid) return;
        var books = config.HousingBookmarks;
        var book = books.GetValueOrDefault(owner) ?? new();
        if (value.Empty)
        {
            book.Entries.Remove(address.HistoryKey);
            if (book.Entries.Count == 0) books.Remove(owner);
        }
        else
        {
            book.Entries[address.HistoryKey] = value;
            books[owner] = book;
        }
    }
}
