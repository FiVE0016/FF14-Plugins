using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

internal static class BossRideQueueTests
{
    // No live manager, service initialization, signature resolution or plugin construction.
    internal static void Run(Assembly boss, Assembly dredgen, Action<bool, string> check)
    {
        const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic;
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        Type B(string name) => boss.GetType("BossMod." + name, true)!;
        var type = dredgen.GetType("LocalToolkit.PvpMountQueue", true)!;
        var fields = type.GetMethod("Bind", statics)!.Invoke(null, [boss]);
        var supported = boss.GetName() is { Name: "BossModReborn", Version: { Major: 7, Minor: 5, Build: 8, Revision: 39 or 40 } };
        check((fields != null) == supported, "mount queue observer binds only the supported Reborn build");
        if (fields == null) return;
        var queue = RuntimeHelpers.GetUninitializedObject(B("ManualActionQueueTweak"));
        var storage = queue.GetType().GetField("_queue", instance)!;
        var entries = (IList)Activator.CreateInstance(storage.FieldType)!;
        storage.SetValue(queue, entries);
        var config = RuntimeHelpers.GetUninitializedObject(B("ActionTweaksConfig"));
        var enabled = config.GetType().GetField("UseManualQueue2")!;
        var dismount = config.GetType().GetField("AutoDismount")!;
        var read = type.GetMethod("Read", statics)!;
        foreach (var manualCount in new[] { 0, 1, 2 })
        {
            if (manualCount > 0) entries.Add(Activator.CreateInstance(storage.FieldType.GenericTypeArguments[0]));
            foreach (var id in new[] { 0u, 29057u, 29711u })
            foreach (var active in new[] { false, true })
            {
                enabled.SetValue(config, active);
                dismount.SetValue(config, !active);
                var action = Activator.CreateInstance(B("ActionID"), [id == 0 ? 0 : 0x01000000u | id]);
                var selected = Activator.CreateInstance(B("ActionQueue+Entry"),
                    [action, null, 4001f, 3f, 0f, 0f, Vector3.Zero, null, true, false]);
                var snapshot = read.Invoke(null, [fields, queue, selected, config])!;
                object? Get(string key) => snapshot.GetType().GetProperty(key, instance)!.GetValue(snapshot);
                check(Get("Bound") is true && Equals(Get("ManualCount"), manualCount) &&
                    Equals(Get("Selected"), id) && Equals(Get("Busy"), manualCount != 0 || id != 0) &&
                    Equals(Get("ManualEnabled"), active) && Equals(Get("AutoDismount"), !active),
                    $"manual and automatic queue snapshots count={manualCount} spell={id}");
                check(entries.Count == manualCount && ReferenceEquals(storage.GetValue(queue), entries) &&
                    Equals(enabled.GetValue(config), active) && Equals(dismount.GetValue(config), !active),
                    "observing leaves the manual queue and unrelated configuration unchanged");
            }
        }

        var sage = dredgen.GetType("LocalToolkit.PvpSagePolicy", true)!;
        var activeSage = sage.GetMethod("Active", statics)!.CreateDelegate<Func<bool, bool, uint, bool>>();
        var pveUtility = sage.GetMethod("PveUtility", statics)!.CreateDelegate<Func<uint, bool>>();
        check(activeSage(true, true, 40) && !activeSage(false, true, 40) &&
            !activeSage(true, false, 40) && !activeSage(true, true, 24), "Only automatic Sage in PvP");
        check(pveUtility(24285) && pveUtility(7568) && !pveUtility(29264) && !pveUtility(29256) &&
            !pveUtility(29056) && !pveUtility(0), "Only PvE Kardia and Esuna, never PvP Kardia or a manual attack");

        object MakeAction(uint raw) => Activator.CreateInstance(B("ActionID"), [raw])!;
        void Probe(uint[] raw, uint choice, bool skip, bool manualEnabled = true)
        {
            enabled.SetValue(config, manualEnabled);
            entries.Clear();
            var entry = storage.FieldType.GenericTypeArguments[0];
            foreach (var value in raw)
                entries.Add(Activator.CreateInstance(entry,
                    [MakeAction(value), null, Vector3.Zero, null, null, DateTime.MaxValue, 0f]));
            var before = entries.Cast<object>().ToArray();
            var selected = Activator.CreateInstance(B("ActionQueue+Entry"),
                [MakeAction(choice), null, 4001f, 3f, 0f, 0f, Vector3.Zero, null, true, false]);
            var snapshot = read.Invoke(null, [fields, queue, selected, config])!;
            var mustWait = snapshot.GetType().GetMethod("MustWait", instance)!;
            bool Wait(bool mounting, bool automaticSage) =>
                (bool)mustWait.Invoke(snapshot, [mounting, automaticSage])!;
            check(Wait(false, true) == !skip && Wait(false, false) && Wait(true, true) && Wait(true, false),
                $"Sage wait, manual=[{string.Join(",", raw)}], candidate={choice}, enabled={manualEnabled}");
            check(ReferenceEquals(storage.GetValue(queue), entries) && entries.Cast<object>().SequenceEqual(before) &&
                Equals(enabled.GetValue(config), manualEnabled), "Sage observation never pops, changes or reorders entries");
        }
        const uint spell = 1u << 24, kardia = spell | 24285, esuna = spell | 7568, pvp = spell | 29264;
        Probe([kardia], kardia, true);
        Probe([esuna], esuna, true);
        Probe([esuna, kardia], 0, true);
        Probe([kardia, esuna], esuna, true);
        Probe([kardia], kardia, false, false);
        Probe([kardia, pvp], kardia, false);
        Probe([pvp, esuna], esuna, false);
        Probe([pvp], kardia, false);
        Probe([0], esuna, false);
        Probe([kardia], pvp, false);
        Probe([kardia], 0x02000000u | 24285, false);
        Probe([0x02000000u | 24285], kardia, false);
        Probe([0x05000000u | 7568], 0, false);
    }
}
