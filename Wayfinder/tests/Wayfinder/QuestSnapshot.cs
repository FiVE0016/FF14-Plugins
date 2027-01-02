namespace Wayfinder;

// Seed one published snapshot in the offline assembly so policy changes can
// exercise the real catalogue caches without touching native game memory.
internal sealed unsafe partial class QuestCatalog
{
    internal static QuestCatalog FromSnapshot(Dictionary<uint, Entry> source, QuestSeries chapters,
        params CatalogQuest[] rows)
    {
        var book = new QuestCatalog { Rows = rows, Ready = true, series = chapters };
        foreach (var item in rows)
        {
            book.entries.Add(item.Id, source[item.Id]);
            if (item.Completed) book.publishedDone.Add(item.Id);
            if (item.Accepted) book.publishedActive.Add(item.Id, 1);
        }
        return book;
    }
}
