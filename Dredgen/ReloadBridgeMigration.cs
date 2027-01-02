using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// Versions using direct callbacks could leave an owner behind when Harmony
// resolved Unpatch(MethodInfo) against a second copy of the very same DLL.
// Inspect the serialized module ids without resolving those ambiguous methods.
internal static class ReloadBridgeMigration
{
    private static readonly HashSet<string> Owners = new(StringComparer.Ordinal)
    {
#if DREDGEN
        "local.dredgen.target-priority", "local.dredgen.boss-pvp-target", "local.dredgen.wrath-pvp-monk"
#else
        "local.localtoolkit.autoduty-required-target", "local.localtoolkit.autoretainer-chinese",
        "local.localtoolkit.bmr-raise-input", "local.localtoolkit.boss-raise", "local.localtoolkit.boss-tank-heal",
        "local.localtoolkit.bossmod-chinese", "local.localtoolkit.bossmod-rotation-target",
        "local.localtoolkit.lazyloot-chinese", "local.localtoolkit.sheathed-automation",
        "local.localtoolkit.target-priority", "local.localtoolkit.wrath-action-target",
        "local.localtoolkit.wrath-alliance-raise", "local.localtoolkit.wrath-ipc-status",
        "local.localtoolkit.wrath-raise-button", "local.localtoolkit.wrath-raise-queue",
        "local.localtoolkit.wrath-raise-swiftcast", "local.localtoolkit.wrath-tank-healing",
        "local.localtoolkit.wrath-tank-invulnerability", "local.localtoolkit.wrath-tank-target",
        "local.localtoolkit.wrathcombo-chinese"
#endif
    };

    private static HashSet<Guid> RetiredModules()
    {
        var self = typeof(ReloadBridgeMigration).Assembly;
        var name = self.GetName().Name;
        var live = AssemblyLoadContext.All.ToHashSet();
        var active = new HashSet<Guid>();
        var retired = new HashSet<Guid>();
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.IsDynamic || asm.GetName().Name != name) continue;
            var context = AssemblyLoadContext.GetLoadContext(asm);
            var unloaded = asm != self && context is { IsCollectible: true } && !live.Contains(context);
            (unloaded ? retired : active).Add(asm.ManifestModule.ModuleVersionId);
        }
        retired.ExceptWith(active);
        return retired;
    }

    internal static void BeforeInstall(IPluginLog log)
    {
        try
        {
            var retired = RetiredModules();
            if ((retired.Count == 0 && !ReloadBridge.HasModule) ||
                !AssemblyLoadContext.Default.Assemblies.Any(a => a.GetName().Name == "0Harmony")) return;
            var (removed, left) = RemoveRetired(retired);
            log.Information("[旧版补丁] 已卸载模块标识 {Count} 个，移除 {Removed} 组，未移除 {Left} 组。", retired.Count, removed, left);
            if (left != 0) log.Warning("[旧版补丁] 仍有旧回调，建议完整重启游戏。");
        }
        catch (Exception ex)
        {
            log.Warning("[旧版补丁] 核查未完成，建议完整重启游戏。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    private static (int Removed, int Left) RemoveRetired(HashSet<Guid> retired)
    {
        var api = TargetHarmonyPatch.GetAssembly();
        var harmony = api.GetType("HarmonyLib.Harmony", true)!;
        var kind = api.GetType("HarmonyLib.HarmonyPatchType", true)!;
        var patch = api.GetType("HarmonyLib.Patch", true)!;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var id = patch.GetField("owner", fields)!;
        var module = patch.GetField("moduleGUID", fields)!;
        var token = patch.GetField("methodToken", fields)!;
        var sections = api.GetType("HarmonyLib.Patches", true)!.GetFields(fields)
            .Where(f => typeof(IEnumerable).IsAssignableFrom(f.FieldType)).ToArray();
        var all = Enum.Parse(kind, "All");
        var info = harmony.GetMethod("GetPatchInfo", [typeof(MethodBase)])!;
        var unpatch = harmony.GetMethod("Unpatch", [typeof(MethodBase), kind, typeof(string)])!;
        var instance = Activator.CreateInstance(harmony, Owners.First())!;
        var targets = ((IEnumerable<MethodBase>)harmony.GetMethod("GetAllPatchedMethods")!.Invoke(null, null)!).ToArray();
        object[] Read(MethodBase target)
        {
            var data = info.Invoke(null, [target]);
            if (data == null) return [];
            return sections.SelectMany(section => ((IEnumerable)section.GetValue(data)!).Cast<object>())
                .Where(p => patch.IsInstanceOfType(p) && id.GetValue(p) is string owner && Owners.Contains(owner)).ToArray();
        }
        bool Retired(object p) => Guid.TryParse(module.GetValue(p) as string, out var guid) &&
            (retired.Contains(guid) || ReloadBridge.IsDetached(guid, (int)token.GetValue(p)!));
        int removed = 0, left = 0;
        foreach (var target in targets)
        {
            foreach (var group in Read(target).GroupBy(p => (string)id.GetValue(p)!))
            {
                if (!group.Any(Retired)) continue;
                // Never remove a live registration, even when it shares our owner id.
                if (!group.All(Retired)) { ++left; continue; }
                try
                {
                    unpatch.Invoke(instance, [target, all, group.Key]);
                    if (Read(target).Any(p => Equals(id.GetValue(p), group.Key))) ++left;
                    else ++removed;
                }
                catch (TargetInvocationException) { ++left; }
            }
        }
        return (removed, left);
    }
}
