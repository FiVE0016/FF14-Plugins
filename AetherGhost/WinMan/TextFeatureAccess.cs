using System.Reflection;
using System.Runtime.Loader;
using Dalamud.Plugin;

namespace LocalToolkit.WinMan;

// Use the config and its writer from the SAME TextAdvance load context.
// The ordinary global switch is not interchangeable with temporary IPC control
// or an active territory override. Neither is ever edited here.
internal sealed class TextFeatureAccess(IDalamudPluginInterface pi)
{
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private sealed record Slot(object Section, FieldInfo Field, Action Save, bool Value, bool Editable);
    private Slot? Inspect(string key)
    {
        var fields = key switch
        {
            "TalkSkip" => new[] { "EnableTalkSkip" },
            "CutsceneSkip" => ["EnableCutsceneEsc", "EnableCutsceneSkipConfirm"],
            "QuestAccept" => ["EnableQuestAccept"],
            "QuestComplete" => ["EnableQuestComplete"],
            "ItemSubmit" => ["EnableRequestHandin"],
            _ => null,
        };
        if (fields == null) return null;
        var host = pi.InstalledPlugins.SingleOrDefault(p => p.InternalName == "TextAdvance");
        if (host is not { IsLoaded: true, IsDev: false, Manifest.ScheduledForDeletion: false }
            || host.Version != new Version(3, 3, 0, 1)) return null;
        var asm = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a => !a.IsDynamic && a.FullName?.StartsWith("TextAdvance" + ",", StringComparison.Ordinal) == true &&
            a.GetName().Name == "TextAdvance" && pi.GetPlugin(a) is { IsLoaded: true } p &&
            ReferenceEquals(host.Manifest, p.Manifest));
        if (asm == null) return null;
        var config = asm.GetType("TextAdvance.TextAdvance")?.GetProperty("C", Static)?.GetValue(null);
        var ipc = asm.GetType("TextAdvance.Services.ServiceManager")?.GetField("IPCProvider", Static)?.GetValue(null);
        if (config == null || ipc == null ||
            ipc.GetType().GetMethod("IsInExternalControl", Type.EmptyTypes)?.Invoke(ipc, null) is not false) return null;
        var section = config.GetType().GetField("MainConfig")?.GetValue(config);
        var ez = AssemblyLoadContext.GetLoadContext(asm)?.Assemblies.SingleOrDefault(a =>
            a.GetName().Name == "ECommons")?.GetType("ECommons.Configuration.EzConfig");
        if (section == null || ez == null || !ReferenceEquals(ez.GetProperty("Config", Static)?.GetValue(null), config)
            || ez.GetMethod("Save", Static, Type.EmptyTypes) is not { ReturnType: var t } save || t != typeof(void)) return null;
        // Territory-specific copies are independent, even if their values happen to be equal.
        var instance = asm.GetType("TextAdvance.TextAdvance")?.GetField("P", Static)?.GetValue(null);
        var conditions = config.GetType().GetField("TerritoryConditions")?.GetValue(config) as System.Collections.IDictionary;
        if (instance == null || conditions == null) return null;
        if (conditions.Count != 0 && (config.GetType().GetField("GlobalOverridesLocal")?.GetValue(config) is not true ||
            instance.GetType().GetField("Enabled", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(instance) is not true))
        {
            var svc = ez.Assembly.GetType("ECommons.DalamudServices.Svc");
            var client = svc?.GetProperty("ClientState", Static)?.GetValue(null) ?? svc?.GetField("ClientState", Static)?.GetValue(null);
            if (client is not Dalamud.Plugin.Services.IClientState state || conditions.Contains((uint)state.TerritoryType)) return null;
        }
        Slot? result = null;
        foreach (var name in fields)
        {
            if (section.GetType().GetField(name) is not { IsInitOnly: false, IsStatic: false } field ||
                field.GetValue(section) is not bool value ||
                config.GetType().GetMethod("Get" + name, Type.EmptyTypes)?.Invoke(config, null) is not bool live ||
                live != value) return null;
            // For cutscenes leave confirmation untouched. Only change the skip trigger.
            if (result != null && !value) return result with { Value = false, Editable = false };
            result ??= new(section, field, save.CreateDelegate<Action>(), value, true);
        }
        return result;
    }

    internal bool? Read(string key)
    {
        try { return Inspect(key)?.Value; }
        catch (Exception) { return null; }
    }

    internal bool CanChange(string key)
    {
        try { return Inspect(key) is { Editable: true }; }
        catch (Exception) { return false; }
    }

    internal void Set(string key, bool desired)
    {
        var slot = Inspect(key);
        if (slot is not { Editable: true } || slot.Value == desired) throw new InvalidOperationException();
        try
        {
            slot.Field.SetValue(slot.Section, desired);
            slot.Save();
            if (Read(key) != desired) throw new InvalidOperationException();
        }
        catch
        {
            if (Equals(slot.Field.GetValue(slot.Section), desired))
            {
                slot.Field.SetValue(slot.Section, slot.Value);
                slot.Save();
            }
            throw;
        }
    }
}
