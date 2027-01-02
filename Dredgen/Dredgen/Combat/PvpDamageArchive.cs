using System.Text;

namespace LocalToolkit;

// One file per recording segment. A partial snapshot is useful after a crash.
// A slow write never blocks the framework thread or overtakes the final summary.
internal sealed class PvpDamageArchive(string directory, DateTimeOffset started, uint zone)
{
    private readonly string file = Path.Combine(directory,
        $"{started:yyyyMMdd-HHmmss-fff}-z{zone}-{Guid.NewGuid():N}.txt");
    private Task pending = Task.CompletedTask;
    internal string Name => Path.GetFileName(file);
    internal bool Busy => !pending.IsCompleted;

    internal Task Save(string text, Action<Exception> failure)
    {
        var previous = pending;
        var path = file;
        return pending = Task.Run(async () =>
        {
            var temp = path + ".tmp";
            try
            {
                await previous.ConfigureAwait(false);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(temp, text, new UTF8Encoding(false)).ConfigureAwait(false);
                File.Move(temp, path, true);
            }
            catch (Exception ex) { failure(ex); }
        });
    }
}
