using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Dalamud.Plugin;

namespace LocalToolkit.WinMan;

// These adapters use the providers' own change notifications and asynchronous writers.
// A preset backup is scoped to the rule, never a copy of the player's full configuration.
internal sealed class CombatFeatureAccess(IDalamudPluginInterface pi)
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const string Bmr = "BossModReborn", Wrath = "WrathCombo";
    private const string Healing = "RetargetHealingActionsToStack";
    private sealed record Slot(bool Enabled, HashSet<int>? Presets, Action<bool, int[]> Write);

    private static string? Node(string option) => option switch
    {
        "AutoAutos" or "PreventMovingWhileCasting" or "CancelCastOnDeadTarget" => "actions.tweaks",
        "AlignDashToCamera" => "actions.shared",
        "AutoPeloton" => "actions.outofcombat",
        _ => null,
    };

    private static bool Supported(string plugin, string option, string? version) => plugin switch
    {
        Bmr => (version is "7.5.8.39" or "7.5.8.40") && Node(option) != null,
        Wrath => version == "1.0.4.29" && (option == Healing || Group(option) != null),
        _ => false,
    };

    private sealed class PresetGroup((int Parent, int Preset)[] pairs, bool tank)
    {
        // DRK interrupts require both the job and its cooldown group. The all-tank
        // interrupt conflicts with PLD's Shield Bash redirection (11073).
        internal readonly HashSet<int> Scope = pairs.SelectMany(p => new[] { p.Parent, p.Preset })
            .Concat(tank ? [5010, 5013, 5014, 5050, 5051, 5052, 11073] : Array.Empty<int>()).ToHashSet();

        internal int[] Active(HashSet<int> on)
        {
            var ids = pairs.Where(p => on.Contains(p.Parent) && on.Contains(p.Preset)).Select(p => p.Preset).ToList();
            if (tank && on.Contains(5010) && on.Contains(5013) && on.Contains(5014)) ids.Add(5014);
            if (tank && on.Contains(5050) && on.Contains(5051) && on.Contains(5052)) ids.Add(5052);
            return ids.ToArray();
        }

        internal bool Conflict(HashSet<int> on) => tank && on.Contains(100000) && on.Contains(11073);

        internal int[]? Changes(string? original, out HashSet<int> before)
        {
            before = [];
            if (original is not { Length: > 0 and <= 512 }) return null;
            foreach (var text in original.Split(','))
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                    !Scope.Contains(id) || !before.Add(id)) return null;
            if (Encode(before) != original || Conflict(before)) return null;
            var changes = Active(before);
            return changes.Length > 0 ? changes : null;
        }
    }

    private static readonly PresetGroup Lucid = new(OverlapSnapshot.Lucid, false);
    private static readonly PresetGroup Tank = new(OverlapSnapshot.TankInterrupt, true);
    private static readonly PresetGroup Interrupt = new([.. OverlapSnapshot.TankInterrupt, .. OverlapSnapshot.OtherInterrupt], true);
    private static PresetGroup? Group(string option) => option switch
    {
        "Lucid" => Lucid, "TankInterrupt" => Tank, "Interrupt" => Interrupt, _ => null,
    };

    private static string Encode(HashSet<int> ids) => string.Join(',', ids.Order().Select(id => id.ToString(CultureInfo.InvariantCulture)));

    internal static bool ValidOriginal(string plugin, string option, string? original) =>
        plugin == Wrath && Group(option) is { } group ? group.Changes(original, out _) != null : original == null;

    // A partially restored aggregate is neither a completed restore nor a clean disable.
    private static bool? Compare(PresetGroup group, HashSet<int> current, string? original)
    {
        var changes = group.Changes(original, out var before);
        if (changes == null) return null;
        if (current.SetEquals(before)) return true;
        before.ExceptWith(changes);
        return current.SetEquals(before) ? false : null;
    }

    private Slot? Inspect(string plugin, string option)
    {
        var p = pi.InstalledPlugins.SingleOrDefault(x => x.InternalName == plugin);
        if (p is not { IsLoaded: true, IsDev: false } || p.Manifest?.ScheduledForDeletion != false ||
            !Supported(plugin, option, p.Version.ToString())) return null;
        var assembly = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a =>
            !a.IsDynamic && a.FullName?.StartsWith(plugin + ",", StringComparison.Ordinal) == true && a.GetName().Name == plugin && a.GetName().Version == p.Version &&
            pi.GetPlugin(a) is { IsLoaded: true } active && ReferenceEquals(p.Manifest, active.Manifest));
        if (assembly == null || plugin == Bmr && !BossProvider.IsReborn39Or40(assembly)) return null;
        return plugin == Bmr ? Reborn(assembly, option) : Combo(assembly, option);
    }

    private static Slot? Reborn(Assembly assembly, string option)
    {
        var root = assembly.GetType("BossMod.Service", true)!.GetField("Config", Static)!.GetValue(null)!;
        var type = root.GetType();
        var setting = assembly.GetType("BossMod.ConfigSetting", true)!;
        if (type.GetField("_readOnly", Instance)!.GetValue(root) is not false ||
            type.GetField("_writer", Instance)!.GetValue(root) == null) return null;
        var find = type.GetMethod("TryFind", Instance, [typeof(string), setting.MakeByRefType()])!;
        var get = type.GetMethod("GetValue", Instance, [setting])!;
        var set = type.GetMethod("Set", Instance, [setting, typeof(object)])!;
        object? Find(string key)
        {
            object?[] args = [Node(option) + "." + key, null];
            if (find.Invoke(root, args) is not true || args[1] is not { } value) return null;
            var state = setting.GetProperty("State", Instance)!.GetValue(value)!;
            if (state.GetType().GetField("Newer", Instance)!.GetValue(state) != null ||
                type.GetMethod("OverrideOwner", Instance, [setting])!.Invoke(root, [value]) != null ||
                type.GetMethod("IsStored", Instance, [setting])!.Invoke(root, [value]) is not true) return null;
            return value;
        }
        if (option == "AutoPeloton" && (Find("Enabled") is not { } parent || get.Invoke(root, [parent]) is not true))
            return null;
        if (Find(option) is not { } target || get.Invoke(root, [target]) is not bool enabled) return null;
        return new(enabled, null, (desired, _) =>
        {
            if (set.Invoke(root, [target, desired]) is not true) throw new InvalidOperationException();
        });
    }

    private static Slot? Combo(Assembly assembly, string option)
    {
        var service = assembly.GetType("WrathCombo.Services.Service", true)!;
        var config = service.GetProperty("Configuration", Static)!.GetValue(null)!;
        var type = config.GetType();
        var plugin = assembly.GetType("WrathCombo.WrathCombo", true)!.GetField("P", Static)!.GetValue(null)!;
        var search = plugin.GetType().GetField("IPCSearch", Instance)!.GetValue(plugin)!;
        if (search == null || assembly.GetType("WrathCombo.Window.Tabs.Debug", true)!
            .GetField("DebugConfig", Static)!.GetValue(null) is not false) return null;
        var source = type.GetNestedType("ConfigChangeSource")!;
        var ipc = Enum.Parse(source, "IPC");
        if (option == Healing)
        {
            var field = type.GetField(Healing, Instance)!;
            var changed = type.GetMethod("TriggerUserConfigChanged", Instance)!;
            var kind = Enum.Parse(type.GetNestedType("ConfigChangeType")!, "Setting");
            var save = type.GetMethod("Save", Instance, Type.EmptyTypes)!.CreateDelegate<Action>(config);
            if (field.GetValue(config) is not bool enabled) return null;
            return new(enabled, null, (desired, _) =>
            {
                field.SetValue(config, desired);
                changed.Invoke(config, [kind, ipc, Healing, desired, !desired]);
                save();
            });
        }

        var group = Group(option)!;
        var leases = search.GetType().GetProperty("AllPresetsControlled", Instance)!;
        var presets = type.GetProperty("EnabledActions", Instance)!;
        HashSet<int> Current()
        {
            var leased = (IDictionary)leases.GetValue(search)!;
            if (leased.Keys.Cast<object>().Any(id => group.Scope.Contains((int)id)) ||
                !ReferenceEquals(config, service.GetProperty("Configuration", Static)!.GetValue(null)))
                throw new InvalidOperationException("预设已被接管或配置已切换。");
            return ((IEnumerable)presets.GetValue(config)!).Cast<object>()
                .Select(x => (int)x).Where(group.Scope.Contains).ToHashSet();
        }
        var on = Current();
        if (group.Conflict(on)) return null;
        var storage = assembly.GetType("WrathCombo.Core.PresetStorage", true)!;
        Type[] signature = [typeof(int), typeof(Nullable<>).MakeGenericType(source)];
        var enable = storage.GetMethod("EnablePreset", Static, signature)!;
        var disable = storage.GetMethod("DisablePreset", Static, signature)!;
        bool Write(int id, bool desired) => (desired ? enable : disable).Invoke(null, [id, ipc]) is true;
        return new(group.Active(on).Length > 0, on, (desired, changes) => ApplyPresets(on, changes, desired, Current, Write));
    }

    private static void ApplyPresets(HashSet<int> on, int[] changes, bool desired,
        Func<HashSet<int>> current, Func<int, bool, bool> write)
    {
        var expected = new HashSet<int>(on);
        var attempted = new Stack<int>();
        try
        {
            foreach (var id in changes)
            {
                if (!expected.SetEquals(current())) throw new InvalidOperationException();
                if (desired) expected.Add(id); else expected.Remove(id);
                attempted.Push(id);
                if (!write(id, desired)) throw new InvalidOperationException();
            }
            if (!expected.SetEquals(current())) throw new InvalidOperationException();
        }
        catch
        {
            // A notification may fail before or after the provider mutates the set.
            // Never let its automatic parent/conflict handling overwrite a newer edit.
            foreach (var id in attempted)
            {
                var now = current();
                if (now.Contains(id) == desired && (!expected.SetEquals(now) || !write(id, !desired))) break;
                if (desired) expected.Remove(id); else expected.Add(id);
            }
            throw;
        }
    }

    internal bool? Read(string plugin, string option)
    {
        try { return Inspect(plugin, option)?.Enabled; }
        catch (Exception) { return null; }
    }

    internal bool CanChange(string plugin, string option) => Read(plugin, option) != null;
    internal string? Profile(string plugin, string option) => null;

    internal string? Capture(string plugin, string option)
    {
        try { return Inspect(plugin, option) is { Enabled: true, Presets: { } ids } ? Encode(ids) : null; }
        catch (Exception) { return null; }
    }

    internal bool Matches(string plugin, string option, bool desired, string? original)
    {
        try
        {
            var slot = Inspect(plugin, option);
            return slot != null && slot.Enabled == desired && (slot.Presets == null ? original == null :
                Compare(Group(option)!, slot.Presets, original) == desired);
        }
        catch (Exception) { return false; }
    }

    internal void Set(string plugin, string option, bool desired, string? original)
    {
        var slot = Inspect(plugin, option);
        if (slot == null || slot.Enabled == desired || !ValidOriginal(plugin, option, original))
            throw new InvalidOperationException("插件配置已变化，请重新检查。");
        if (slot.Presets != null)
        {
            var group = Group(option)!;
            if (Compare(group, slot.Presets, original) != !desired)
                throw new InvalidOperationException("职业预设已变化，保留备份。");
            slot.Write(desired, group.Changes(original, out _)!);
        }
        else
        {
            try { slot.Write(desired, []); }
            catch
            {
                if (Read(plugin, option) == desired) slot.Write(!desired, []);
                throw;
            }
        }
        if (!Matches(plugin, option, desired, original)) throw new InvalidOperationException("插件未接受本次修改。");
    }

    internal static bool? ReadSaved(string directory, string plugin, string option, string version, string? original)
    {
        if (!Path.IsPathFullyQualified(directory) || !Supported(plugin, option, version) ||
            !ValidOriginal(plugin, option, original)) return null;
        try
        {
            using var file = new FileStream(Path.Combine(directory, plugin + ".json"), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length is <= 0 or > 8 * 1024 * 1024) return null;
            using var doc = JsonDocument.Parse(file, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = doc.RootElement;
            if (file.Position != file.Length || root.ValueKind != JsonValueKind.Object) return null;
            if (plugin == Bmr)
            {
                var values = root.GetProperty("Nodes").GetProperty(Node(option)!).GetProperty("Values");
                if (option == "AutoPeloton" && !values.GetProperty("Enabled").GetBoolean()) return null;
                return values.GetProperty(option).GetBoolean();
            }
            if (option == Healing) return root.GetProperty(Healing).GetBoolean();
            var presets = root.GetProperty("EnabledActionsV6");
            if (presets.GetArrayLength() > 16384) return null;
            var group = Group(option)!;
            HashSet<int> current = [];
            foreach (var entry in presets.EnumerateArray())
            {
                if (!entry.TryGetInt32(out var id)) return null;
                if (group.Scope.Contains(id) && !current.Add(id)) return null;
            }
            return Compare(group, current, original);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or KeyNotFoundException or NotSupportedException) { return null; }
    }
}
