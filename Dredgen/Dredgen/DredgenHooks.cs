using System.Numerics;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace LocalToolkit;

// Own only the PvP part of the action pipeline. Each pass-through calls the
// next hook, so load order with the PvE coordinator does not matter.
internal sealed unsafe class DredgenHooks : IDisposable
{
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPluginLog log;
    private readonly PvpCombatModule combat;
    private readonly Hook<ActionManager.Delegates.UseAction> use;
    private readonly Hook<ActionManager.Delegates.UseActionLocation> location;
    private readonly Hook<ActionEffectHandler.Delegates.Receive> receive;
    private long manualGuardBlocks;
    private int rideDepth;
    private volatile bool active;

    internal DredgenHooks(IGameInteropProvider interop, IFramework framework, IClientState client,
        IPluginLog log, PvpCombatModule combat)
    {
        this.framework = framework;
        this.client = client;
        this.log = log;
        this.combat = combat;
        try
        {
            receive = interop.HookFromAddress<ActionEffectHandler.Delegates.Receive>(
                ActionEffectHandler.Addresses.Receive.Value, OnActionEffect);
            location = interop.HookFromAddress<ActionManager.Delegates.UseActionLocation>(
                ActionManager.Addresses.UseActionLocation.Value, UseAtLocation);
            use = interop.HookFromAddress<ActionManager.Delegates.UseAction>(
                ActionManager.Addresses.UseAction.Value, UseAction);
            receive.Enable();
            location.Enable();
            use.Enable();
            active = true;
        }
        catch
        {
            Release();
            throw;
        }
    }

    internal bool Ready => active && use.IsEnabled && location.IsEnabled && receive.IsEnabled;

    private bool IsPvpInput(ActionManager* self) =>
        active && self != null && framework.IsInFrameworkUpdateThread && client.IsLoggedIn && client.IsPvP;

    private void TraceRide(ActionManager* self, ActionType type, uint id, bool? result, ushort before)
    {
        try { combat.RideInput(type, id, result, before, self); }
        catch (Exception ex) { log.Debug("[PvP] 骑乘输入观察失败。{Error}", DiagnosticPrivacy.Error(ex)); }
    }

    private bool KeepNative(ActionManager* self)
    {
        try { return combat.LeaveRideInputAlone(self); }
        catch (Exception ex)
        {
            log.Debug("[PvP] 无法确认骑乘状态，按键原样放行。{Error}", DiagnosticPrivacy.Error(ex));
            return true;
        }
    }

    private bool UseAction(ActionManager* self, ActionType type, uint id, ulong target, uint extra,
        ActionManager.UseActionMode mode, uint combo, bool* area)
    {
        if (!IsPvpInput(self))
            return use.Original(self, type, id, target, extra, mode, combo, area);
        if (PvpCombatModule.RideAction(type, id))
        {
            var previous = self->LastUsedActionSequence;
            ++rideDepth;
            try
            {
                if (rideDepth == 1) TraceRide(self, type, id, null, previous);
                var result = use.Original(self, type, id, target, extra, mode, combo, area);
                if (rideDepth == 1) TraceRide(self, type, id, result, previous);
                return result;
            }
            finally { --rideDepth; }
        }
        if (type != ActionType.Action || KeepNative(self))
            return use.Original(self, type, id, target, extra, mode, combo, area);

        var observeEmpty = false;
        var deferred = false;
        // An exact synchronous match is not a hotbar press. Leave the normal
        // attack restrictions below intact, including dummy and duel checks.
        if (PvpCombatModule.ActionOwner(type, id) == null &&
            mode is ActionManager.UseActionMode.None or ActionManager.UseActionMode.Combo)
        {
            var dash = combat.RouteDashInput(self, id, ref target);
            if (dash is PvpCombatModule.DashInput.Placed or PvpCombatModule.DashInput.Refused)
            {
                // Ground placement already used the location path. Never send
                // the original button again or open its native target circle.
                if (area != null) *area = false;
                return dash == PvpCombatModule.DashInput.Placed;
            }
            if (dash == PvpCombatModule.DashInput.Other &&
                !combat.TryRoute(self, ref id, ref target, out observeEmpty, out deferred))
            {
                if (deferred) combat.ObserveDeferredInput(false);
                if (area != null) *area = false;
                return false;
            }
        }
        if (!combat.AllowManualAttack(self, id, target, mode, out _))
        {
            if (area != null) *area = false;
            return false;
        }
        var before = deferred ? self->LastUsedActionSequence : (ushort)0;
        var previousBlocks = manualGuardBlocks;
        var accepted = use.Original(self, type, id, target, extra, mode, combo, area);
        try
        {
            // A deliberate veto at execution is not a failed input from the game.
            if (deferred && (accepted || manualGuardBlocks == previousBlocks))
                combat.ObserveDeferredInput(accepted, id, self->LastUsedActionSequence != before && !self->ActionQueued);
            if (accepted && observeEmpty) combat.ObserveEmptyCast(id, false);
        }
        catch (Exception ex) { log.Debug("[PvP] 无法记录按键结果。{Error}", DiagnosticPrivacy.Error(ex)); }
        return accepted;
    }

