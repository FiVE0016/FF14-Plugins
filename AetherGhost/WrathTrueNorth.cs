using System.Reflection;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;

namespace LocalToolkit;

internal sealed partial class WrathTankTargetAdapter
{
    private const uint TrueNorth = 7546, Vicewinder = 34620;
    private const string NorthOwner = "local.localtoolkit.wrath-north";
    internal MeleePositionalModule? Positionals { private get; set; }
    private bool WantsNorth => Positionals?.Enabled == true;
    private NorthBindings? north;
    private bool northFailed, reviewingCoil;
    private long northTraceAt;
    private DeferredNorth deferred;

    // Bind the exact controller used for validation. An unknown revision keeps
    // its own rotation, independently of tank and movement charge protection.
    private sealed class NorthBindings
    {
        internal readonly Func<IBattleChara?> Target;
        internal readonly Func<float> Remaining, Lock;
        internal readonly Func<bool> Rear, Flank;
        internal readonly Func<uint, uint> Charges;
        internal readonly Func<uint, ulong, float, bool> UsedOn;
        internal readonly Func<IGameObject?, bool> InRange;
        internal readonly Func<bool, bool, int, uint> CheckVicewinder;
        internal readonly TargetHarmonyPatch[] Patches;
        private readonly FieldInfo opener, state;
        internal bool InOpener => opener.GetValue(null) is { } current &&
            state.GetValue(current)?.ToString() is "OpenerReady" or "InOpener";

        internal NorthBindings(Assembly assembly)
        {
            if (assembly.GetName().Name != "WrathCombo" || assembly.ManifestModule.ModuleVersionId != SupportedTankTargetModule)
                throw new InvalidOperationException("未验证当前 WrathCombo 版本的真北判断。");
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
            var type = assembly.GetType("WrathCombo.CustomComboNS.WrathOpener", true)!;
            opener = type.GetField("currentOpener", flags)!;
            state = type.GetField("currentState", BindingFlags.NonPublic | BindingFlags.Instance)!;
            if (opener.FieldType != type || !Enum.IsDefined(state.FieldType, "OpenerReady"))
                throw new InvalidOperationException("无法确认固定起手状态。");
            var functions = assembly.GetType(ComboFunctionsName, true)!;
            Target = functions.GetProperty("CurrentTarget")!.GetMethod!.CreateDelegate<Func<IBattleChara?>>();
            Remaining = functions.GetProperty("RemainingGCD")!.GetMethod!.CreateDelegate<Func<float>>();
            Lock = functions.GetProperty("AnimationLock")!.GetMethod!.CreateDelegate<Func<float>>();
            Rear = functions.GetMethod("OnTargetsRear", Type.EmptyTypes)!.CreateDelegate<Func<bool>>();
            Flank = functions.GetMethod("OnTargetsFlank", Type.EmptyTypes)!.CreateDelegate<Func<bool>>();
            Charges = functions.GetMethod("GetRemainingCharges", [typeof(uint)])!.CreateDelegate<Func<uint, uint>>();
            UsedOn = functions.GetMethod("JustUsedOn", [typeof(uint), typeof(ulong), typeof(float)])!
                .CreateDelegate<Func<uint, ulong, float, bool>>();
            InRange = functions.GetMethod("InMeleeRange", [typeof(IGameObject)])!.CreateDelegate<Func<IGameObject?, bool>>();
            var role = assembly.GetType("WrathCombo.Combos.PvE.RoleActions+Melee", true)!;
            var viper = assembly.GetType("WrathCombo.Combos.PvE.VPR", true)!;
            var start = viper.GetMethod("DoVicewinder", flags, [typeof(bool), typeof(bool), typeof(int)])!;
            var combo = viper.GetMethod("UseVicewinderCombo", flags, [typeof(uint).MakeByRefType(), typeof(bool), typeof(bool)])!;
            CheckVicewinder = start.CreateDelegate<Func<bool, bool, int, uint>>();
            Patches = [
                new(role.GetMethod("CanTrueNorth", Type.EmptyTypes)!, TankCallback(nameof(DeferAutomaticNorth)), NorthOwner),
                new(combo, TankCallback(nameof(CheckCoilNorth)), NorthOwner),
                new(start, TankCallback(nameof(DelayVicewinderNorth)), NorthOwner),
            ];
        }

        internal bool Aligned(MeleeSide side) => side == MeleeSide.Rear ? Rear() : Flank();
    }

    private void RefreshNorth(Assembly assembly)
    {
        if (!WantsNorth || !AutomaticReserveReady || northFailed || north != null) return;
        try
        {
            var bindings = new NorthBindings(assembly);
            try { foreach (var patch in bindings.Patches) patch.InstallPostfix(); }
            catch { UnpatchNorth(bindings); throw; }
            north = bindings;
            log.Information("[近战身位] 真北已联动自动走位，按实际盘蛇身位复核。");
        }
        catch (Exception error)
        {
            ReleaseNorth();
            northFailed = true;
            WarnTankInvulnerability(error, "[近战身位] 真北接口不可用，沿用原循环。");
        }
    }

