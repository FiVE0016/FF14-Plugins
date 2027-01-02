using System.Reflection;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace LocalToolkit;

internal sealed partial class WrathTankTargetAdapter
{
    // Only Wrath's verified automatic Run scope may see a reserved charge.
    // The native cooldown, one-button combos and manual inputs stay untouched.
    internal Func<bool>? EvadeReserveAvailable { private get; set; }
    private bool WantsEvadeReserve => preferences.Current.SmartEvade && preferences.Current.EvadeReserveCharge;
    internal bool EvadeReserveReady => WantsEvadeReserve && AutomaticReserveReady && evadeChargePatch?.Installed == true;
    private TargetHarmonyPatch? evadeChargePatch;
    private FieldInfo? evadeOpener, evadeOpenerState;
    private bool evadeBindingFailed;
    private long nextEvadeReserveTrace;

    private void RefreshEvadeReserve(Assembly assembly)
    {
        if (!WantsEvadeReserve || !AutomaticReserveReady || evadeBindingFailed || evadeChargePatch != null) return;
        try
        {
            InstallEvadeReserve(assembly);
            log.Information("[智能位移避险] WrathCombo 已接入自动循环充能保留，固定起手与手动操作放行。");
        }
        catch (Exception error)
        {
            ReleaseEvadeReserve();
            evadeBindingFailed = true;
            WarnTankInvulnerability(error, "[智能位移避险] 充能保留不可用，沿用原循环。");
        }
    }

    private void InstallEvadeReserve(Assembly assembly)
    {
        // HasCharges and GetRemainingCharges share this getter. Suppressing only
        // the final ActionReady could leave a rotation selecting the same action.
        var cooldown = assembly.GetType("WrathCombo.Data.CooldownData", true)!;
        var getter = cooldown.GetProperty("RemainingCharges")!.GetMethod!;
        var opener = assembly.GetType("WrathCombo.CustomComboNS.WrathOpener", true)!;
        evadeOpener = opener.GetField("currentOpener", BindingFlags.NonPublic | BindingFlags.Static);
        evadeOpenerState = opener.GetField("currentState", BindingFlags.NonPublic | BindingFlags.Instance);
        if (getter.ReturnType != typeof(uint) || cooldown.GetField("ActionID")?.FieldType != typeof(uint) ||
            evadeOpener?.FieldType != opener || evadeOpenerState?.FieldType.IsEnum != true ||
            !Enum.IsDefined(evadeOpenerState.FieldType, "OpenerReady") ||
            PluginCompatibility.Fingerprint(getter) != "3A8ED120336775395D50A9620093CF5D596918C46EE7C99BF2E012B8362D0A37")
            throw new InvalidOperationException("WrathCombo 充能或固定起手接口发生变化。");
        evadeChargePatch = new(getter, TankCallback(nameof(ReserveWrathEvadeCharge)), "local.localtoolkit.wrath-evade");
        evadeChargePatch.InstallPostfix();
    }

    private void ReleaseEvadeReserve()
    {
        var patch = evadeChargePatch;
        evadeChargePatch = null;
        evadeOpener = evadeOpenerState = null;
        evadeBindingFailed = false;
        nextEvadeReserveTrace = 0;
        try { patch?.Remove(); }
        catch (Exception error) { WarnTankInvulnerability(error, "[智能位移避险] 卸载充能保留接口失败。"); }
    }

    private static void ReserveWrathEvadeCharge(uint ___ActionID, ref uint __result)
    {
        if (__result == 1 && automaticReserveOwner?.ShouldReserveEvade(___ActionID) == true) __result = 0;
    }

    private unsafe bool ShouldReserveEvade(uint action)
    {
        try
        {
            if (evadeChargePatch == null || EvadeJobs.ChargesAt(action, 100) < 2 || !EvadeReserveReady ||
                !condition[ConditionFlag.InCombat] || condition[ConditionFlag.Mounted] ||
                objects.LocalPlayer is not { IsDead: false, ClassJob.IsValid: true } player ||
                !EvadeReserveCandidate(player.ClassJob.RowId, player.Level, action) ||
                EvadeReserveAvailable?.Invoke() != true) return false;

            // CurrentState computes InOpener from the underlying OpenerReady field
            // and also evaluates opener actions. Read the field to avoid recursion.
            if (evadeOpener!.GetValue(null) is { } opener &&
                evadeOpenerState!.GetValue(opener)?.ToString() is "OpenerReady" or "InOpener") return false;
            if (ActionManager.MemberFunctionPointers.GetMaxCharges == null ||
                ActionManager.MemberFunctionPointers.GetCurrentCharges == null) return false;
            var manager = ActionManager.Instance();
            if (manager == null) return false;
            var maximum = ActionManager.GetMaxCharges(action, player.Level);
            if (maximum <= 1 || manager->GetCurrentCharges(action) != 1 ||
                EvadeJobs.CanSpend(1, maximum, true)) return false;
            var now = Environment.TickCount64;
            if (now >= nextEvadeReserveTrace)
            {
                nextEvadeReserveTrace = now + 10000;
                log.Information("[智能位移避险] WrathCombo 自动循环保留技能 {Action} 最后一层充能（1/{Max}）。", action, maximum);
            }
            return true;
        }
        catch (Exception error)
        {
            WarnTankInvulnerability(error, "[智能位移避险] 无法确认剩余充能，沿用原循环。");
            return false;
        }
    }

    internal static bool EvadeReserveCandidate(uint job, byte level, uint action)
    {
        // Engagement shares Displacement's recast without itself causing movement.
        if (EvadeJobs.ChargesAt(action, level) < 2) return false;
        foreach (var skill in EvadeJobs.For(job))
            if (skill.Id == (action == 16527 ? 7515 : action)) return true;
        return false;
    }
}
