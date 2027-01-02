using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace LocalToolkit;

internal sealed partial class RaiseWrath
{
    internal Func<bool>? BlockAutoRaise { get; set; }
    internal RaiseExecution? Execution { get; set; }
    internal static bool InRotation => automatic;

    private static DynamicMethod DispatchTranspiler(MethodBase original)
    {
        var instruction = TargetHarmonyPatch.GetAssembly().GetType("HarmonyLib.CodeInstruction", true)!;
        var sequence = typeof(IEnumerable<>).MakeGenericType(instruction);
        var method = new DynamicMethod("CoordinateWrathRaise", sequence, [sequence, typeof(ILGenerator)],
            typeof(RaiseWrath).Module, skipVisibility: true);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, Callback(nameof(RewriteDispatch)));
        ReloadBridge.RedirectCalls(il);
        il.Emit(OpCodes.Castclass, sequence);
        il.Emit(OpCodes.Ret);
        return method;
    }

    // RezParty does its own candidate filtering before choosing between seven
    // UseAction sites. At the Swiftcast sites the target has already become E0000000.
    // Read the spell and the winning candidate just once, after FindFirst succeeded.
    private static IEnumerable RewriteDispatch(IEnumerable instructions, ILGenerator generator)
    {
        var code = new WrathTankTargetAdapter.TankTargetInstructions(instructions);
        var list = code.List.Cast<object>().ToArray();
        var i = Array.FindIndex(list, x => code.Calls(x, "WrathCombo.Extensions.ListExtensions", "FindFirst"));
        if (i < 1 || i + 4 >= list.Length || !code.UsesLocal(list[i - 1], OpCodes.Ldloca_S, 5) ||
            code.GetOpcode(list[i + 1]) != OpCodes.Brfalse || code.GetOpcode(list[i + 2]) != OpCodes.Ldloc_0 ||
            code.GetOperand(list[i + 3]) is not FieldInfo { Name: "resSpell", FieldType.Name: "UInt32" } spell ||
            code.GetOperand(list.First(x => code.CallsVirtual(x,
                "WrathCombo.CustomComboNS.Functions.WrathPartyMember", "get_BattleChara"))) is not MethodInfo get ||
            get.ReturnType != typeof(IBattleChara) ||
            list.Count(x => code.Calls(x, typeof(ActionManager).FullName!, "UseAction")) != 7)
            throw new NotSupportedException("WrathCombo 复活候选接口已更改。");

        var where = Array.FindLastIndex(list, i, x => code.Calls(x, "System.Linq.Enumerable", "Where"));
        if (where < 1 || code.GetOperand(list[where]) is not MethodInfo filter ||
            filter.GetGenericArguments() is not [var candidate] || candidate != get.DeclaringType)
            throw new NotSupportedException("WrathCombo 复活候选序列已更改。");
        // Filter lazily, AFTER CheckRezTarget, so an obstructed first candidate
        // does not starve another valid player. Preserve the original ordering.
        code.InsertBefore(list[where + 1], [
            code.New(OpCodes.Ldloc_0), code.New(OpCodes.Ldfld, spell),
            code.New(OpCodes.Call, Callback(nameof(FilterCandidates)).MakeGenericMethod(candidate))]);

        // The original method can clear QueuedActionId even before the MP check.
        // Return before that write if the player already has an action queued.
        var resume = generator.DefineLabel();
        code.InsertBefore(list[0], [code.New(OpCodes.Call, Callback(nameof(KeepPlayerQueue))),
            code.New(OpCodes.Brfalse, resume), code.New(OpCodes.Ret)]);
        code.GetLabels(list[0]).Add(resume);
        var original = generator.DefineLabel();
        code.InsertBefore(list[i + 2], [
            code.New(OpCodes.Ldloc_0), code.New(OpCodes.Ldfld, spell),
            code.New(OpCodes.Ldloc_S, code.GetOperand(list[i - 1])), code.New(OpCodes.Callvirt, get),
            code.New(OpCodes.Call, Callback(nameof(DispatchSelected))),
            code.New(OpCodes.Brfalse, original), code.New(OpCodes.Ret)]);
        code.GetLabels(list[i + 2]).Add(original);
        return code.List;
    }

    private static IEnumerable<T> FilterCandidates<T>(IEnumerable<T> members, uint spell)
    {
        var owner = Volatile.Read(ref active);
        if (owner?.Execution is not { Automatic: true } guard ||
            owner.binding is not { } binding || !RaiseTargets.IsRaise(spell)) return members;
        return members.Where(member =>
        {
            try
            {
                return binding.BattleChara.GetValue(member) is IBattleChara ally &&
                    guard.Candidate(spell, ally.GameObjectId);
            }
            catch (Exception error) { owner.Warn(error); return false; }
        });
    }

    private static unsafe bool KeepPlayerQueue()
    {
        // This is the first instruction in RezParty, before its queue write, target
        // selection and Swiftcast preparation. Never disable Wrath's other stages.
        var owner = Volatile.Read(ref active);
        if (owner?.BlockAutoRaise?.Invoke() == true) return true;
        if (owner?.Execution is not { Automatic: true } guard) return false;
        var manager = ActionManager.Instance();
        if (manager == null || manager->ActionQueued || manager->QueuedActionId != 0) return true;
        try { return guard.SkipWrathRaise(manager); }
        catch (Exception error) { owner.Warn(error); return true; }
    }

    private static bool DispatchSelected(uint spell, IBattleChara? ally)
    {
        var owner = Volatile.Read(ref active);
        if (owner?.Execution is not { Automatic: true } guard || !RaiseTargets.IsRaise(spell)) return false;
        try
        {
            if (ally == null || owner.binding is not { } current || current.InPvP()) return true;
            var require = spell == 7523 || spell is not (29731 or 29734 or 41634 or 49070) && current.Rotation.RequireSwift;
            guard.Request(RaiseSource.Wrath, spell, ally.GameObjectId, true, require);
        }
        catch (Exception error) { owner.Warn(error); }
        return true;
    }
}
