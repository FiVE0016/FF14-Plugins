using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Binding = LocalToolkit.BossRotationTargetAdapter.Bindings;

namespace LocalToolkit;

internal sealed partial class AoePositionModule
{
    private readonly RotationSolverLink rangeSolver = new(pi);
    private long nextRangeTrace, nextRangeRetry, nextRangeSummary;
    private readonly MeleeSoloTarget rangeSolo = new();
    internal void ClearRangeTarget(ulong id) => rangeSolo.ManualClear(id);
    internal void SelectRangeTarget(ulong id) => rangeSolo.ManualSelect(id);
    internal void ResetRangeTargets() => rangeSolo.Reset();
    private volatile string rangeStatus = "等待 PvE 交战。";
    internal string RangeStatus => !preferences.Current.MaintainCombatRange ? "射程维持未开启。" :
         Environment.TickCount64 - lastTick > 1000 ?
        "等待 BossMod 实时战斗接口。" : rangeStatus;

    private unsafe string EvaluateRange(object manager, Binding binding, long now)
    {
        if (!binding.Reborn) return "仅适用于 BossMod Reborn。";
        if (!client.IsLoggedIn || client.IsPvP || !condition[ConditionFlag.InCombat] ||
            condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
            condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.OccupiedInCutSceneEvent] ||
            condition[ConditionFlag.Mounted] || objects.LocalPlayer is not
                { IsDead: false, Address: not 0, ClassJob.IsValid: true } player)
            return "等待 PvE 交战。";
        if (CombatApproach.ManualMovement() || InputManager.IsAutoRunning()) manualUntil = now + 450;
        if (now < manualUntil || player.IsCasting || condition[ConditionFlag.Jumping] || condition[ConditionFlag.Jumping61])
            return "手动移动、跳跃或咏唱期间暂停。";
        if (priority.HasBorrowedTarget() || targets.SoftTarget != null)
            return "让出临时目标与队友支援。";
        var job = player.ClassJob.RowId;
        var inDuty = condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] ||
            condition[ConditionFlag.BoundByDuty95];
        var selected = targets.Target;
        var hard = selected?.GameObjectId ?? 0;
        var locked = priority.ManualCombatLock();
        var hit = priority.RecentCombatAttack(now, pursuit: inDuty);
        var proposal = wrath.ProposedTarget(now, player.GameObjectId, client.TerritoryType, job);
        var picked = hard is not (0 or 0xE0000000);
        var ally = inDuty && selected is IPlayerCharacter && MeleeHint.EnabledJob(job, 0x3f) &&
            CombatRangePolicy.CanTrackThroughAlly(hard, locked, proposal, hit, now);
        var id = ally ? hit.Target : picked ? hard : inDuty && proposal != 0 ? proposal : hit.Target;
        // With no target or useful Wrath sample, only a stable, unique BMR
        // candidate can be considered. It still needs local aggro and rotation.
        var sole = id == 0 && inDuty && locked == 0
            ? goals.GetValue(binding, static b => new BossPositionalGoal(b)).SoloCandidate(manager) : 0;
        var stable = rangeSolo.Poll(hard, sole, false, now);
        if (id == 0) id = stable;
        // Manual clear detaches the evidence session. Only a new hit can
        // re-establish an attack without explicitly reselecting the enemy.
        if (hit.Target == id && hit.Confirmed) rangeSolo.ManualSelect(id);
        if (!picked && rangeSolo.IsCleared(id)) return "保留手动清空的目标。";
        if ((!ally && !CombatRangePolicy.Matches(id, hard, locked)) ||
            objects.SearchById(id) is not IBattleNpc { Address: not 0, IsDead: false, CurrentHp: > 0, IsTargetable: true } enemy ||
            (enemy.StatusFlags & (StatusFlags.Hostile | StatusFlags.InCombat)) != (StatusFlags.Hostile | StatusFlags.InCombat))
            return "等待同一名可攻击的交战敌人。";

        // Never lend an earlier target's attack or positional to a new target.
        if (hit.Target != id) hit = default;
        var age = hit.Target == 0 ? -1 : now - hit.At;
        var recent = age is >= 0 and <= 3500;
        var solverSkill = rangeSolver.NextGcd(id, out _);
        var next = solverSkill != 0 ? CombatNextStrike.Read(data, solverSkill, player.Level) :
            CombatNextStrike.Resolve(data, wrath, player, client.TerritoryType, id, now, hit.Action);
        if (solverSkill != 0 && CombatRangePolicy.ReturnAction(job, solverSkill) is > 0 and var close)
            next = CombatNextStrike.Read(data, close, player.Level);
        var live = (solverSkill != 0 || proposal == id) && next.Known;
        if (!recent && (!inDuty || (proposal != 0 && proposal != id)))
            return "等待同一敌人的有效攻击。";
        var source = live ? "循环候选" : "垫招后恢复主循环";
        if (!next.Known)
            next = CombatNextStrike.DistanceProbe(data, job, player.Level, hit.Action, out source);
        if (!next.Known) return "没有可验证的攻击射程。";
        if (ActionManager.MemberFunctionPointers.GetActionInRangeOrLoS == null) return "原生射程接口未就绪。";
        var native = ActionManager.GetActionInRangeOrLoS(next.Id, (GameObject*)player.Address, (GameObject*)enemy.Address);
        if (now >= nextRangeSummary)
        {
            nextRangeSummary = now + 30000;
            log.Information("[战斗射程] 职业 {Job}，攻击记录 #{Action}，{Source} #{Next}，射程 {Reach} 米，原生码 {Code}，群攻判断 {Area}。",
                job, hit.Action, source, next.Id, next.Reach, native, status);
        }
        var here = player.Position;
        var there = enemy.Position;
        var gap = Vector2.Distance(new(here.X, here.Z), new(there.X, there.Z)) - enemy.HitboxRadius;
        var melee = CombatRangePolicy.PreferMelee(job, next, gap, native);
        if (!melee && native == 0) return "下一招已在有效射程内。";
        if (ally && !melee) return "保留友方选择，等待近战攻击依据。";
        if (!melee && !CombatRangePolicy.Approach(next, gap, native))
            return native == 562 ? "视线受阻，交给遮挡处理。" : "未确认超距或超出短程调整范围。";
        var basis = ally ? "保留友方选择，依据本人主目标伤害" : hit.Confirmed ? "本人主目标伤害效果" : "自动请求已受理";
        if (!recent)
        {
            var enmity = enemy.TargetObjectId == player.GameObjectId ||
                WrathTankTargetAdapter.ReadLocalEnmity(enemy.EntityId, UIState.Instance()) >= 0;
            if (!CombatRangePolicy.MayResume(inDuty, solverSkill != 0 || rotation.HasFunction && rotation.InvokeFunc(),
                    live, enmity, hit.Confirmed, age))
                return Report("等待副本自动循环及同目标交战依据。", "未满足接近条件");
            basis = live ? "副本循环正在选招" : hit.Confirmed ? "副本同目标攻击断档" : "副本自动循环与本人仇恨";
        }
        if (approach?.Busy == true || !automation.CanPosition(true, out var duty))
            return Report("让出收刀暂停、任务或已有路线。", basis);
        if (!ActionManager.CanUseActionOnTarget(next.Id, (GameObject*)enemy.Address) ||
            wrath.IsInvincible(enemy) || wrath.IsSightBlocked(enemy))
            return Report("目标不适用、受保护或视线受阻。", basis);
        var goal = goals.GetValue(binding, static b => new BossPositionalGoal(b));
        if (!melee) return Report(goal.ApplyRange(manager, player.GameObjectId, id, duty, next.Inside), basis);

        var result = goal.ApplyMeleeRange(manager, player.GameObjectId, id, duty, next.Inside, ally ? hard : 0);
        if (result != BossPositionalGoal.Submitted) return Report(result, basis);
        if (!ally && native != 0 && recent && hit.Confirmed)
            priority.Evade?.OfferMeleeReturn(id, now);
        return Report(native == 0 ? "已建议在安全位置保持近战。" : "已建议由 BMR 选路返回安全近战范围。", basis);

        string Report(string result, string evidence)
        {
            if (now >= nextRangeTrace)
            {
                nextRangeTrace = now + 5000;
                log.Information("[战斗射程] 职业 {Job}，依据 {Evidence}，攻击记录 #{Action}，距今 {Age} 毫秒，目标边距 {Gap:F1} 米，{Source} #{Next}，射程 {Range} 米，原生码 {Code}。{Result}",
                    job, evidence, hit.Action, age, gap, source, next.Id, next.Reach, native, result);
            }
            return result;
        }
    }
}
