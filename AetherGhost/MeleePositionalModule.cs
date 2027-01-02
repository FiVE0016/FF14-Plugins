using System.Runtime.CompilerServices;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Binding = LocalToolkit.BossRotationTargetAdapter.Bindings;

namespace LocalToolkit;

internal sealed class MeleePositionalModule(
    IDalamudPluginInterface pi, ToolboxPreferences preferences, IFramework framework,
    IClientState client, ICondition condition, IObjectTable objects, ITargetManager targets, IDataManager data,
    IPluginLog log, TargetPriorityModule priority, SheathedAutomationModule automation,
    CombatApproach? approach, WrathTankTargetAdapter? wrath)
{
    private readonly RotationSolverLink solver = new(pi);
    private readonly ICallGateSubscriber<uint[]?> hint = pi.GetIpcSubscriber<uint[]?>("WrathCombo.GetUpcomingPositionalHint");
    private readonly ICallGateSubscriber<bool> rotation = pi.GetIpcSubscriber<bool>("WrathCombo.GetAutoRotationState");
    private readonly ICallGateSubscriber<List<string>> modules = pi.GetIpcSubscriber<List<string>>("BossMod.Rotation.GetActiveModules");
    private readonly ConditionalWeakTable<Binding, BossPositionalGoal> goals = new();
    private readonly MeleeSoloTarget solo = new();
    private uint lastTerritory;
    private long manualUntil, retryAt, lastTick, settledAt, lastLog;
    private long reasonSince, nextWaitLog;
    private bool reportedWait, checking;
    private ulong lastTarget;
    private uint lastJob, lastAction;
    private string name = "";
    private string lastReason = "";
    private MeleeHint? lastHint;
    private volatile string status = "等待身位预测。";

    // Keep only an eligibility sample from the live Boss tick. Wrath may check
    // True North before it has produced a hint or while the player is in position.
    private (ulong Player, ulong Enemy, bool Unselected) walk;
    private WeakReference<Binding>? walkProvider;

    private bool CurrentWalk(IBattleChara target) =>
        framework.IsInFrameworkUpdateThread && Enabled && walk.Player != 0 &&
        Environment.TickCount64 - lastTick is >= 0 and <= 150 && target.Address != 0 &&
        target.GameObjectId == walk.Enemy && lastTerritory == client.TerritoryType &&
        objects.LocalPlayer is { IsDead: false, Address: not 0 } player &&
        player.GameObjectId == walk.Player && player.ClassJob.RowId == lastJob;

    internal MeleeSide? ImminentSide(IBattleChara target) =>
        CurrentWalk(target) && lastHint is { Lead: 1 } h && CombatRangePolicy.Side(h.Action) == h.Side ? h.Side : null;

    // Called from Wrath's automatic decision only. Never query the rotation or
    // its positional IPC here, since either could re-enter action selection.
    internal bool CanWalkForTrueNorth(IBattleChara target)
    {
        if (!CurrentWalk(target) || walkProvider == null || !walkProvider.TryGetTarget(out var binding) ||
            !BossProvider.IsLoaded(pi, binding.Assembly) || !client.IsLoggedIn || client.IsPvP ||
            !condition[ConditionFlag.InCombat] || condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.Mounted] ||
            condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.OccupiedInCutSceneEvent] ||
            condition[ConditionFlag.Jumping] || condition[ConditionFlag.Jumping61] ||
            objects.LocalPlayer is not { IsCasting: false } player || Environment.TickCount64 < manualUntil ||
            CombatApproach.ManualMovement() || InputManager.IsAutoRunning() || preferences.ManualActions?.Holding == true ||
            approach?.Busy == true || priority.Evade?.YieldForMechanic() == true ||
            priority.HasBorrowedTarget() || targets.SoftTarget != null ||
            target is not { IsDead: false, IsTargetable: true, CurrentHp: > 0 } ||
            !target.StatusFlags.HasFlag(StatusFlags.Hostile | StatusFlags.InCombat)) return false;
        var config = preferences.Current;
        var locked = priority.ManualCombatLock();
        var hard = targets.Target?.GameObjectId ?? 0;
        if (!MeleeHint.EnabledJob(lastJob, config.MeleePositionalJobs) ||
            locked != 0 && locked != walk.Enemy || hard != 0 && hard != walk.Enemy ||
            !automation.CanPosition(config.MeleePositionalsInAutoDuty, out var duty)) return false;
        if (walk.Unselected)
        {
            if (!config.MeleePositionalSolo || locked != 0 ||
                solo.Excludes(walk.Enemy, config.MeleePositionalIncludeCleared)) return false;
        }
        else if (hard != walk.Enemy) return false;
        if (binding.Reborn && config.MaintainCombatRange &&
            priority.RecentCombatAttack(Environment.TickCount64).Target != walk.Enemy) return false;
        if (!binding.Reborn && (!modules.HasFunction || !MeleeHint.CompatibleMovement(modules.InvokeFunc(), duty)))
            return false;
        foreach (var buff in player.StatusList)
            if (buff.StatusId == 1250) return false;
        foreach (var buff in target.StatusList)
            if (buff.StatusId == 3808) return false;
        return wrath?.IsInvincible(target) != true && wrath?.IsSightBlocked(target) != true;
    }

    internal ToolboxPreferences Preferences => preferences;
    internal bool Enabled => preferences.Current.MeleePositionals;
    internal void ManualClear(ulong id)
    {
        if (Enabled && preferences.Current.MeleePositionalSolo && condition[ConditionFlag.InCombat]) solo.ManualClear(id);
    }

    internal void ManualSelect(ulong id) => solo.ManualSelect(id);

    internal string Status => !Enabled ? "已关闭。" :
        Environment.TickCount64 - lastTick > 1_000 ? "等待 BossMod 实时战斗接口。" : status;

    internal void Apply(object manager, Binding binding)
    {
        // A provider reload or a failed optional check must never interrupt BossMod's original update.
        try
        {
            walk = default;
            if (!framework.IsInFrameworkUpdateThread) return;
            var now = lastTick = Environment.TickCount64;
            if (now < retryAt) return;
            checking = false;
            var reason = Evaluate(manager, binding, now, out var prediction);
            if (reason != lastReason)
            {
                reasonSince = now;
                reportedWait = false;
            }
            else if (checking && prediction == null && !reportedWait && now - reasonSince >= 3_000 && now >= nextWaitLog)
            {
                // Only fixed status messages. Never log player names or target IDs.
                reportedWait = true;
                nextWaitLog = now + 20_000;
                log.Information("[近战身位] 已持续等待至少 3 秒。{Reason}", reason);
            }
            if (lastReason == reason && prediction == lastHint) return;
            lastReason = reason;
            lastHint = prediction;
            if (prediction is not { } h) { status = reason; return; }
            if (h.Action != lastAction)
            {
                lastAction = h.Action;
                name = data.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(h.Action)?.Name.ToString() ?? $"#{h.Action}";
            }
            var current = h.Angle switch { 1 => "侧面", 2 => "背面", _ => "正面" };
            var required = h.Side == MeleeSide.Rear ? "背面" : "侧面";
            status = $"当前{current}，{name}需要{required}（第 {h.Lead} 个 GCD）。{reason}";
            if (reason == BossPositionalGoal.Submitted && now >= lastLog)
            {
                lastLog = now + 60_000;
                log.Information("[近战身位] 已向 BossMod 提交站位偏好，技能与路线仍由原插件决定。");
            }
        }
        catch (Exception error)
        {
            walk = default;
            retryAt = Environment.TickCount64 + 10_000;
            lastReason = "";
            status = "身位接口暂不可用，已停止提交并等待重试。";
            log.Warning("[近战身位] {Reason} {Error}", status, DiagnosticPrivacy.Error(error));
        }
    }

    private string Evaluate(object manager, Binding binding, long now, out MeleeHint? prediction)
    {
        prediction = null;
        if (!client.IsLoggedIn || client.IsPvP || !condition[ConditionFlag.InCombat] || condition[ConditionFlag.BetweenAreas] ||
            condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.WatchingCutscene] ||
            condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.Mounted] ||
            objects.LocalPlayer is not { IsDead: false, Address: not 0 } player)
        {
            lastTarget = 0;
            solo.Reset();
            return "等待 PvE 战斗。";
        }
        var config = preferences.Current;
        var job = player.ClassJob.RowId;
        if (lastJob != job || lastTerritory != client.TerritoryType)
        {
            solo.Reset();
            lastJob = job;
            lastTerritory = client.TerritoryType;
            lastTarget = 0;
        }
        if (!MeleeHint.EnabledJob(job, config.MeleePositionalJobs)) return "当前职业未参与身位协调。";
        if (CombatApproach.ManualMovement() || InputManager.IsAutoRunning()) manualUntil = now + 450;
        var paused = now < manualUntil || player.IsCasting || condition[ConditionFlag.Jumping] || condition[ConditionFlag.Jumping61];
        var locked = priority.ManualCombatLock();
        var borrowed = priority.HasBorrowedTarget();
        var current = targets.Target;
        if (current != null && priority.TemporaryAttackTarget(current.GameObjectId)) current = null;
        var unselected = current == null;
        var goal = goals.GetValue(binding, static b => new BossPositionalGoal(b));
        string? waiting = null;
        if (config.MeleePositionalSolo)
        {
            var soft = targets.SoftTarget != null;
            var hold = paused || borrowed || locked != 0 || soft;
            var candidate = unselected && !hold ? goal.SoloCandidate(manager) : 0;
            var includeCleared = config.MeleePositionalIncludeCleared;
            var selected = solo.Poll(current?.GameObjectId ?? 0, candidate, hold, now,
                cancelPressed: unselected && !priority.TracksManualTargets && ManualTargetInput.ClearPressed(),
                includeCleared: includeCleared);
            if (unselected)
            {
                if (selected != 0) current = objects.SearchById(selected);
                waiting = borrowed ? "其他插件正在借用目标。" : locked != 0 ? "正在等待手动锁定释放。" :
                    soft ? "正在使用临时选中目标。" : solo.Excludes(candidate, includeCleared) ?
                    "已手动取消该目标。重新选中或勾选「手动取消的目标也参与身位判断」可恢复跟随。" :
                    selected != 0 ? "等待游戏同步唯一敌人。" : goal.SoloStatus;
            }
        }
        else solo.Reset();
        if (paused) return "手动移动、跳跃或咏唱期间暂停。";
        checking = true;
        if (current is not IBattleChara { IsDead: false, IsTargetable: true, CurrentHp: > 0 } enemy ||
            (enemy.StatusFlags & StatusFlags.Hostile) == 0)
        {
            lastTarget = 0;
            return waiting ?? "等待可攻击的目标。";
        }
        if (unselected && (enemy.StatusFlags & StatusFlags.InCombat) == 0) return "等待唯一敌人进入战斗。";
        var id = enemy.GameObjectId;
        if (lastTarget != id)
        {
            lastTarget = id;
            settledAt = unselected ? now : now + 150;
        }
        if (now < settledAt || borrowed || (locked != 0 && locked != id)) return "等待目标稳定。";
        if (enemy.ObjectKind == ObjectKind.BattleNpc)
        {
            var npc = data.GetExcelSheet<Lumina.Excel.Sheets.BNpcBase>().GetRowOrDefault(enemy.BaseId);
            if (npc == null) return "无法确认目标的身位要求。";
            if (npc.Value.IsOmnidirectional) return "目标为全向判定，无需绕到侧面或背面。";
        }
        foreach (var buff in enemy.StatusList)
            if (buff.StatusId == 3808) return "目标当前无需身位。";
        var wc = rotation.HasFunction && rotation.InvokeFunc();
        var rsr = solver.Active;
        if (!wc && !rsr) return "等待 WrathCombo 或 Rotation Solver Reborn 自动循环。";
        if (wc && rsr) return "两套循环均已开启，等待保留一套后再判断身位。";
        MeleeHint h;
        bool predicted;
        if (rsr)
        {
            var skill = solver.NextGcd(id, out var direction);
            var delta = player.Position - enemy.Position;
            predicted = MeleeHint.TrySolver(direction, skill, enemy.Rotation, delta.X, delta.Z, out h);
            if (!predicted || CombatRangePolicy.Side(skill) != h.Side)
                return "等待 RSR 对同一敌人的有效身位技能。";
        }
        else predicted = MeleeHint.TryRead(hint.HasFunction ? hint.InvokeFunc() : null, id, out h);
        var coordinated = binding.Reborn && config.MaintainCombatRange;
        // Sample before submitting our own goal, which would otherwise look
        // like a conflicting movement. Never change the ordinary goal decision.
        try
        {
            var probeDuty = false;
            if ((binding.Reborn || automation.CanPosition(config.MeleePositionalsInAutoDuty, out probeDuty)) &&
                goal.CanPrepareDirectional(manager, player.GameObjectId, id, probeDuty, unselected, coordinated))
            {
                if (walkProvider == null || !walkProvider.TryGetTarget(out var previous) || !ReferenceEquals(previous, binding))
                    walkProvider = new(binding);
                walk = (player.GameObjectId, id, unselected);
            }
        }
        catch (Exception) { walk = default; }
        float reach = 0;
        if (coordinated)
        {
            var hit = priority.RecentCombatAttack(now);
            if (hit.Target != id) return "等待本人对该敌人的有效攻击。";
            var next = rsr ? CombatNextStrike.Read(data, h.Action, player.Level) :
                CombatNextStrike.Resolve(data, wrath, player, client.TerritoryType, id, now, hit.Action);
            if (!next.Known) return "等待同一敌人的下一招。";
            // The positional IPC may still describe an earlier target's combo.
            // A fresh action ID is stronger evidence than the reported angle.
            if (CombatRangePolicy.Side(next.Id) is { } side)
            {
                if (!predicted || h.Lead != 1 || !CombatRangePolicy.CanPrepare(next, h))
                    h = new(side, next.Id, 1, 0, false);
                reach = next.Inside;
            }
            else
            {
                if (!predicted || !CombatRangePolicy.CanPrepare(next, h))
                    return "下一招无需调整身位。";
                var future = CombatNextStrike.Read(data, h.Action, player.Level);
                if (!future.Known) return "无法核实后续身位技能。";
                reach = Math.Min(next.Inside, future.Inside);
            }
        }
        else if (!predicted) return "等待 WrathCombo 对该目标的身位预测。";
        prediction = h;
        if (h.Satisfied) return "已满足身位。";
        if (h.Lead > Math.Clamp(config.MeleePositionalLead, 1, 3)) return "等待调整时机。";
        foreach (var buff in player.StatusList)
            if (buff.StatusId == 1250) return "真北生效中。";
        if (approach?.Busy == true || !automation.CanPosition(config.MeleePositionalsInAutoDuty, out var duty))
            return "让出手动控制、收刀、任务或寻路。";
        if (wrath?.IsInvincible(enemy) == true || wrath?.IsSightBlocked(enemy) == true)
            return "目标无敌或视线受阻。";
        if (!binding.Reborn && (!modules.HasFunction || !MeleeHint.CompatibleMovement(modules.InvokeFunc(), duty)))
            return "等待 BossMod 自动移动，或已有其他循环和身位方案。";
        var cushion = MeleeHint.Cushion(config.MeleePositionalBuffer);
        return coordinated
            ? goal.ApplyDirectional(manager, player.GameObjectId, id, h.Side, cushion, duty, unselected, reach, true)
            : goal.Apply(manager, player.GameObjectId, id, h.Side, cushion, duty, unselected);
    }
}
