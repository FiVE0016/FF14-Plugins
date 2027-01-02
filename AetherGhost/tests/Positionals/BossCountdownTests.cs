using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

internal static class BossCountdownTests
{
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;

    // Inspect the planned callbacks only. Never install the Harmony patches.
    internal static void CheckHooks(Assembly boss, IList callbacks, Action<bool, string> check)
    {
        var patchType = callbacks.GetType().GenericTypeArguments[0];
        var target = patchType.GetFields(Instance).Single(field => field.FieldType == typeof(MethodBase));
        var callback = patchType.GetFields(Instance).Single(field => field.FieldType == typeof(MethodInfo));
        var methods = callbacks.Cast<object>().ToDictionary(item => ((MethodInfo)callback.GetValue(item)!).Name,
            item => (MethodBase)target.GetValue(item)!);
        var desired = boss.GetType("BossMod.AutoAutosTweak", true)!
            .GetMethod("GetDesiredState", Instance, [typeof(bool), typeof(ulong)]);
        check(methods.Count == 4 && methods["PauseBossHints"].Name == "Execute" &&
            methods["PauseBossQueue"].Name == "FindBest" && methods["PauseBossExecution"].Name == "ExecuteAction" &&
            methods["GuardAutoAttack"] == desired && desired?.ReturnType == typeof(bool),
            $"{boss.GetName().Name} bind movement, queue, execution and independent auto-attack control");
    }

    internal static void Run(Assembly boss, Assembly toolkit, Action<bool, string> check)
    {
        var name = boss.GetName().Name;
        var reborn = name == "BossModReborn";
        Type B(string type) => boss.GetType("BossMod." + type, true)!;
        var adapter = toolkit.GetType("LocalToolkit.SheathedAutomationAdapters", true)!;
        var suppress = adapter.GetMethod("ShouldSuppressAutoAttack", Static)!
            .CreateDelegate<Func<bool, bool, bool>>();
        var keep = adapter.GetMethod("CanKeepEntry", Static)!
            .CreateDelegate<Func<bool, uint, Func<uint, bool>, bool>>();
        if (!reborn) // Reborn's existing AI fixture checks the same callbacks when it binds the adapter.
        {
            var patch = toolkit.GetType("LocalToolkit.TargetHarmonyPatch", true)!;
            var callbacks = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(patch))!;
            var owner = RuntimeHelpers.GetUninitializedObject(adapter);
            adapter.GetMethod("Bind", Instance)!.Invoke(owner, [name, boss, callbacks]);
            CheckHooks(boss, callbacks, check);
        }
        check(suppress(false, true) && !suppress(false, false),
            $"{name} prevent automatic attack startup only during the hold");
        check(!suppress(true, true) && !suppress(true, false),
            $"{name} leave the manual activation and already-active paths alone");

        // Use the plugin's own managed queue, never its action manager or game services.
        // The original constructor reads live configuration. Push only needs
        // the managed entry list, which we can supply in the isolated fixture.
        var queue = RuntimeHelpers.GetUninitializedObject(B("ActionQueue"));
        var storage = queue.GetType().GetField("Entries")!;
        var entries = (IList)Activator.CreateInstance(storage.FieldType)!;
        storage.SetValue(queue, entries);
        var push = queue.GetType().GetMethod("Push")!;
        var entry = B("ActionQueue+Entry");
        var action = B("ActionID");
        var manager = B("ActionManagerEx");
        check(manager.GetMethod("ExecuteAction", Instance, [action, typeof(ulong), typeof(Vector3)])?.ReturnType == typeof(bool)
            && manager.GetMethod("NormalizeActionForQueue", Instance, [action])?.ReturnType == action,
            $"{name} normalized execution action is the first parameter");
        check((reborn ? manager.GetField("AutoQueue")?.FieldType : manager.GetProperty("AutoQueue")?.PropertyType) == entry,
            $"{name} execution queue retains the manual marker");
        var member = toolkit.GetType("LocalToolkit.BossMember", true)!;
        Func<object, object?> Reader(Type owner, string key)
        {
            var reader = Activator.CreateInstance(member, Instance, null, [owner, key, reborn], null)!;
            return member.GetMethod("GetValue", Instance)!.CreateDelegate<Func<object, object?>>(reader);
        }
        var readAction = Reader(entry, "Action");
        var readManual = Reader(entry, "Manual");
        var readRaw = Reader(action, "Raw");
        const uint swiftcast = 7561;
        void Verify(uint raw, bool manual, bool forced, bool expected, string reason)
        {
            var id = Activator.CreateInstance(action, [raw]);
            object?[] args = reborn
                ? [id, null, 2000f, 60f, 0f, 0f, Vector3.Zero, null, manual, forced]
                : [id, null, 2000f, 60f, 0f, 0f, 0f, Vector3.Zero, null, manual, forced];
            push.Invoke(queue, args);
            var item = entries[entries.Count - 1]!;
            var actualManual = (bool)readManual(item)!;
            var actualRaw = (uint)readRaw(readAction(item)!)!;
            check(actualManual == manual && actualRaw == raw &&
                keep(actualManual, actualRaw, spell => spell == swiftcast) == expected, $"{name} {reason}");
        }
        Verify(0x01000000u | swiftcast, false, false, true, "permit an approved preparation spell");
        Verify(0x01000007, false, true, false, "force alone does not make an attack manual");
        Verify(0x01000007, true, false, true, "keep a manual attack");
        Verify(0x02000000u | swiftcast, false, false, false, "an item sharing the spell number stays blocked");
        Verify(0x05000001, true, false, true, "keep a manual general action");
        check(!keep(false, 0x01000000, _ => true) && !keep(false, 0, _ => true),
            $"{name} never approve the empty queue or spell zero");
        check(keep(false, 0x01023456, id => id == 0x23456),
            $"{name} retain all 24 bits of the spell number");
    }
}
