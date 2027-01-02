using System.Reflection;
using System.Runtime.CompilerServices;

// Exercise only the packaged CLR events with inert world/actor fixtures.
internal static class BossRejectTests
{
    private sealed class UnverifiedReborn : Assembly
    {
        public override AssemblyName GetName() => new("BossModReborn") { Version = new(7, 5, 8, 40) };
        public override Module ManifestModule => typeof(BossRejectTests).Module;
    }

    private const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;
    private static Action<T> Receiver<T>(List<object> replies) => reply => replies.Add(reply!);

    internal static void Run(Assembly boss, Assembly toolkit, Action<bool, string> check)
    {
        Type B(string name) => boss.GetType("BossMod." + name, true)!;
        BossRideQueueTests.Run(boss, toolkit, check);
        var observer = toolkit.GetType("LocalToolkit.PvpRejectObserver", true)!;
        var supports = observer.GetMethod("Supports", Static)!.CreateDelegate<Func<AssemblyName, bool>>();
        foreach (var revision in new[] { 24, 25, 26, 27, 28, 29, 30 })
            check(supports(new("BossMod") { Version = new(7, 5, 8, revision) }) == (revision is 25 or 26 or 29),
                "rejection observer version " + revision);
        check(!supports(new("BossModReborn") { Version = new(7, 5, 8, 26) }), "other assembly");
        check(supports(new("BossModReborn") { Version = new(7, 5, 8, 37) }) &&
              !supports(new("BossMod") { Version = new(7, 5, 8, 37) }), "Reborn version checked separately");
        check(supports(new("BossModReborn") { Version = new(7, 5, 8, 39) }) &&
              !supports(new("BossModReborn") { Version = new(7, 5, 8, 38) }) &&
              supports(new("BossModReborn") { Version = new(7, 5, 8, 40) }) &&
              !supports(new("BossModReborn") { Version = new(7, 5, 8, 41) }) &&
              !supports(new("BossMod") { Version = new(7, 5, 8, 39) }), "Reborn 39, 40 and unknown releases");
        var accepts = toolkit.GetType("LocalToolkit.BossActionRejections", true)!.GetMethod("SupportsAssembly", Static)!
            .CreateDelegate<Func<Assembly, bool>>();
        check(!accepts(new UnverifiedReborn()) && accepts(boss), "require the audited Reborn module ID, not just its version");
        check(supports(boss.GetName()), "run receiver tests on the installed build");

        var manager = B("BossModuleMainWindow").GetField("_mgr", BindingFlags.NonPublic | BindingFlags.Instance)!.FieldType;
        var world = manager.GetField("WorldState")!.FieldType;
        var client = world.GetField("Client")!.FieldType;
        var reject = client.GetField("ActionRejected")!.FieldType;
        var op = B("ClientState+OpActionReject");
        check(reject == B("Event`1").MakeGenericType(op), "BossMod rejection event source");
        var source = Activator.CreateInstance(reject)!;
        var replies = new List<object>();
        var reply = toolkit.GetType("LocalToolkit.PvpMatchStats+Reply", true)!;
        var callback = typeof(BossRejectTests).GetMethod(nameof(Receiver), Static)!.MakeGenericMethod(reply)
            .Invoke(null, [replies]);
        IDisposable? Subscribe(object value) => (IDisposable?)observer.GetMethod("Subscribe", Static)!
            .Invoke(null, [value, callback]);
        void Fire(uint error)
        {
            var action = Activator.CreateInstance(B("ActionID"), [0x01000000u | 29402u]);
            var data = Activator.CreateInstance(B("ClientActionReject"), [action, 123456u, 0f, 1.5f, error]);
            reject.GetMethod("Fire")!.Invoke(source, [Activator.CreateInstance(op, [data])]);
        }
        check(Subscribe(new object()) == null, "reject unrelated source");
        check(Subscribe(Activator.CreateInstance(B("Event`1").MakeGenericType(typeof(int)))!) == null,
            "reject different payload");
        using (var subscription = Subscribe(source))
        {
            check(subscription != null, "real event subscription");
            Fire(0);
            check(replies.Count == 0, "zero message ID ignored");
            Fire(579);
            uint Read(string key) => (uint)reply.GetProperty(key)!.GetValue(replies[0])!;
            check(replies.Count == 1 && Read("Action") == 29402 && Read("Sequence") == 123456 && Read("Error") == 579,
                "action, sequence and rejection code");
        }
        Fire(579);
        check(replies.Count == 1 && reject.GetMethod("HaveSubscribers")!.Invoke(source, null) is false,
            "detach and stop callbacks");
        using (var rebound = Subscribe(source))
        {
            Fire(562);
            check(replies.Count == 2, "single callback after reattach");
            Fire(566);
            check(replies.Count == 3 && (uint)reply.GetProperty("Error")!.GetValue(replies[2])! == 566,
                "line of sight rejection survives rebind");
        }

        var actors = world.GetField("Actors")!.FieldType;
        var result = actors.GetField("EffectResult")!.FieldType;
        var actor = B("Actor");
        check(result == B("Event`3").MakeGenericType(actor, typeof(uint), typeof(int)), "effect event shape");
        var effects = Activator.CreateInstance(result)!;
        var who = RuntimeHelpers.GetUninitializedObject(actor);
        var received = new List<(uint Id, uint Global, int Slot)>();
        Action<uint, uint, int> record = (id, seq, slot) => received.Add((id, seq, slot));
        void Confirm(ulong id, uint seq, int slot)
        {
            actor.GetField("InstanceID")!.SetValue(who, id);
            result.GetMethod("Fire")!.Invoke(effects, [who, seq, slot]);
        }
        object Fixture(bool withReject, bool withResult)
        {
            var state = RuntimeHelpers.GetUninitializedObject(world);
            if (withReject)
            {
                var value = RuntimeHelpers.GetUninitializedObject(client);
                client.GetField("ActionRejected")!.SetValue(value, source);
                world.GetField("Client")!.SetValue(state, value);
            }
            if (withResult)
            {
                var value = RuntimeHelpers.GetUninitializedObject(actors);
                actors.GetField("EffectResult")!.SetValue(value, effects);
                world.GetField("Actors")!.SetValue(state, value);
            }
            return state;
        }
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        IDisposable Bind(bool withReject, bool withResult, Action<uint, uint, int>? apply)
        {
            var listener = (IDisposable)Activator.CreateInstance(observer, [null, callback, apply])!;
            var bound = observer.GetMethod("BindEvents", instance)!.Invoke(listener, [boss, Fixture(withReject, withResult)]);
            bool Flag(string key) => (bool)observer.GetProperty(key, instance)!.GetValue(listener)!;
            check(bound is true && Flag("Bound") == withReject && Flag("EffectBound") == (withResult && apply != null),
                "independent replay subscriptions");
            return listener;
        }
        check(observer.GetMethod("SubscribeEffect", Static)!.Invoke(null, [source, record]) == null,
            "wrong effect event rejected");
        using (Bind(true, true, record))
        {
            Confirm(0x100000042UL, 0xFABCD123, 31);
            Confirm(0x42, 0, 0);
            Confirm(0x42, 12, -1);
            Confirm(0x42, 12, 32);
            Confirm(0xE0000000, 12, 0);
            check(received.Count == 1 && received[0] == (0x42u, 0xFABCD123u, 31),
                "low object ID, full global sequence and zero-based target index");
            Fire(579);
        }
        Confirm(0x42, 12, 0);
        Fire(579);
        check(received.Count == 1 && replies.Count == 4 &&
            result.GetMethod("HaveSubscribers")!.Invoke(effects, null) is false &&
            reject.GetMethod("HaveSubscribers")!.Invoke(source, null) is false, "both subscriptions detached");
        using (Bind(true, false, record)) Fire(579);
        using (Bind(false, true, record)) Confirm(0x43, 13, 0);
        using (Bind(true, true, null)) Confirm(0x44, 14, 0);
        using (Bind(true, true, (_, _, _) => throw new InvalidOperationException()))
        {
            Confirm(0x45, 15, 0);
            Fire(579);
        }
        check(received.Count == 2 && received[1] == (0x43u, 13u, 0) && replies.Count == 6,
            "disabled or failing diagnostics never suppress rejections");
    }
}
