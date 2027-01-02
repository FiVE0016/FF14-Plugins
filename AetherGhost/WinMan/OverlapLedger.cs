using System.Text.Json;

namespace LocalToolkit.WinMan;

// Each switch gets its own recovery record. It survives plugin unloads and never
// contains a copy of the other plugin's configuration, credentials or character data.
internal sealed record FeatureBackup(string Key, Guid Installation, string Version, bool Original, DateTime SavedUtc, string? Profile)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginalParts { get; init; }
}

internal sealed class OverlapLedger(string directory)
{
    // A feature can occur on either side of several rules. Keep a single
    // durable entry per actual switch, independent of its recommendation.
    internal static readonly string[] Modules = OverlapRules.All.SelectMany(r => new[] { r.Target, r.Keep })
        .Where(k => k.Contains('.')).Distinct(StringComparer.Ordinal).ToArray();
    internal static readonly string[] Plugins = OverlapRules.All.SelectMany(r => new[] { r.LeftId, r.RightId })
        .Distinct(StringComparer.Ordinal).Where(id => id != "LocalToolkit").ToArray();
    internal static readonly string[] Keys = [.. Modules, .. Plugins];

    private string FileFor(string key) => Keys.Contains(key, StringComparer.Ordinal)
        ? Path.Combine(directory, key + ".json") : throw new ArgumentException(nameof(key));

    internal FeatureBackup? Read(string key)
    {
        var path = FileFor(key);
        if (!File.Exists(path)) return null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length > 2048) throw new InvalidDataException();
            var backup = JsonSerializer.Deserialize(file, WindowRecordJson.Default.FeatureBackup);
            return backup is { Original: true } && backup.Key == key && backup.SavedUtc != default &&
                Version.TryParse(backup.Version, out _) ? backup : throw new InvalidDataException();
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal void Save(FeatureBackup backup)
    {
        var path = FileFor(backup.Key);
        if (!backup.Original || backup.SavedUtc == default || !Version.TryParse(backup.Version, out _))
            throw new InvalidDataException();
        Directory.CreateDirectory(directory);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, backup, WindowRecordJson.Default.FeatureBackup);
                file.Flush(true);
            }
            File.Move(temp, path, overwrite: false);
            if (Read(backup.Key) != backup) throw new InvalidDataException();
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void Complete(FeatureBackup backup, bool current, bool saved)
    {
        if (current != backup.Original || saved != backup.Original || Read(backup.Key) != backup)
            throw new InvalidOperationException();
        File.Delete(FileFor(backup.Key));
    }
}
