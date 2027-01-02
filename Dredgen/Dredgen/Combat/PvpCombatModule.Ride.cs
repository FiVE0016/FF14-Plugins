using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpMountProtection ride = new();
    private readonly PvpMountQueue mountQueue = new();
    private sealed record MountEffect(uint Owner, uint Id, uint Sequence, long At);
    private MountEffect? mountEffect;
    private uint rideOwner;
    private long nextRideInputLog, nextDismountLog, nextRideQueueLog, boardedAt;
    private bool directAutomatic;
    private bool ProtectRide => Preferences.Current.PvpMountProtection;

    internal static string? ActionOwner(ActionType type, uint id)
    {
#if JOURNAL
        return PluginActionScope.Match((uint)type, id);
#else
        return null;
#endif
    }

    internal static bool RideAction(ActionType type, uint id) => type switch
    {
        ActionType.Mount => id != 0,
        ActionType.GeneralAction => id is MountRoulette or 24 or 23,
        ActionType.Action => id == 4,
        _ => false,
    };

    private void ResetRide()
    {
        ride.Reset();
        mountQueue.Reset();
        rideOwner = 0;
        nextRideInputLog = nextDismountLog = nextRideQueueLog = boardedAt = 0;
        Interlocked.Exchange(ref mountEffect, null);
    }

    // This runs inside the native hook, even for manually selected mounts
    // when automatic mounting is disabled. Preserve the original return value.
    internal void RideInput(ActionType type, uint id, bool? result, ushort before, ActionManager* manager)
    {
        if (!ProtectRide || disposed || manager == null) return;
        var now = Environment.TickCount64;
        var dismount = type == ActionType.GeneralAction && id == 23;
        var after = manager->LastUsedActionSequence;
        ride.Request(now, dismount, result == true || result.HasValue && after != before);
        ref var nextLog = ref (dismount ? ref nextDismountLog : ref nextRideInputLog);
        if (!result.HasValue || !Preferences.Current.PvpMountDiagnostics || now < nextLog && before == after) return;
        nextLog = now + 350;
        log.Information("[骑乘保护] {Origin} {Type} {Id}，本地返回 {Accepted}，请求序号 {Sequence}，原生排队 {Queued}。{Queue}。",
            ActionOwner(type, id) ?? (submitting ? "德瑞捷自动提交" : "手动或外部输入"),
            dismount ? "跳下" : type.ToString(), id, result.Value,
            before == after ? "未变化" : after.ToString(), manager->ActionQueued, mountQueue.Inspect(pi, now).ToString());
    }

    // Called by the existing effect listener, potentially off the game thread.
    internal void ObserveMountEffect(uint owner, uint id, uint sequence)
    {
        if (owner != 0 && owner == statsOwner)
            Interlocked.Exchange(ref mountEffect, new(owner, id, sequence, Environment.TickCount64));
    }

    private PvpMountProtection.Sample ReadRide(ActionManager* manager, uint mount)
    {
        var queued = manager != null && manager->ActionQueued && RideAction(manager->QueuedActionType, manager->QueuedActionId);
        var casting = Mounting || manager != null && manager->CastTimeTotal > manager->CastTimeElapsed &&
            (manager->CastSpellId == 4 || RideAction(manager->CastActionType, manager->CastActionId));
        return new(mount != 0 || condition[ConditionFlag.Mounted] ||
            condition[ConditionFlag.MountImmobile], condition[ConditionFlag.RidingPillion],
            condition[ConditionFlag.OperatingSiegeMachine], condition[ConditionFlag.PilotingMech],
            queued, casting, condition[ConditionFlag.MountOrOrnamentTransition]);
    }

    // Re-sample every frame, including between normal rotation polls.
    private void RefreshRide(long now)
    {
        if (!ProtectRide || !client.IsLoggedIn || !client.IsPvP || completed || client.TerritoryType == 0 ||
            condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
        {
            if (rideOwner != 0 || ride.Protected) ResetRide();
            return;
        }
        // A temporarily missing actor while the model is being replaced is not a dismount.
        if (objects.LocalPlayer is not { Address: not 0 } player) return;
        if (player.IsDead || player.CurrentHp == 0)
        {
            if (rideOwner != 0 || ride.Protected) ResetRide();
            return;
        }
        if (rideOwner != 0 && player.EntityId != rideOwner) ResetRide();
        rideOwner = player.EntityId;
        var manager = ActionManager.Addresses.Instance.Value != 0 ? ActionManager.Instance() : null;
        if (Interlocked.Exchange(ref mountEffect, null) is { } effect && effect.Owner == rideOwner &&
            now - effect.At is >= -50 and <= 1500)
        {
            ride.Effect(effect.At);
            if (Preferences.Current.PvpMountDiagnostics)
                log.Information("[骑乘保护] 收到坐骑动作效果 {Id}，请求序号 {Sequence}，另行核对角色骑乘状态。",
                    effect.Id, effect.Sequence);
        }
        var mount = ((Character*)player.Address)->Mount.MountId;
        var sample = ReadRide(manager, mount);
        var before = ride.Current;
        var riding = ride.Riding;
        var phase = ride.Observe(now, sample);
        if (statsOwner == player.EntityId)
            diagnostics.Mount.Observe(now, sample.Mounted && !sample.Passenger && !sample.Siege && !sample.Mech,
                player.CurrentHp);
        if (phase == before) return;
        if (!riding && ride.Riding) boardedAt = now;
        var duration = riding && !ride.Riding && boardedAt != 0 ? now - boardedAt : 0;
        if (riding && !ride.Riding) boardedAt = 0;
        if (Preferences.Current.PvpMountDiagnostics)
            log.Information("[骑乘保护] {State}，坐骑编号 {Id}，{Wait}。{Queue}。{Duration}",
                PvpMountProtection.Describe(phase), mount, ride.Protected ? "暂停自动技能" : "恢复常规检查",
                mountQueue.Inspect(pi, now).ToString(), duration > 0 ? $"观察到骑乘约 {duration} 毫秒。" : "");
    }

    // The hooks pass manual/foreign skills through unmodified during travel.
    internal bool LeaveRideInputAlone(ActionManager* manager)
    {
        if (submitting || !ProtectRide) return false;
        if (ride.Protected) return true;
        return ReadRide(manager, RiddenMount) != default;
    }

    // Recheck at the last boundary of every automatic path (including ground
    // placement, dash, self-heals and fallback skills). No submission means
    // no attempt, no fictitious rejection and no queue mutation.
    private bool TravelAllowsSubmission(ActionManager* manager, uint action, bool mounting = false)
    {
        directAutomatic = false;
        if (mounting && (pressed || previewing) || manager->ActionQueued || !InPvp() || completed ||
            ProtectRide && (ride.Protected || ReadRide(manager, RiddenMount) != default)) return false;
        // Action queues also exist in Crystal Conflict and the Wolves' Den.
        // A locally chosen action must not be appended to another plugin's manual queue.

        var now = Environment.TickCount64;
        var external = mountQueue.Inspect(pi, now);
        var sage = !mounting && external.ManualCount > 0 &&
            PvpSagePolicy.Active(InPvpFight, Driving, CurrentJob) &&
            IsPveAction(PvpSagePolicy.PveKardia) && IsPveAction(PvpSagePolicy.PveEsuna);
        if (external.MustWait(mounting, sage))
        {
            diagnostics.Wait(RotationCheck.Queue);
            state = "等待 BossMod Reborn 技能队列处理完毕。";
            if (Preferences.Current.PvpMountDiagnostics && now >= nextRideQueueLog)
            {
                nextRideQueueLog = now + 3000;
                log.Information("[骑乘保护] 暂缓{Operation}，保留原队列。{Queue}。",
                    mounting ? "自动骑乘" : "自动技能", external.ToString());
            }
            return false;
        }
        if (sage && !previewing && ++diagnostics.SageQueuePasses == 1)
            log.Information("[贤者循环] 首次确认队列仅含当前不可用的 PvE 心关或康复。保留队列，继续检查自动技能。{Queue}。",
                external.ToString());
        if (!AuthorizeControl(action)) return false;
        directAutomatic = !mounting && (external.ManualEnabled || pressed);
        return true;
    }

    // Reborn 7.5.8.39 and .40 queue ordinary UseAction(None) requests and return
    // false even on insertion. For our already validated and resolved actions
    // use the same direct execution path as Reborn's ExecuteAction. Never
    // inject an automatic spell into the queue reserved for manual input.
    private bool SendAutomatic(ActionManager* manager, uint action, ulong target)
    {
        if (!directAutomatic) return SendRotationAction(manager, ActionType.Action, action, target);
        if (ActionManager.MemberFunctionPointers.UseActionLocation == null ||
            ActionManager.MemberFunctionPointers.GetExtraParamForSummonAction == null) return false;
        var point = Vector3.Zero;
        var extra = ActionManager.GetExtraParamForSummonAction(action);
        return SendRotationAction(manager, ActionType.Action, action, target, &point, extra);
    }

    // Restrict provenance to the native call itself. A one-key request and
    // the user's assisted dash must not acquire the automatic rotation tag.
    private bool SendRotationAction(ActionManager* manager, ActionType type, uint id, ulong target,
        Vector3* point = null, uint extra = 0)
    {
        // Recheck at dispatch for both targeted and ground requests. Direct
        // hotbar input never goes through this plugin submission path.
        if (type == ActionType.Action && !Preferences.Current.PvpAutoLimit &&
            (PvpAllLimits.IsLimit(id) || PvpAllLimits.IsLimit(manager->GetAdjustedActionId(id)))) return false;
        bool Send() => point == null ? manager->UseAction(type, id, target) :
            manager->UseActionLocation(type, id, target, point, extra, 0);
#if JOURNAL
        if (submitting && !pressed)
        {
            using var scope = PluginActionScope.Enter((uint)type, id);
            return Send();
        }
#endif
        return Send();
    }
}
