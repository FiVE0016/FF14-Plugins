using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Dalamud.Plugin;

namespace LocalToolkit.WinMan;

// Resolve the current provider on each framework-thread request. Do not hold a
// plugin instance, config or delegate across a reload or a character switch.
internal sealed class NavigationFeatureAccess(IDalamudPluginInterface pi)
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Travel = "MappingTheRealm.Navigation.Settings.WorldTravelConfig";

    private static bool Supports(string plugin, string key, Version? version) => plugin switch
    {
        "Navex" => version is { Major: 1, Minor: 0, Build: 4 or 6 or 7 or 8, Revision: 0 } &&
            key is "EnableDTR" or "ShowWaypoints",
        "vnavmesh" => version == new Version(0, 9, 5, 0) && key is "EnableDTR" or "ShowWaypoints",
        "MappingTheRealm" => version is { Major: 2, Minor: 0, Build: 0, Revision: 0 or 5 or 6 } && key == "UseSprint",
        _ => false,
    };

    private static object? Instance(IExposedPlugin exposed)
    {
        var api = typeof(IDalamudPluginInterface).Assembly;
        if (exposed.GetType() != api.GetType("Dalamud.Plugin.ExposedPlugin")) return null;
        var local = api.GetType("Dalamud.Plugin.Internal.Types.LocalPlugin", true)!;
        var record = exposed.GetType().GetFields(Private).Single(f => f.FieldType == local).GetValue(exposed);
        return record?.GetType() == local ? local.GetField("instance", Private)?.GetValue(record) : null;
    }

    private sealed record Switch(Func<bool> Read, Action<bool>? Set, string? Identity = null);

    // Use a digest in the journal, never a character ID or a local pathname.
    private static string TravelProfile(ulong id) =>
        "MTR." + Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(id)));

    private static Switch? BindTravel(Type type, Type settings, bool writable)
    {
        const BindingFlags state = BindingFlags.Static | BindingFlags.NonPublic;
        if (type.GetProperty("Settings") is not { } current || current.GetValue(null) is not { } model ||
            !settings.IsInstanceOfType(model) || settings.GetField("UseSprint") is not
                { IsStatic: false, IsInitOnly: false } field || field.FieldType != typeof(bool)) return null;
        // Never mutate a global default, a temporary fallback or a profile that failed to load.
        var owner = type.GetField("_contentId", state);
        var unreadable = type.GetField("_unreadable", state);
        var directory = type.GetField("_directory", state);
        var saver = type.GetMethod("NotifyModified", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
        if (!writable || owner?.GetValue(null) is not ulong id || id == 0 || unreadable?.GetValue(null) is not false ||
            directory?.GetValue(null) is not DirectoryInfo folder || folder.Name != "Navigation" ||
            folder.Parent?.Name != "MappingTheRealm" || saver?.ReturnType != typeof(void) ||
            ReferenceEquals(type.GetField("_defaults", state)?.GetValue(null), model))
            return new(() => (bool)field.GetValue(model)!, null);

        var notify = saver.CreateDelegate<Action>();
        void Save()
        {
            if (!Equals(id, owner.GetValue(null)) || !ReferenceEquals(model, current.GetValue(null)) ||
                !ReferenceEquals(folder, directory.GetValue(null)) || unreadable.GetValue(null) is not false)
                throw new InvalidOperationException("MTR 角色配置已变化。");
            notify();
        }
        return BindSetting(model, "UseSprint", Save) is { } slot ? slot with { Identity = TravelProfile(id) } : null;
    }

    // NotifyModified may consume an I/O error. The background verifier therefore
    // reads the matching character file, never the plugin-wide default value.
    internal static bool? ReadSaved(string directory, string? profile)
    {
        if (profile == null || !profile.StartsWith("MTR.", StringComparison.Ordinal)) return null;
        try
        {
            var folder = Path.Combine(directory, "MappingTheRealm", "Navigation");
            var files = Directory.EnumerateFiles(folder, "world-travel-????????????????.json");
            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (name.Length != 29 || !ulong.TryParse(name.AsSpan(13), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var id) || id == 0 || TravelProfile(id) != profile)
                    continue;
                using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (input.Length is <= 0 or > 8 * 1024 * 1024) return null;
                using var data = JsonDocument.Parse(input, new JsonDocumentOptions { AllowDuplicateProperties = false });
                return data.RootElement.GetProperty("UseSprint").GetBoolean();
            }
        }
        catch (Exception) { }
        return null;
    }

    private Switch? Bind(string plugin, string key)
    {
        try
        {
            var exposed = pi.InstalledPlugins.SingleOrDefault(p => p.InternalName == plugin);
            if (exposed is not { IsLoaded: true, IsDev: false } || !Supports(plugin, key, exposed.Version) ||
                exposed.Manifest?.ScheduledForDeletion != false || Instance(exposed) is not { } instance) return null;
            var type = instance.GetType();
            var assembly = type.Assembly;
            var identity = assembly.GetName();
            if (identity.Name != plugin || identity.Version != exposed.Version ||
                pi.GetPlugin(assembly) is not { IsLoaded: true } live ||
                !ReferenceEquals(exposed.Manifest, live.Manifest)) return null;

            if (plugin == "MappingTheRealm")
            {
                if (type.FullName != "MappingTheRealm.Navigation.Plugin") return null;
                return BindTravel(assembly.GetType(Travel, true)!,
                    assembly.GetType("MappingTheRealm.Navigation.Settings.WorldTravelSettings", true)!,
                    exposed.Version.Revision is 5 or 6);
            }

            if (type.FullName != plugin + ".Plugin" ||
                type.GetField("serviceProvider", Private)?.GetValue(instance) is not IServiceProvider provider) return null;
            var navex = plugin == "Navex";
            var storeType = assembly.GetType(navex ? "Navex.Hosting.PluginConfigStore" : "vnavmesh.Internal.PluginConfig", true)!;
            var store = provider.GetService(storeType);
            if (store?.GetType() != storeType) return null;
            var config = navex ? storeType.GetProperty("Current")?.GetValue(store) : store;
            if (config == null || (navex && config.GetType() != assembly.GetType("Navex.Hosting.PluginConfig"))) return null;
            var save = storeType.GetMethod("Save", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
            if (save?.ReturnType != typeof(void)) return null;
            return BindSetting(config, key, save.CreateDelegate<Action>(store));
        }
        catch (Exception) { return null; }
    }

    private static Switch? BindSetting(object config, string key, Action save)
    {
        if (key is not ("EnableDTR" or "ShowWaypoints" or "UseSprint")) return null;
        var type = config.GetType();
        Func<bool> read;
        Action<bool> write;
        if (type.GetProperty(key) is { GetMethod.IsPublic: true, SetMethod.IsPublic: true } property &&
            property.PropertyType == typeof(bool) && !property.GetMethod.IsStatic && !property.SetMethod.IsStatic)
        {
            read = property.GetMethod.CreateDelegate<Func<bool>>(config);
            write = property.SetMethod.CreateDelegate<Action<bool>>(config);
        }
        else if (type.GetField(key) is { IsStatic: false, IsInitOnly: false } field && field.FieldType == typeof(bool))
        {
            read = () => (bool)field.GetValue(config)!;
            write = value => field.SetValue(config, value);
        }
        else return null;

        return new(read, desired =>
        {
            var before = read();
            if (before == desired) return;
            try
            {
                write(desired);
                save();
                if (read() != desired) throw new InvalidOperationException("寻路插件未接受本次修改。");
            }
            catch
            {
                // Save may have persisted the new value before notifying listeners.
                if (read() == desired) write(before);
                save();
                throw;
            }
        });
    }

    internal bool? Read(string plugin, string key)
    {
        try { return Bind(plugin, key)?.Read(); }
        catch (Exception) { return null; }
    }

    internal bool CanChange(string plugin, string key) => Bind(plugin, key)?.Set != null;

    internal string? Identity(string plugin, string key) => Bind(plugin, key)?.Identity;

    internal void Set(string plugin, string key, bool enabled) => Set(plugin, key, enabled, null);

    internal void Set(string plugin, string key, bool enabled, string? expectedIdentity)
    {
        if (Bind(plugin, key) is not { Set: { } update } slot || slot.Identity != expectedIdentity)
            throw new InvalidOperationException("寻路插件或角色配置已变化，请重新检查。");
        update(enabled);
        if (Read(plugin, key) != enabled || Identity(plugin, key) != expectedIdentity) throw new InvalidOperationException("未能核实寻路插件设置，请在原插件检查。");
    }
}
