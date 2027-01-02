using System.Collections;
using System.Text.Json;
using System.Reflection;
using System.Runtime.Loader;
using Dalamud.Plugin;

namespace LocalToolkit.WinMan;

// A single saved profile plus AutoDuty's synthetic Bare profile. Loop options
// have separate Pre and Between switches, even when the UI presents one feature.
internal sealed class DutyFeatureAccess(IDalamudPluginInterface pi)
{
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly Version Supported = new(0, 0, 0, 409);
    private sealed record Toggle(object Target, Func<bool> Read, Action<bool> Write, string Settings);
    private sealed record Feature(string Identity, Toggle? Pre, Toggle? Between, Action Save)
    {
        internal string Bits() => (Pre?.Read() is true ? "1" : "0") + (Between?.Read() is true ? "1" : "0");
        internal bool Current(Feature other) => Identity == other.Identity &&
            ReferenceEquals(Pre?.Target, other.Pre?.Target) && ReferenceEquals(Between?.Target, other.Between?.Target);
    }

    private static object? Property(object obj, string name) => obj.GetType().GetProperty(name, Instance)?.GetValue(obj);
    private static object? Field(object obj, string name) => obj.GetType().GetField(name, Instance)?.GetValue(obj);
    private static object? Shared(Type type, string name) => type.GetProperty(name, Static)?.GetValue(null);

    private static Toggle? Access(object obj, string name, string settings)
    {
        var flag = obj.GetType().GetProperty(name, Instance);
        return flag is { GetMethod.IsPublic: true, SetMethod.IsPublic: true } && flag.PropertyType == typeof(bool)
            ? new(obj, flag.GetMethod.CreateDelegate<Func<bool>>(obj), flag.SetMethod.CreateDelegate<Action<bool>>(obj), settings)
            : null;
    }

    private static Feature? Locate(object root, string key, Type? actionType, Action save)
    {
        if (Property(root, "ActiveProfileGuid") is not Guid id || id == Guid.Empty || id == Guid.AllBitsSet ||
            Property(root, "ConfigGuids") is not IEnumerable<Guid> ids ||
            !ids.Where(g => g != Guid.AllBitsSet).SequenceEqual([id]) ||
            Property(root, "ActiveProfile") is not { } active || Field(active, "guid") is not Guid guid || guid != id ||
            Field(root, "profileData") is not IEnumerable stored ||
            !stored.Cast<object>().SequenceEqual([active], ReferenceEqualityComparer.Instance) ||
            Field(active, "Config") is not { } config) return null;
        if (key == "LootTreasure")
            return Property(config, "DutyConfig") is { } duty && Access(duty, key, "") is { } slot
                ? new($"LootTreasure.{id:N}", null, slot, save) : null;
        if (key is not ("Repair" or "AutoEquip") || actionType == null || Property(config, "Loop") is not { } loop) return null;

        bool TryPhase(string phase, out Toggle? toggle)
        {
            toggle = null;
            if (Property(loop, phase) is not { } group || Property(group, "Actions") is not IEnumerable actions)
                return false;
            var matching = actions.Cast<object>().Where(a => a.GetType() == actionType).Take(2).ToArray();
            if (matching.Length == 0) return true;
            if (phase == "Termination" || matching.Length != 1 || Property(group, "Enabled") is not bool activePhase)
                return false;
            if (!activePhase) return true; // Preserve disabled groups, including their nested settings.
            var target = matching[0];
            if (Property(target, "Locked") is not false || Property(target, "EnabledOnlyWhenQueuing") is not bool queue)
                return false;
            string settings;
            if (key == "Repair")
            {
                if (Property(target, "AutoRepairPct") is not uint pct || pct > 99 ||
                    Property(target, "AutoRepairSelf") is not bool self) return false;
                settings = FormattableString.Invariant($"{pct}.{self}.{queue}");
            }
            else
            {
                if (Property(target, "RecommendedGearSource") is not Enum source || !Enum.IsDefined(source.GetType(), source) ||
                    Property(target, "GearsetterOldToInventory") is not bool inventory) return false;
                settings = $"{source:D}.{inventory}.{queue}";
            }
            toggle = Access(target, "Enabled", settings);
            return toggle != null;
        }

        if (!TryPhase("Pre", out var pre) || !TryPhase("Between", out var between) || !TryPhase("Termination", out _) ||
            pre == null && between == null || ReferenceEquals(pre?.Target, between?.Target)) return null;
        // Keep existing Between repair backups valid. The legacy backup path below
        // requires the Pre switch to have remained off and can only restore Between.
        var identity = key == "Repair" && between != null ? $"Between.{id:N}.{between.Settings}" :
            $"{key}.{id:N}.{pre?.Settings ?? "-"}.{between?.Settings ?? "-"}";
        return new(identity, pre, between, save);
    }

