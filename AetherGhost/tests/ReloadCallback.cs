using System.Collections;
using System.Reflection;

// Resolve only a live bridge whose strong registration and weak dispatch slot match.
// This keeps the previous IL assertions checking exact plugin methods, including
// closed generic callbacks where the delegate itself is a temporary adapter.
internal static class ReloadCallback
{
    internal static object? Resolve(object? operand)
    {
        if (operand is not MethodInfo entry) return operand;
        const string prefix = "Aether.Callbacks.v1.";
        var module = entry.Module.Assembly.GetName().Name!;
        if (!module.StartsWith(prefix, StringComparison.Ordinal)) return operand;
        var slot = (WeakReference?)entry.DeclaringType!.GetField(entry.Name + "Slot")!.GetValue(null);
        if (entry.IsCollectible || slot?.Target is not Delegate handler)
            throw new InvalidOperationException("Stale callback entry " + entry);
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == module[prefix.Length..]))
        {
            var bridge = asm.GetType("LocalToolkit.ReloadBridge");
            if (bridge?.GetField("Active", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is not IDictionary routes)
                continue;
            foreach (DictionaryEntry pair in routes)
            {
                object? Get(string field) => pair.Value!.GetType().GetProperty(field)!.GetValue(pair.Value);
                if (entry.Equals(Get("Stub")) && ReferenceEquals(slot, Get("Slot")) && ReferenceEquals(handler, Get("Handler")))
                    return (MethodInfo)pair.Key;
            }
        }
        throw new InvalidOperationException("No matching live callback " + entry);
    }
}
