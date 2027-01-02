using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using CastProc = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.CastTimeProc;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpCastSafety castSafety = new();
    private long nextCastHoldLog, nextCastRequestLog, nextCastEndLog;
    private uint loggedCastSequence;

    // Game keys, recommendations and a one-key press keep their existing handling.
    private bool UseCastSafety => RotationEnabled && !pressed && !previewing &&
        Mode == PvpControlMode.Automatic && Preferences.Current.PvpCastSafety;

    // Include self-targeted offensive preparation and ground casts. Leave heals,
    // manual elixir and the two walking weaponskills on their existing paths.
    private static bool OffensiveCast(Skill row) => row.IsPvP &&
        PvpCastSafety.Tracked(row.RowId, row.Cast100ms * 100) &&
        (row.CanTargetHostile || row.RowId is >= 39200 and <= 39204 or 43252);

    private void SampleCastSafety(long now)
    {
        if (!UseCastSafety || completed || !InPvp() ||
            objects.LocalPlayer is not { IsDead: false, CurrentHp: > 0, Address: not 0 } player)
        {
            if (castSafety.Active) castSafety.Reset();
            loggedCastSequence = 0;
            return;
        }

        castSafety.Sample(now, player.EntityId, client.TerritoryType, player.ClassJob.RowId,
            player.Position, !SummonerStationary());
        if (castSafety.Pending == 0 || ActionManager.Addresses.Instance.Value == 0) return;
        var manager = ActionManager.Instance();
        if (manager == null) return;
        var ended = castSafety.Observe(now, manager->LastUsedActionSequence,
            manager->CastActionType == ActionType.Action ? manager->CastActionId : 0,
            manager->CastTimeTotal - manager->CastTimeElapsed);
        if (ended == 0 || now < nextCastEndLog || !Preferences.Current.PvpOffenseDiagnostics) return;
        nextCastEndLog = now + 1500;
        log.Information("[进攻·读条] 自动技能 {Action} 序号 {Sequence} 观察到读条提前结束，站定 {Still} 毫秒，仅对同一技能短暂退避，确认和伤害另计。",
            ended, castSafety.Sequence, castSafety.StillMs);
    }

    private bool CastPlanReady(Plan plan) =>
        !UseCastSafety || data.GetExcelSheet<Skill>().GetRowOrDefault(plan.Action) is not { } row ||
        !OffensiveCast(row) || CastReady(row, Environment.TickCount64);

    private bool CastReady(Skill row, long now)
    {
        var id = row.RowId;
        var instant = HasCastProc(id, out var adjusted, out var proc, out var sketch);
        var minimum = id switch
        {
            PvpWhiteMagePolicy.Glare when Preferences.Current.PvpWhiteMageStableCast => PvpWhiteMageCast.StableMs,
            _ when PvpSummonerPolicy.HasCast(id) => 250,
            _ => PvpCastSafety.StableMs
        };
        var reason = castSafety.Check(id, now, SummonerStationary(), instant, minimum);
        if (reason == PvpCastSafety.Reason.Ready) return true;
        if (statsOwner != 0 && id is PvpSagePolicy.Dosis or PvpSagePolicy.Pneuma)
            diagnostics.SageMoving(now);
        if (statsOwner != 0 && id == PvpWhiteMagePolicy.Glare)
            diagnostics.WhiteMageHold(now, false);
        if (Preferences.Current.PvpOffenseDiagnostics && now >= nextCastHoldLog)
        {
            nextCastHoldLog = now + 3000;
            var why = reason switch
            {
                PvpCastSafety.Reason.Moving => "移动中",
                PvpCastSafety.Reason.Settling => "站定不足",
                _ => "同技能退避"
            };
            log.Information("[进攻·读条] 自动候选 {Action} 暂缓（{Why}），表内 {Base} 毫秒，调整 {Adjusted} 毫秒，触发 {Proc}，速写 {Sketch}，站定 {Still} 毫秒。继续检查其他技能。",
                id, why, row.Cast100ms * 100, adjusted, proc, sketch, castSafety.StillMs);
        }
        return false;
    }

    private bool HasCastProc(uint id, out int adjusted, out CastProc proc, out bool sketch)
    {
        var applied = CastProc.None;
        adjusted = ActionManager.MemberFunctionPointers.GetAdjustedCastTime != null
            ? ActionManager.GetAdjustedCastTime(ActionType.Action, id, true, &applied) : -1;
        proc = applied;
        sketch = id is >= 39200 and <= 39204 && objects.LocalPlayer is { } player &&
            player.StatusList.Any(static s => s.StatusId == 4324);
        return PvpCastSafety.Instant(id, adjusted, applied != CastProc.None, sketch);
    }

    // Only called for a locally accepted numbered request. Replies are consumed
    // on the framework thread, never from the action-effect receiver.
    private void TrackCastSafety(long now, uint id, uint sequence)
    {
        if (!UseCastSafety || data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not { } row ||
            !OffensiveCast(row)) return;
        castSafety.Submitted(id, sequence, now);
        if (!Preferences.Current.PvpOffenseDiagnostics || now < nextCastRequestLog) return;
        nextCastRequestLog = now + 3000;
        loggedCastSequence = sequence;
        log.Information("[进攻·读条] 自动请求 {Action} 序号 {Sequence}，原始咏唱 {Ms} 毫秒，站定 {Still} 毫秒，等待游戏确认。",
            id, sequence, row.Cast100ms * 100, castSafety.StillMs);
    }

    private void ResolveCastSafety(PvpMatchStats.Reply reply)
    {
        if (!castSafety.Resolve(reply.At, reply.Action, reply.Sequence, reply.Error) ||
            loggedCastSequence != reply.Sequence || !Preferences.Current.PvpOffenseDiagnostics) return;
        loggedCastSequence = 0;
        log.Information("[进攻·读条] 技能 {Action} 序号 {Sequence}，{Result}，错误码 {Code}，伤害另计。",
            reply.Action, reply.Sequence, reply.Error == 0 ? "游戏确认" : "游戏拒绝", reply.Error);
    }
}
