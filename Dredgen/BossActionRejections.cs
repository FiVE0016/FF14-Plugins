using System.Reflection;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;

namespace LocalToolkit;

// Read-only BossMod callbacks, compiled separately in both plugins.
internal sealed class BossActionRejections(IDalamudPluginInterface pi, Action<uint, uint, uint> receive) : IDisposable
{
    private Assembly? bound;
    private IDisposable? subscription;
    private long nextRead;

    internal void Refresh(long now)
    {
        if (now < nextRead) return;
        nextRead = now + 5000;
        if (bound != null && BossProvider.IsLoaded(pi, bound)) return;
        Dispose();
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!SupportsAssembly(a) || !BossProvider.IsLoaded(pi, a) ||
                a.GetType("BossMod.Service")?.GetField("WindowSystem")?.GetValue(null) is not IWindowSystem windows)
                continue;
            var radar = windows.Windows.FirstOrDefault(w => w.GetType() == a.GetType("BossMod.BossModuleMainWindow"));
            var manager = radar?.GetType().GetField("_mgr", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(radar);
            var world = manager?.GetType().GetField("WorldState")?.GetValue(manager);
            var client = world?.GetType().GetField("Client")?.GetValue(world);
            var source = client?.GetType().GetField("ActionRejected")?.GetValue(client);
            if (source?.GetType().Assembly != a || (subscription = Subscribe(source, receive)) == null) continue;
            bound = a;
            break;
        }
    }

    public void Dispose()
    {
        var old = subscription;
        subscription = null;
        bound = null;
        old?.Dispose();
    }

    internal static bool Supports(AssemblyName name) => name.Version is { Major: 7, Minor: 5, Build: 8 } version &&
        (name.Name == BossProvider.Original && version.Revision is 25 or 26 or 29 ||
         name.Name == BossProvider.Reborn && version.Revision is 37 or 39 or 40);

    internal static bool SupportsAssembly(Assembly assembly) =>
        !assembly.IsDynamic && Supports(assembly.GetName()) &&
        (assembly.GetName().Name != BossProvider.Reborn || BossProvider.IsRebornBuild(assembly));

    // Reborn 7.5.8.37, .39 and .40 expose readonly fields, the original uses record properties.
    private static Func<object?, object?>? Reader(Type type, string name, Type? expected)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public;
        if (expected == null) return null;
        if (type.Assembly.GetName().Name == BossProvider.Reborn)
            return type.GetField(name, instance) is { IsInitOnly: true } field && field.FieldType == expected
                ? field.GetValue : null;
        return type.GetProperty(name, instance) is { CanRead: true } prop && prop.PropertyType == expected &&
            prop.GetIndexParameters().Length == 0 ? prop.GetValue : null;
    }

    internal static IDisposable? Subscribe(object source, Action<uint, uint, uint> receive)
    {
        var type = source.GetType();
        var boss = type.Assembly;
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public;
        if (!SupportsAssembly(boss) || !type.IsGenericType ||
            type.GetGenericTypeDefinition() != boss.GetType("BossMod.Event`1") ||
            type.GetGenericArguments() is not [var op] || op != boss.GetType("BossMod.ClientState+OpActionReject") ||
            boss.GetType("BossMod.ClientActionReject") is not { } reject || boss.GetType("BossMod.ActionID") is not { } actionId ||
            Reader(op, "Value", reject) is not { } value || Reader(reject, "Action", actionId) is not { } action ||
            Reader(actionId, "ID", typeof(uint)) is not { } id ||
            Reader(reject, "SourceSequence", typeof(uint)) is not { } seq ||
            Reader(reject, "LogMessageID", typeof(uint)) is not { } error)
            return null;
        var handlerType = typeof(Action<>).MakeGenericType(op);
        var subscribe = type.GetMethod("Subscribe", instance, [handlerType]);
        if (subscribe == null || !typeof(IDisposable).IsAssignableFrom(subscribe.ReturnType)) return null;
        Action<object> onReject = entry =>
        {
            try
            {
                var r = value(entry);
                if (error(r) is uint code && code != 0)
                    receive((uint)id(action(r))!, (uint)seq(r)!, code);
            }
            catch (Exception) { /* A diagnostic must never interrupt BossMod's event dispatch. */ }
        };
        var handler = onReject.Method.CreateDelegate(handlerType, onReject.Target);
        return subscribe.Invoke(source, [handler]) as IDisposable;
    }
}
