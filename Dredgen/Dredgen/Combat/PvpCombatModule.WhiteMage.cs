using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using Whm = LocalToolkit.PvpWhiteMagePolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpWhiteMageCast whiteCast = new();
    private readonly PvpHealingTiming healingTiming = new();
    private long nextWhiteCastTrace;

    private void SampleWhiteMage(long now)
    {
        if (completed || !client.IsLoggedIn || !client.IsPvP || !InPvp() || !Preferences.Current.PvpWhiteMageStableCast ||
            !RotationEnabled && Mode is not (PvpControlMode.OneKey or PvpControlMode.Recommend) ||
            objects.LocalPlayer is not { Address: not 0, IsDead: false, CurrentHp: > 0, ClassJob.RowId: Whm.Job } player)
        {
            if (whiteCast.Active) whiteCast.Reset();
            return;
        }

        whiteCast.Sample(now, player.EntityId, client.TerritoryType, player.Position, !SummonerStationary());
        if (!whiteCast.Tracking || ActionManager.Addresses.Instance.Value == 0) return;
        var manager = ActionManager.Instance();
        if (manager == null) return;
        var stopped = whiteCast.Observe(now, manager->LastUsedActionSequence,
            manager->CastActionType == ActionType.Action ? manager->CastActionId : 0,
            manager->CastTimeTotal - manager->CastTimeElapsed);
        if (stopped != 0)
            log.Information("[白魔循环] 技能 {Action} 读条提前结束并观察到位移，短暂延长该技能的站定检查。游戏回执另计。", stopped);
    }

    private bool WhiteMageCastReady(uint action, long now)
    {
        var instant = HasCastProc(action, out var adjusted, out var proc, out _);
        var ready = whiteCast.Ready(action, now, SummonerStationary(), Preferences.Current.PvpWhiteMageStableCast, instant);
        // Preserve the legacy readiness rules for a manual combo key and the preview.
        if (!AutomaticOffense) instant = adjusted == 0;
        if (action == Whm.Cure && AutomaticOffense && now >= nextWhiteCastTrace &&
            Preferences.Current.PvpOffenseDiagnostics)
        {
            nextWhiteCastTrace = now + 2200;
            var row = data.GetExcelSheet<Skill>().GetRowOrDefault(action);
            log.Information("[白魔循环] 救疗候选，表内 {Base} 毫秒，调整 {Adjusted} 毫秒，触发 {Proc}，瞬发 {Instant}，站定 {Still} 毫秒，允许 {Ready}。候选不计请求。",
                (row?.Cast100ms ?? 0) * 100, adjusted, proc, instant, whiteCast.StillMs, ready);
        }
        if (ready) return true;
        if (statsOwner != 0 && !previewing) diagnostics.WhiteMageHold(now, false);
        return false;
    }

    private bool AwaitCoveredHeal(IPlayerCharacter player, long now, bool danger)
    {
        if (!FocusCurrent(now) || player.ClassJob.RowId != Whm.Job || player.EntityId != statsOwner ||
            client.TerritoryType != statsZone || !healingTiming.Reserve(now, focusSample, danger) ||
            player.StatusList.Any(s => s.StatusId == Whm.Mech)) return false;
        var center = healingTiming.Center;
        if (center != player.GameObjectId)
        {
            if (objects.SearchById(center) is not IPlayerCharacter
                { IsDead: false, CurrentHp: > 0, Address: not 0, IsTargetable: true } ally ||
                !InParty(ally) || data.GetExcelSheet<Skill>().GetRowOrDefault(Whm.CureArea) is not { } area ||
                !healingTiming.InRange(player.Position, ally.Position, area.EffectRange) ||
                !GroundLineClear(ally.Position, player.Position)) return false;
        }
        TraceFocus(now, $"职业治疗 #{healingTiming.Sequence} 已确认 {now - healingTiming.ConfirmedAt} 毫秒，仍覆盖本人，暂缓最后一次自愈并复查。", budget: true);
        return true;
    }

    private bool WhiteMageCanTransform(IBattleChara enemy, ReadOnlySpan<uint> effects, long now)
    {
        if (!Preferences.Current.PvpWhiteMageMiracle) return false;
        if (Whm.CanTransform(enemy is IPlayerCharacter, effects)) return true;
        if (statsOwner != 0 && !previewing) diagnostics.WhiteMageHold(now, true);
        return false;
    }

    private bool WhiteMageReady(Plan plan)
    {
        var id = plan.Action;
        var now = Environment.TickCount64;
        if (Whm.HardCast(id) && !WhiteMageCastReady(id, now)) return false;
        if (id == Whm.Miracle)
        {
            if (plan.Enemy != plan.Target || objects.SearchById(plan.Target) is not IPlayerCharacter
                { IsDead: false, CurrentHp: > 0, IsTargetable: true, Address: not 0 } pc) return false;
            Span<uint> effects = stackalloc uint[64];
            if (!WhiteMageCanTransform(pc, effects[..CopyEnemyStatuses(pc, effects)], now)) return false;
        }
        return true;
    }

    // A friendly retry is keyed by the actual patient, never by an enemy from
    // the combat plan. No sight rejection on one ally can block another ally.
    private bool WhiteMageAidReady(IPlayerCharacter player, IPlayerCharacter ally, Skill row) =>
        !ally.StatusList.Any(s => s.StatusId == Whm.Mech) &&
        !WaitForTarget(player, ally, row.Range, Environment.TickCount64);

    private bool PrepareWhiteMageAid(Skill row, ulong target, out PvpTargetRetry.Aim aim)
    {
        aim = default;
        if (objects.LocalPlayer is not { Address: not 0, IsDead: false, ClassJob.RowId: Whm.Job } player)
            return false;
        var mine = target == player.GameObjectId;
        var ally = mine ? player : objects.SearchById(target) as IPlayerCharacter;
        if (ally == null || ally.GameObjectId != target ||
            (mine ? !row.CanTargetSelf || !WhiteMageAidReady(player, ally, row) : !CanAid(player, ally, row)) ||
            row.RowId == Whm.Cure && ally.CurrentHp >= ally.MaxHp ||
            row.RowId == Whm.Aquaveil && ally.StatusList.Any(s => s.StatusId == 3086)) return false;
        aim = new(target, row.Range, Edge(player, ally), player.Position, ally.Position);
        return true;
    }
}