    private Feature? Bind(string key)
    {
        if (key is not ("Repair" or "AutoEquip" or "LootTreasure")) return null;
        try
        {
            var exposed = pi.InstalledPlugins.SingleOrDefault(p => p.InternalName == "AutoDuty");
            if (exposed is not { IsLoaded: true, IsDev: false } || exposed.Version != Supported ||
                exposed.Manifest?.ScheduledForDeletion != false) return null;
            var assembly = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a => !a.IsDynamic && a.FullName?.StartsWith("AutoDuty" + ",", StringComparison.Ordinal) == true &&
                a.GetName().Name == "AutoDuty" && a.GetName().Version == Supported &&
                pi.GetPlugin(a) is { IsLoaded: true } live && ReferenceEquals(live.Manifest, exposed.Manifest));
            if (assembly == null) return null;
            var host = assembly.GetType("AutoDuty.AutoDuty", true)!;
            var main = assembly.GetType("AutoDuty.Configurations.ConfigurationMain", true)!;
            var overrides = assembly.GetType("AutoDuty.Helpers.ConfigOverrideHelper", true)!;
            var actionType = key == "LootTreasure" ? null :
                assembly.GetType($"AutoDuty.Configurations.{key}LoopActionConfig", true)!;
            // Unlike GetCurrentProfile, ActiveProfile never selects another profile as a side effect.
            if (Shared(host, "Plugin") is not { } plugin || Property(plugin, "Stage")?.ToString() != "Stopped" ||
                Shared(overrides, "HasOverrides") is not false || Shared(main, "Instance") is not { } root ||
                new DutyActivity(assembly, pi, (_, _) => { }).Read(default) != DutyActivity.State.Idle) return null;
            var commons = AssemblyLoadContext.GetLoadContext(assembly)?.Assemblies.SingleOrDefault(a => a.GetName().Name == "ECommons");
            if (commons?.GetType("ECommons.Configuration.EzConfig") is not { } ez ||
                !ReferenceEquals(Shared(ez, "Config"), root)) return null;
            var save = main.GetMethod("Save", Static, Type.EmptyTypes);
            return save?.ReturnType == typeof(void) ? Locate(root, key, actionType, save.CreateDelegate<Action>()) : null;
        }
        catch (Exception) { return null; }
    }

    internal string? Identity() => Identity("Repair");
    internal string? Identity(string option) => Bind(option)?.Identity;
    internal string? Backup(string option) => option is "Repair" or "AutoEquip" ? Bind(option)?.Bits() : null;
    internal bool? Read(string plugin, string key)
    {
        try { return plugin == "AutoDuty" && Bind(key) is { } item ? item.Bits() != "00" : null; }
        catch (Exception) { return null; }
    }
    internal bool CanChange(string plugin, string key) => plugin == "AutoDuty" && Bind(key) != null;

    internal void Set(string plugin, string key, bool enabled, string expectedIdentity) =>
        Set(plugin, key, enabled, expectedIdentity, null);

    internal void Set(string plugin, string key, bool enabled, string expectedIdentity, string? backup)
    {
        if (plugin != "AutoDuty") throw new InvalidOperationException("不支持的跑本设置。");
        Change(() => Bind(key), enabled, expectedIdentity, backup);
    }

    private static string? Original(string identity, string? backup) =>
        backup is "01" or "10" or "11" && !identity.StartsWith("LootTreasure.", StringComparison.Ordinal) ? backup :
        backup == null && (identity.StartsWith("Between.", StringComparison.Ordinal) ||
            identity.StartsWith("LootTreasure.", StringComparison.Ordinal)) ? "01" : null;

    private static void Change(Func<Feature?> bind, bool enabled, string expectedIdentity, string? backup)
    {
        if (bind() is not { } item || item.Identity != expectedIdentity ||
            Original(item.Identity, backup) is not { } original || original[0] == '1' && item.Pre == null ||
            original[1] == '1' && item.Between == null)
            throw new InvalidOperationException("请停止跑本，核对原配置和备份。");
        var before = item.Bits();
        var desired = enabled ? original : "00";
        if (before != (enabled ? "00" : original))
            throw new InvalidOperationException("跑本配置已变化，请重新检查。");
        bool Current() => bind() is { } live && item.Current(live);
        void Write(string bits)
        {
            if (item.Pre is { } pre && pre.Read() != (bits[0] == '1')) pre.Write(bits[0] == '1');
            if (item.Between is { } between && between.Read() != (bits[1] == '1')) between.Write(bits[1] == '1');
        }
        try
        {
            Write(desired);
            item.Save();
            if (!Current() || item.Bits() != desired)
                throw new InvalidOperationException("未能核实跑本设置。");
        }
        catch
        {
            if (Current() && item.Bits() != before)
            {
                Write(before);
                item.Save();
            }
            throw;
        }
    }

    // Reading the aggregate OR would discard the backup after a partial restore.
    // Verify the exact original phase mask, including switches that were off.
    internal static bool? ReadSaved(string directory, string key, string? profile, string? backup)
    {
        if (profile == null || Original(profile, backup) is not { } original ||
            key is not ("Repair" or "AutoEquip" or "LootTreasure")) return null;
        try
        {
            using var stream = new FileStream(Path.Combine(directory, "AutoDuty", "AutoDutyConfigV2.json"),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length is <= 0 or > 8 * 1024 * 1024) return null;
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var profiles = doc.RootElement.GetProperty("profileData");
            if (profiles.GetArrayLength() != 1 || !profiles[0].GetProperty("guid").TryGetGuid(out var guid) ||
                profile.Split('.') is not [var label, var id, ..] || id != guid.ToString("N") ||
                label != key && !(key == "Repair" && label == "Between")) return null;
            var config = profiles[0].GetProperty("Config");
            if (key == "LootTreasure") return config.GetProperty("DutyConfig").GetProperty(key).GetBoolean();
            string Phase(string stage)
            {
                var group = config.GetProperty("Loop").GetProperty(stage);
                if (!group.GetProperty("Enabled").GetBoolean()) return "0";
                var expected = $"AutoDuty.Configurations.{key}LoopActionConfig";
                var match = group.GetProperty("Actions").EnumerateArray()
                    .Where(a => a.GetProperty("$type").GetString()!.Split(',')[0] == expected).SingleOrDefault();
                return match.ValueKind == JsonValueKind.Object && match.GetProperty("Enabled").GetBoolean() ? "1" : "0";
            }
            var bits = Phase("Pre") + Phase("Between");
            return bits == original ? true : bits == "00" ? false : null;
        }
        catch (Exception) { return null; }
    }
}
