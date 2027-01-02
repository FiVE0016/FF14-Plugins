using System.Diagnostics;
using Dalamud.Plugin;

namespace LocalToolkit.MovementCast;

internal static class AutomaticSource
{
    // Positive identification only. In particular, an action-replacement hook can run for
    // a player's hotbar press. Seeing a plugin somewhere on the stack is not sufficient.
    internal static string? Identify(IDalamudPluginInterface pi) => Inspect(pi, out _, out _);

    internal static string? Inspect(IDalamudPluginInterface pi, out bool programmatic, out bool bossInput)
    {
        programmatic = false;
        bossInput = false;
        var stack = new StackTrace(false);
        for (var i = 0; i < stack.FrameCount; i++)
        {
            var method = stack.GetFrame(i)?.GetMethod();
            var type = method?.DeclaringType;
            if (type?.FullName is not { } name || method == null) continue;
            if (name == "BossMod.ActionManagerEx" && method.Name == "UseActionDetour") bossInput = true;
            if (IsSubmitter(name, method.Name)) programmatic = true;
            if (Match(name, method.Name) is not { } source) continue;
            if (type.Assembly.GetName().Name != source) continue;
            // Match the actual loaded owner. A stale frame after a reload must never convert
            // a hotbar or macro request into an automatic one.
            try
            {
                return pi.GetPlugin(type.Assembly) is { IsLoaded: true } plugin && plugin.InternalName == source
                    ? source : null;
            }
            catch (Exception) { return null; }
        }
        return null;
    }

    // Calling UseAction from managed code does not prove the action is automatic,
    // but it is insufficient evidence to open another manual priority window.
    internal static bool IsSubmitter(string type, string method) => (type, method) switch
    {
        ("FFXIVClientStructs.FFXIV.Client.Game.ActionManager", "UseAction") => true,
        // Travel may enter ActionManager through a native Telepo call or an
        // inlined wrapper. These are submitters, never combat rotation sources.
        ("MappingTheRealm.RouteExecutor", "UpdateTeleport") => true,
        ("MappingTheRealm.MappingTheRealmCore" or "MappingTheRealm.WorldTravel.GameInterop.ClientStructsRuntime", "Teleport") => true,
        ("MappingTheRealm.Navigation.Movement.MotionDriver", "UseAction") => true,
        ("Sparrow.Drive", "TakeOff" or "TryGroundJump" or "SendJump") => true,
        ("Wayfinder.RideController", "Change" or "Mount" or "Dismount") => true,
        ("Wayfinder.AetheryteTravel", "TryTeleport") => true,
        ("Wayfinder.Plugin", "TryFieldSkill" or "SetFieldAttack") => true,
        ("BossMod.ActionManagerEx", "ExecuteAction" or "Update" or "FinishActionGather") => true,
        ("LocalToolkit.AutoPotionModule" or "LocalToolkit.CliffGuardModule" or "LocalToolkit.LethalTankGuard"
            or "LocalToolkit.PartySupport" or "LocalToolkit.PlayerUtilityModule" or "LocalToolkit.PveAutoAttack"
            or "LocalToolkit.TargetPriorityModule" or "LocalToolkit.WrathTankTargetAdapter"
            or "LocalToolkit.SmartEvadeModule", _) => true,
        _ => false,
    };

    private const string Wrath = "WrathCombo";
    private const string Quest = "Questionable";
    private const string Duty = "AutoDuty";

    internal static string? Match(string type, string method) => (type, method) switch
    {
        ("RotationSolver.Commands.RSCommands", "DoAction") => "RotationSolver",
        ("WrathCombo.AutoRotation.AutoRotationController", "Run" or "HandleTankbuster" or "HandleRaidwide" or "PreEmptiveHot" or "PreEmptiveShield" or "RezParty" or "CleanseParty" or "UpdateKardiaTarget") => Wrath,
        ("WrathCombo.AutoRotation.AutoRotationController+AutoRotationHelper", "ExecuteST" or "ExecuteAoE") => Wrath,
        ("Questionable.Controller.Steps.Interactions.ActionStep+UseOnObjectExecutor", "Start" or "Update") => Quest,
        ("Questionable.Controller.Steps.Interactions.ActionStep+UseMudraOnObjectExecutor", "Update") => Quest,
        ("Questionable.Controller.Steps.Interactions.ActionStep+TriggerStatusIfMissingExecutor", "Start") => Quest,
        ("Questionable.Controller.CombatModules.Mount128Module" or "Questionable.Controller.CombatModules.Mount147Module", "Update") => Quest,
        ("AutoDuty.Managers.ActionsManager+<>c__DisplayClass45_0", "<Action>b__1") => Duty,
        ("AutoDuty.Managers.ActionsManager+<>c", "<ForceAttack>b__16_0" or "<ForceAttack>b__16_2" or "<DutySpecificCode>b__58_17" or "<DutySpecificCode>b__58_23" or "<DutySpecificCode>b__58_29" or "<DutySpecificCode>b__58_33") => Duty,
        ("AutoDuty.Managers.ActionsManager", "PraeFrameworkUpdateMount") => Duty,
        _ => null
    };
}
