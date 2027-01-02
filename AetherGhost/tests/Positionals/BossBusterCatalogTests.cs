using System.Reflection;
using System.Runtime.Loader;

internal static class BossBusterCatalogTests
{
    private delegate ReadOnlySpan<uint> Catalog();

    internal static void Run(Assembly reborn, Assembly toolkit, Action<bool, string> check)
    {
        var original = AssemblyLoadContext.GetLoadContext(reborn)!.Assemblies
            .Single(a => a.GetName().Name == "BossMod");
        if (original.ManifestModule.ModuleVersionId != new Guid("0044a2ad-e0c1-476f-9d63-8cf20d646c80")) return;
        var dir = Path.GetDirectoryName(original.Location)!;
        var originalIds = Read(Path.Combine(dir, "BossMod.Modules.dll"), false);
        originalIds.UnionWith(Read(Path.Combine(dir, "BossMod.Ultimate.dll"), false));
        originalIds.IntersectWith(Read(reborn.Location, true));
        var source = toolkit.GetType("LocalToolkit.TankBusterHint+RebornSource", true)!;
        var ids = source.GetProperty("SingleHits", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetMethod!.CreateDelegate<Catalog>()();
        check(originalIds.Count > 0 && ids.SequenceEqual(originalIds.Order().ToArray()),
            "Reborn single-hit list must match the audited actions on both installed builds: " +
            string.Join(", ", originalIds.Order()));
    }

    // Inspect only constructor IL through Dalamud's bundled Cecil. No game services
    // or encounter constructors are invoked. These standard prediction components
    // use Hits=1 in the original DLL. Custom predictors are deliberately excluded.
    private static HashSet<uint> Read(string file, bool reborn)
    {
        var cecil = Assembly.Load("Mono.Cecil").GetType("Mono.Cecil.ModuleDefinition", true)!;
        using var module = (IDisposable)cecil.GetMethod("ReadModule", [typeof(string)])!.Invoke(null, [file])!;
        var ids = new HashSet<uint>();
        foreach (dynamic type in ((dynamic)module).Types)
        {
            if (type.BaseType == null || (string)type.BaseType.Namespace != "BossMod.Components" || type.IsAbstract) continue;
            string parent = type.BaseType.Name;
            if (parent is not ("SingleTargetCast" or "SingleTargetCasts" or "SingleTargetInstant" or
                "SingleTargetCastDelay" or "SingleTargetDelayableCast")) continue;
            var methods = ((System.Collections.IEnumerable)type.Methods).Cast<dynamic>().ToArray();
            if (methods.Any(m => (string)m.Name == "AddAIHints")) continue;
            var ctor = methods.Single(m => m.IsConstructor && !m.IsStatic);
            var code = ((System.Collections.IEnumerable)ctor.Body.Instructions).Cast<dynamic>().ToArray();
            if (!reborn && (string)code[^3].OpCode.Name != "ldc.i4.1") continue; // Last argument is Tankbuster.
            var args = code.Where(i => (string)i.OpCode.Name == "ldc.i4").Select(i => (uint)(int)i.Operand).ToArray();
            if (parent == "SingleTargetCasts")
            {
                // A list of alternative casts may be inline or in an initialized array.
                ids.UnionWith(args);
                foreach (var token in code.Where(i => (string)i.OpCode.Name == "ldtoken"))
                {
                    byte[] data = token.Operand.Resolve().InitialValue;
                    for (var i = 0; i < data.Length; i += 4) ids.Add(BitConverter.ToUInt32(data, i));
                }
            }
            else if (args.Length != 0)
                ids.Add(args[parent == "SingleTargetCastDelay" ? 1 : 0]); // Delayed hit, not the visual.
        }
        return ids;
    }
}
