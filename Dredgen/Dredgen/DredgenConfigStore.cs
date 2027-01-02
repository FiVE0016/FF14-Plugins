using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;

namespace LocalToolkit;

internal static class DredgenConfigStore
{
    internal static Configuration Load(ConfigStorage storage, IDalamudPluginInterface pi, IPluginLog log)
    {
        // Never replace an existing, unreadable DREDGEN profile with AG's older values.
        if (storage.Load() is { } current) return current;

        var source = Path.Combine(pi.ConfigFile.DirectoryName!, "LocalToolkit.json");
        var migrate = File.Exists(source);
        var initial = migrate ? ImportLegacy(File.ReadAllText(source)) : new Configuration();
        storage.Save(initial);
        if (migrate) log.Information("已从 AETHER GHOST 复制 PvP 设置，今后由 DREDGEN 单独保存。");
        return initial;
    }

    internal static Configuration ImportLegacy(string json)
    {
        var fields = new JObject();
        foreach (var field in ConfigStorage.Parse(json).Properties())
        {
            if (field.Name.StartsWith("Pvp", StringComparison.Ordinal) ||
                field.Name is "WrathPvpMonkFix" or "PauseBossTargetInPvp" or "UiTransparency" or "FavoriteTools")
                fields.Add(field.Name, field.Value);
        }
        // Old configs may contain assembly-qualified $type on nested radar colors and ranges.
        return ConfigStorage.FromObject(fields);
    }
}
