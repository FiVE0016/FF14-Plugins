using System.Reflection;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;

namespace LocalToolkit;

// Optional read-only replay events. Neither requires a new native hook.
internal sealed class PvpRejectObserver(IDalamudPluginInterface pi, Action<PvpMatchStats.Reply> receive,
    Action<uint, uint, int>? applied = null) : IDisposable
{
    private Assembly? assembly;
    private IDisposable? subscription, effectSubscription;
    private long nextCheck;
    internal bool Bound => subscription != null;
    internal bool EffectBound => effectSubscription != null;

    internal static bool Supports(AssemblyName name) => BossActionRejections.Supports(name);

    internal void Refresh(long now)
    {
        if (now < nextCheck) return;
        nextCheck = now + 5000;
        if (assembly != null && BossProvider.IsLoaded(pi, assembly)) return;
        Dispose();
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!BossActionRejections.SupportsAssembly(a) || !BossProvider.IsLoaded(pi, a) ||
                a.GetType("BossMod.Service")?.GetField("WindowSystem")?.GetValue(null) is not IWindowSystem windows)
                continue;
            var radar = windows.Windows.FirstOrDefault(w => w.GetType() == a.GetType("BossMod.BossModuleMainWindow"));
            var manager = radar?.GetType().GetField("_mgr", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(radar);
            var world = manager?.GetType().GetField("WorldState")?.GetValue(manager);
            if (world != null && BindEvents(a, world)) return;
        }
    }

    private bool BindEvents(Assembly a, object world)
    {
        if (!BossActionRejections.SupportsAssembly(a) || world.GetType() != a.GetType("BossMod.WorldState")) return false;
        try
        {
            var client = world.GetType().GetField("Client")?.GetValue(world);
            var rejected = client?.GetType().GetField("ActionRejected")?.GetValue(client);
            if (rejected != null && rejected.GetType().Assembly == a) subscription = Subscribe(rejected, receive);
        }
        catch (Exception) { /* An unavailable rejection event must not disable effect confirmations. */ }
        if (applied != null)
        {
            try
            {
                var actors = world.GetType().GetField("Actors")?.GetValue(world);
                var result = actors?.GetType().GetField("EffectResult")?.GetValue(actors);
                if (result != null && result.GetType().Assembly == a) effectSubscription = SubscribeEffect(result, applied);
            }
            catch (Exception) { /* Keep the independent rejection subscription. */ }
        }
        if (!Bound && !EffectBound) return false;
        assembly = a;
        return true;
    }

    internal static IDisposable? Subscribe(object source, Action<PvpMatchStats.Reply> receive) =>
        BossActionRejections.Subscribe(source, (id, seq, code) => receive(new(Environment.TickCount64, id, seq, code)));

    // BossMod also fires this for the source. The consumer must match the actor
    // to the original target at (global sequence, target index), not just the cast.
    internal static IDisposable? SubscribeEffect(object source, Action<uint, uint, int> applied)
    {
        var type = source.GetType();
        var boss = type.Assembly;
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public;
        if (!BossActionRejections.SupportsAssembly(boss) || !type.IsGenericType ||
            type.GetGenericTypeDefinition() != boss.GetType("BossMod.Event`3") ||
            type.GetGenericArguments() is not [var actor, var sequence, var index] ||
            actor != boss.GetType("BossMod.Actor") || actor.IsValueType ||
            sequence != typeof(uint) || index != typeof(int) ||
            actor.GetField("InstanceID", instance) is not { } id || id.FieldType != typeof(ulong))
            return null;
        var handlerType = typeof(Action<,,>).MakeGenericType(actor, sequence, index);
        var subscribe = type.GetMethod("Subscribe", instance, [handlerType]);
        if (subscribe == null || !typeof(IDisposable).IsAssignableFrom(subscribe.ReturnType)) return null;
        Action<object, uint, int> onResult = (who, seq, slot) =>
        {
            if (seq == 0 || slot is < 0 or >= 32) return;
            try
            {
                var target = unchecked((uint)(ulong)id.GetValue(who)!);
                if (target is not (0 or 0xE0000000 or uint.MaxValue)) applied(target, seq, slot);
            }
            catch (Exception) { /* Never propagate diagnostics into BossMod's event dispatch. */ }
        };
        var handler = onResult.Method.CreateDelegate(handlerType, onResult.Target);
        return subscribe.Invoke(source, [handler]) as IDisposable;
    }

    public void Dispose()
    {
        var previous = subscription;
        var effects = effectSubscription;
        subscription = effectSubscription = null;
        assembly = null;
        try { previous?.Dispose(); }
        finally { effects?.Dispose(); }
    }
}