    private void UnpatchNorth(NorthBindings bindings)
    {
        foreach (var patch in bindings.Patches.Reverse())
            try { patch.Remove(); }
            catch (Exception error) { WarnTankInvulnerability(error, "[近战身位] 解除真北联动失败。"); }
    }

    private void ReleaseNorth()
    {
        var previous = north;
        north = null;
        deferred = default;
        northFailed = reviewingCoil = false;
        if (previous != null) UnpatchNorth(previous);
    }

    private bool NorthActive => WantsNorth && AutomaticReserveReady && true &&
        condition[ConditionFlag.InCombat] && !condition[ConditionFlag.Mounted] &&
        !automationPaused() && !reviewingCoil && north?.InOpener == false;

    // Only delay an imminent miss while a second decision will still fit
    // inside Wrath's own delayed weave window. No artificial cooldown.
    private static void DeferAutomaticNorth(ref bool __result)
    {
        if (!__result || automaticReserveOwner is not { north: { } b } owner) return;
        try
        {
            if (owner.NorthActive && b.Target() is { } enemy &&
                owner.Positionals!.ImminentSide(enemy) is { } side && !b.Aligned(side) &&
                NorthTiming.CanWait(b.Remaining(), b.Lock()) && owner.Positionals.CanWalkForTrueNorth(enemy))
                __result = false;
        }
        catch (Exception error) { owner.WarnTankInvulnerability(error, "[近战身位] 保留原真北判断。"); }
    }

    // Wrath selected True North instead of the non-directional starter.
    // Keep this permission only for its own follow-up, never for a new target.
    private static void DelayVicewinderNorth(bool __0, bool __1, int __2, ref uint __result)
    {
        if (__result != TrueNorth || automaticReserveOwner is not { north: { } b } owner) return;
        try
        {
            if (!owner.NorthActive || b.Target() is not { } enemy ||
                !owner.Positionals!.CanWalkForTrueNorth(enemy) || owner.objects.LocalPlayer is not { } player) return;
            owner.deferred = new(player.GameObjectId, enemy.GameObjectId, owner.client.TerritoryType,
                Environment.TickCount64, __0, __1, __2);
            __result = Vicewinder;
            owner.TraceNorth("可自动走位，强碎灵蛇前暂缓真北。");
        }
        catch (Exception error) { owner.WarnTankInvulnerability(error, "[近战身位] 无法复核强碎灵蛇的真北。"); }
    }

    private static void CheckCoilNorth(ref uint __0, bool __result)
    {
        if (!__result || __0 is not (34621 or 34622) || automaticReserveOwner is not { north: { } b } owner) return;
        try
        {
            var pending = owner.deferred;
            if (pending.Player == 0 || !owner.NorthActive ||
                owner.objects.LocalPlayer is not { IsDead: false, ClassJob.RowId: 41 } player ||
                !MeleeHint.EnabledJob(41, owner.preferences.Current.MeleePositionalJobs) ||
                b.Target() is not { IsTargetable: true, IsDead: false } enemy ||
                !pending.Matches(player.GameObjectId, enemy.GameObjectId, owner.client.TerritoryType, Environment.TickCount64) ||
                !b.UsedOn(Vicewinder, enemy.GameObjectId, 10f) || !b.InRange(enemy)) return;
            var side = __0 == 34621 ? MeleeSide.Flank : MeleeSide.Rear;
            if (b.Aligned(side) || b.Charges(TrueNorth) <= pending.Reserve) return;

            // Ask Wrath again for its actual enablement, target, buff, cooldown,
            // animation lock and weave count. The review cannot defer itself.
            owner.reviewingCoil = true;
            uint choice;
            try { choice = b.CheckVicewinder(pending.Simple, pending.Dynamic, pending.Reserve); }
            finally { owner.reviewingCoil = false; }
            if (choice != TrueNorth || NorthTiming.CanWait(b.Remaining(), b.Lock()) &&
                owner.Positionals!.CanWalkForTrueNorth(enemy)) return;
            __0 = TrueNorth;
            owner.TraceNorth("盘蛇仍未满足身位，已将真北交回自动循环。");
        }
        catch (Exception error) { owner.WarnTankInvulnerability(error, "[近战身位] 保留原盘蛇动作。"); }
    }

    private void TraceNorth(string reason)
    {
        var now = Environment.TickCount64;
        if (now < northTraceAt) return;
        northTraceAt = now + 1_000;
        log.Information("[近战身位] {Reason}", reason);
    }
}