    private bool UseAtLocation(ActionManager* self, ActionType type, uint id, ulong target,
        Vector3* pos, uint extra, byte flags)
    {
        if (!IsPvpInput(self) || rideDepth != 0)
            return location.Original(self, type, id, target, pos, extra, flags);
        if (PvpCombatModule.RideAction(type, id))
        {
            var previous = self->LastUsedActionSequence;
            TraceRide(self, type, id, null, previous);
            var mounted = location.Original(self, type, id, target, pos, extra, flags);
            TraceRide(self, type, id, mounted, previous);
            return mounted;
        }
        if (type != ActionType.Action || KeepNative(self))
            return location.Original(self, type, id, target, pos, extra, flags);

        var dash = PvpDisplacementCatalog.Get(id).IsMovement;
        var owner = PvpCombatModule.ActionOwner(type, id);
        if ((owner == null && dash && !combat.AllowDashExecution(self, id, target)) ||
            !combat.AllowManualAttack(self, id, target, null, out var victim))
        {
            ++manualGuardBlocks;
            return false;
        }
        var sequence = self->LastUsedActionSequence;
        var result = location.Original(self, type, id, target, pos, extra, flags);
        try
        {
            // A press or queue insertion does not prove that a request was sent.
            var after = self->LastUsedActionSequence;
            var sent = PvpManualGuardPolicy.Sent(result, sequence, after);
            if (result || after != sequence) combat.ObserveExternalAction(id, dash, sent, owner);
            if (owner == null && sent && victim != 0) combat.ObserveManualAttack(id, victim, after);
        }
        catch (Exception ex) { log.Debug("[PvP] 无法记录技能请求。{Error}", DiagnosticPrivacy.Error(ex)); }
        return result;
    }

    private void OnActionEffect(uint source, Character* caster, Vector3* position,
        ActionEffectHandler.Header* header, ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        receive.Original(source, caster, position, header, effects, targets);
        // This may run on a network thread. ObserveResult and QueueFocusHit
        // check the current match via volatile snapshots and retain only values.
        if (!active || header == null) return;
        if (PvpCombatModule.RideAction((ActionType)header->ActionType, header->ActionId) &&
            !(header->ActionType == (byte)ActionType.GeneralAction && header->ActionId == 23))
        {
            combat.ObserveMountEffect(source, header->ActionId, header->SourceSequence);
            return;
        }
        if (header->ActionType != (byte)ActionType.Action) return;
        try { combat.ObserveResult(source, header, effects, targets); }
        catch (Exception ex) { log.Debug("[PvP] 无法读取技能回执。{Error}", DiagnosticPrivacy.Error(ex)); }
        if (!combat.WatchingFocus || header->NumTargets != 1 || effects == null || targets == null) return;
        try
        {
            foreach (var effect in effects[0].Effects)
            {
                if (effect.Type is not (3 or 5 or 6) || effect.Value == 0) continue;
                combat.QueueFocusHit(source, targets[0].ObjectId, header->ActionId);
                break;
            }
        }
        catch (Exception ex) { log.Debug("[PvP] 无法读取本次伤害。{Error}", DiagnosticPrivacy.Error(ex)); }
    }

    private void Release()
    {
        // Also handles construction failures before all three fields are set.
        try { use?.Dispose(); }
        finally
        {
            try { location?.Dispose(); }
            finally { receive?.Dispose(); }
        }
    }

    public void Dispose()
    {
        if (!active) return;
        active = false;
        Release();
    }
}
