using System.Text.Json;
using Dalamud.Plugin;
using Settings = LocalToolkit.Configuration;

namespace LocalToolkit.WinMan;

internal sealed class OverlapAccess(IDalamudPluginInterface pi, ToolboxPreferences preferences)
{
    internal sealed record Provider(string Version, Guid Id, bool Loaded = true, bool Development = false);
    private readonly CombatFeatureAccess combat = new(pi);
    private readonly TextFeatureAccess text = new(pi);
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<string, bool, bool> control =
        pi.GetIpcSubscriber<string, bool, bool>("Dredgen.Control.v1");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<int> wayfinder = pi.GetIpcSubscriber<int>("Wayfinder.Options.v1");
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<string, bool, bool> setWayfinder =
        pi.GetIpcSubscriber<string, bool, bool>("Wayfinder.Option.v1");
    private readonly NavigationFeatureAccess navigation = new(pi);
    private readonly UtilityFeatureAccess utilities = new(pi);
    private readonly DutyFeatureAccess duty = new(pi);
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<int> radar = pi.GetIpcSubscriber<int>("Dredgen.State.v1");

    internal Dictionary<string, Provider> Providers()
    {
        var providers = new Dictionary<string, Provider>(StringComparer.Ordinal);
        foreach (var group in pi.InstalledPlugins.Where(p => p != null).GroupBy(p => p.InternalName))
        {
            if (group.Count() != 1 || group.Single() is not { } plugin ||
                plugin.Manifest is not { ScheduledForDeletion: false } manifest ||
                plugin.IsDev && group.Key is not ("Dredgen" or "Wayfinder") || plugin.Version == null ||
                group.Key != "BossMod" && !OverlapLedger.Plugins.Contains(group.Key)) continue;
            providers[group.Key] = new(plugin.Version.ToString(), manifest.WorkingPluginId, plugin.IsLoaded, plugin.IsDev);
        }
        // AG is a development plugin on this installation. Its validated preference fields are
        // independent of the installed file version and survive our own upgrades.
        providers["LocalToolkit"] = new("1.0", Guid.Empty);
        // Development builds may be absent from the installer list. The
        // versioned channel, not an unrelated installed copy, owns these options.
        if (!providers.ContainsKey("Dredgen") && DredgenBridge.Snapshot(radar) >= 0)
            providers["Dredgen"] = new("1.0", Guid.Empty, true, true);
        if (!providers.ContainsKey("Wayfinder") && DredgenBridge.Snapshot(wayfinder) >= 0)
            providers["Wayfinder"] = new("1.0", Guid.Empty, true, true);
        return providers;
    }

    internal static void ProjectSettings(Dictionary<string, bool> values, Settings settings)
    {
        values["LocalToolkit.SkipStartupScreens"] = settings.SkipStartupScreens;
        values["LocalToolkit.PveAutoAttack"] = settings.PveAutoAttack;
        values["LocalToolkit.AutoSprint"] = settings.AutoSprint;
        values["LocalToolkit.AutoBestGearset"] = settings.AutoBestGearset;
        values["LocalToolkit.AutoTankStanceOnDutyEntry"] = settings.AutoTankStanceOnDutyEntry;
        values["LocalToolkit.PreventIdleLogout"] = settings.PreventIdleLogout;
        values["LocalToolkit.SkipExitCountdown"] = settings.SkipExitCountdown;
        values["LocalToolkit.AutoStoreGlamourOutfits"] = settings.AutoStoreGlamourOutfits;
        values["LocalToolkit.AutoStoreCabinetItems"] = settings.AutoStoreCabinetItems;
        values["LocalToolkit.AllianceHealing"] = settings.AllianceHealing;
    }

    internal void AddPreferences(Dictionary<string, bool> values)
    {
        ProjectSettings(values, preferences.Current);
        ProjectDredgen(values, DredgenBridge.Snapshot(radar));
        ProjectWayfinder(values, DredgenBridge.Snapshot(wayfinder));
    }

    internal static void ProjectDredgen(Dictionary<string, bool> values, int state)
    {
        // Development plugins are absent from the installed-plugin disk scan.
        if (state < 0)
        {
            values.Remove("Dredgen");
            values.Remove("Dredgen.Radar");
            return;
        }
        values["Dredgen"] = true;
        values["Dredgen.Radar"] = DredgenBridge.Value(state, "radar") == true && DredgenBridge.Value(state, "hud") == true;
    }
    internal static void ProjectWayfinder(Dictionary<string, bool> values, int state)
    {
        if (state < 0) return;
        values["Wayfinder"] = true;
        values["Wayfinder.Advance"] = (state & 1) != 0;
        values["Wayfinder.SkipDialogue"] = (state & 2) != 0;
        values["Wayfinder.SkipCutscenes"] = (state & 4) != 0;
        values["Wayfinder.SkipOnAccept"] = (state & 8) != 0;
    }

    internal string? Profile(string key)
    {
        var (plugin, option) = Split(key);
        return plugin switch
        {
            "AutoDuty" => duty.Identity(option),
            "MappingTheRealm" => navigation.Identity(plugin, option),
            "BossModReborn" or "WrathCombo" => combat.Profile(plugin, option),
            _ => null,
        };
    }

    internal string? Capture(string key)
    {
        var (plugin, option) = Split(key);
        return plugin switch
        {
            "AutoDuty" => duty.Backup(option),
            "BossModReborn" or "WrathCombo" => combat.Capture(plugin, option),
            _ => null,
        };
    }

    internal bool Matches(FeatureBackup backup, bool desired)
    {
        var (plugin, option) = Split(backup.Key);
        if (Read(backup.Key) != desired) return false;
        if (plugin is "BossModReborn" or "WrathCombo")
            return combat.Matches(plugin, option, desired, backup.OriginalParts);
        if (plugin == "AutoDuty" && option is "Repair" or "AutoEquip")
        {
            var original = backup.OriginalParts ?? (option == "Repair" &&
                backup.Profile?.StartsWith("Between.", StringComparison.Ordinal) == true ? "01" : null);
            return original is "01" or "10" or "11" && duty.Backup(option) == (desired ? original : "00");
        }
        return backup.OriginalParts == null;
    }

    internal bool? Read(string key)
    {
        var (plugin, option) = Split(key);
        if (plugin is "LocalToolkit" or "Dredgen" or "Wayfinder")
        {
            Dictionary<string, bool> fields = [];
            AddPreferences(fields);
            return fields.TryGetValue(key, out var on) ? on : null;
        }
        return plugin switch
        {
            "MappingTheRealm" or "Navex" or "vnavmesh" => navigation.Read(plugin, option),
            "AutoHook" or "Questionable" => utilities.Read(plugin, option),
            "AutoDuty" => duty.Read(plugin, option),
            "TextAdvance" => text.Read(option),
            "BossModReborn" or "WrathCombo" => combat.Read(plugin, option),
            _ => null,
        };
    }

    internal bool CanChange(string key)
    {
        if (!OverlapLedger.Keys.Contains(key)) return false;
        var (plugin, option) = Split(key);
        return plugin switch
        {
            "Navex" or "vnavmesh" or "MappingTheRealm" => navigation.CanChange(plugin, option),
            "Wayfinder" => DredgenBridge.Snapshot(wayfinder) is >= 0 and < 16 &&
                setWayfinder is { HasFunction: true },
            "Dredgen" => option == "Radar" && DredgenBridge.Value(DredgenBridge.Snapshot(radar), "hud") == true &&
                control is { HasFunction: true },
            "TextAdvance" => text.CanChange(option),
            "BossModReborn" or "WrathCombo" => combat.CanChange(plugin, option),
            "AutoHook" or "Questionable" => utilities.CanChange(plugin, option),
            "AutoDuty" => duty.Identity(option) != null && duty.CanChange(plugin, option),
            "LocalToolkit" => true,
            _ => false,
        };
    }

    internal void Apply(FeatureBackup backup, bool desired)
    {
        var key = backup.Key;
        var (plugin, option) = Split(key);
        if (!CanChange(key) || !Matches(backup, !desired) || Profile(key) != backup.Profile) throw new InvalidOperationException();
        switch (plugin)
        {
            case "Navex": case "vnavmesh": case "MappingTheRealm":
                navigation.Set(plugin, option, desired, backup.Profile); break;
            case "TextAdvance": text.Set(option, desired); break;
            case "BossModReborn": case "WrathCombo": combat.Set(plugin, option, desired, backup.OriginalParts); break;
            case "Wayfinder":
                if (!setWayfinder.InvokeFunc(option, desired)) throw new InvalidOperationException();
                break;
            case "Dredgen":
                if (!control.InvokeFunc("radar", desired)) throw new InvalidOperationException();
                break;
            case "AutoHook": case "Questionable": utilities.Set(plugin, option, desired); break;
            case "AutoDuty": duty.Set(plugin, option, desired, backup.Profile!, backup.OriginalParts); break;
            case "LocalToolkit": preferences.Update(c =>
            {
                switch (option)
                {
                    case "PveAutoAttack": c.PveAutoAttack = desired; break;
                    case "AutoSprint": c.AutoSprint = desired; break;
                    case "AutoBestGearset": c.AutoBestGearset = desired; break;
                    case "AutoTankStanceOnDutyEntry": c.AutoTankStanceOnDutyEntry = desired; break;
                    case "PreventIdleLogout": c.PreventIdleLogout = desired; break;
                    case "SkipExitCountdown": c.SkipExitCountdown = desired; break;
                    case "AutoStoreGlamourOutfits": c.AutoStoreGlamourOutfits = desired; break;
                    case "AutoStoreCabinetItems": c.AutoStoreCabinetItems = desired; break;
                    case "AllianceHealing": c.AllianceHealing = desired; break;
                    default: throw new InvalidOperationException();
                }
            }); break;
            default: throw new InvalidOperationException();
        }
    }

    private static (string, string) Split(string key)
    {
        var dot = key.IndexOf('.');
        return (key[..dot], key[(dot + 1)..]);
    }

    internal static bool? ReadSaved(string directory, FeatureBackup backup)
    {
        var (plugin, option) = Split(backup.Key);
        if (plugin == "MappingTheRealm") return NavigationFeatureAccess.ReadSaved(directory, backup.Profile);
        if (plugin == "AutoDuty") return backup.Profile == null ? null :
            DutyFeatureAccess.ReadSaved(directory, option, backup.Profile, backup.OriginalParts);
        if (plugin is "BossModReborn" or "WrathCombo")
            return CombatFeatureAccess.ReadSaved(directory, plugin, option, backup.Version, backup.OriginalParts);
        if (plugin is not ("LocalToolkit" or "Dredgen" or "Wayfinder"))
        {
            var flags = OverlapSnapshot.Read(directory, new() { [plugin] = backup.Version });
            return flags.TryGetValue(backup.Key, out var flag) ? flag : null;
        }
        try
        {
            using var input = new FileStream(Path.Combine(directory, plugin + ".json"), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(input);
            if (plugin == "Dredgen")
            {
                if (!doc.RootElement.TryGetProperty("PvpTacticalHud", out var hud) || hud.ValueKind != JsonValueKind.True)
                    return null;
                option = "PvpRadar";
            }
            if (doc.RootElement.TryGetProperty(option, out var value) && value.ValueKind is JsonValueKind.False or JsonValueKind.True)
                return value.GetBoolean();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return null;
    }
}
