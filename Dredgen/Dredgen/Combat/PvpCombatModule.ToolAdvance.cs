using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using Mch = LocalToolkit.PvpMachinistPolicy;
using Tools = LocalToolkit.PvpToolAdvance;
using Reach = LocalToolkit.PvpAttackRange.Result;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long nextAdvanceScan, nextToolDecision;
    private (long At, uint Owner, uint Zone, uint Seq, bool Guard, bool Confirmed) toolReceipt;

    private static bool ToolsNearCap(ActionManager* manager, uint charges)
    {
        if (charges != 1) return Tools.NearCap(charges, 0, 0);
        if (ActionManager.MemberFunctionPointers.GetRecastGroupDetail == null) return false;
        var cd = manager->GetRecastGroupDetail(1); // CN Drill group 2, zero-based
        return cd != null && cd->IsActive && Tools.NearCap(charges, cd->Total, cd->Elapsed);
    }

    private void TraceAdvance(long now, string why)
    {
        if (!Preferences.Current.PvpOffenseDiagnostics || now < nextToolDecision) return;
        nextToolDecision = now + 2000;
        log.Information("[机工士] [工具推进] {Decision}。", why);
    }

    // This is a read-only search. Never move, turn, target, or reserve the
    // next GCD. The actual Anchor will select a fresh target after 3152.
    private IPlayerCharacter? GuardAdvanceCandidate(IPlayerCharacter player, Skill bio,
        Skill anchor, ulong preferred, long now, bool trace)
    {
        var reach = Math.Min(12, RotationRange(bio.Range));
        var far = RotationRange(anchor.Range);
        var hasRemote = false;
        var hasClear = false;
        var reflect = false;
        var closest = float.PositiveInfinity;
        IPlayerCharacter? candidate = null;
        Span<uint> storage = stackalloc uint[64];
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { IsTargetable: true, IsDead: false, Address: not 0, CurrentHp: > 0 } pc ||
                pc.GameObjectId is 0 or 0xE0000000 || pc.EntityId == player.EntityId ||
                !IsDuelOpponent(pc.EntityId)) continue;
            var edge = DirectedEdge(player, pc);
            var remote = Tools.Remote(edge, far);
            if (!remote && !(edge <= 12)) continue;
            if (remote && hasRemote) continue;
            var result = CheckDirected(player, pc, remote ? anchor : bio).Result;
            if (result != Reach.Reachable && (remote || result != Reach.Turn)) continue;
            var states = storage[..CopyStatuses(pc, storage)];
            if (remote)
            {
                if (Tools.SafeForTrade(states) && !PvpGuardPolicy.Guarded(states) &&
                    !guardWatch.Pending(pc.EntityId, now)) hasRemote = true;
                continue;
            }
            // A cone may clip another counter even when the main target
            // appears safe. Do not spend a low-value hit in that situation.
            if (Tools.Reflects(states)) { reflect = true; continue; }
            if (edge > reach) continue;
            if (!PvpGuardPolicy.Guarded(states))
            {
                if (Tools.SafeForTrade(states)) { hasClear = true; break; }
                continue;
            }
            if (!Tools.RealGuard(states) || result != Reach.Reachable) continue;
            var score = pc.GameObjectId == preferred ? -1 : edge;
            if (score < closest) (candidate, closest) = (pc, score);
        }
        if (trace && reflect) TraceAdvance(now, "附近有地天、星云或寒冰环，不借防御目标推进");
        else if (trace && !hasClear && candidate != null && !hasRemote) TraceAdvance(now, "未找到空气锚可覆盖的远端目标，保留工具");
        return Tools.Opportunity(hasRemote, hasClear, reflect) ? candidate : null;
    }

    private bool TryToolAdvance(ActionManager* manager, Field f, ReadOnlySpan<uint> self)
    {
        var cfg = Preferences.Current;
        if (f.Gcd > 0 || f.Now < nextAdvanceScan ||
            !cfg.PvpMachinistAdvance || !AutomaticOffense || !self.Contains(3151u) ||
            ActionManager.MemberFunctionPointers.GetCurrentCharges == null ||
            !Tools.Enabled(cfg.PvpMachinistAdvance, AutomaticOffense, cfg.PvpMachinistAllAttacks, f.Combat,
                f.Job, manager->GetAdjustedActionId(Mch.Drill), self)) return false;
        if (!(f.AttackDistance <= Math.Min(12, ProbeRange(12))))
        {
            TraceAdvance(f.Now, "毒菌 12 米内暂无目标，继续远程循环，等待进入实际射程");
            return false;
        }
        var charges = manager->GetCurrentCharges(Mch.Drill);
        var cap = ToolsNearCap(manager, charges);
        if (!Tools.Ready(charges, cap, self) || !CanSendFull(manager, f)) return false;
        nextAdvanceScan = f.Now + 120;
        // Use a brief close-range opportunity even on one charge. Trading into
        // Guard still requires near-cap resources and all original safety checks.
        if (TryOffensiveButton(manager, f, self, Mch.Bio) || waitingForTurn) return true;
        if (!Tools.CanTrade(cfg.PvpMachinistGuardAdvance, cap, self.Contains(3158u),
                f.Focused, ShouldAvoidEngage, f.Hp, self.Contains(2018u), self.Contains(3149u)) ||
            f.ElixirEnemy != null)
            return false;
        var sheet = data.GetExcelSheet<Skill>();
        if (sheet.GetRowOrDefault(Mch.Bio) is not { IsPvP: true, Range: 12 } bio || !CanTry(manager, f, bio) ||
            sheet.GetRowOrDefault(Mch.Anchor) is not { IsPvP: true, Range: 25 } anchor) return false;
        var candidate = GuardAdvanceCandidate(f.Player, bio, anchor, f.Visible, f.Now, true);
        if (candidate == null || f.SelectedEnemy is { } selected && selected.GameObjectId != candidate.GameObjectId &&
            DirectedEdge(f.Player, selected) <= 12) return false;
        return SendFull(manager, f, new(Mch.Bio, candidate.GameObjectId, candidate.GameObjectId, GuardedBio: true));
    }

    // This exception is private to one automatic plan. Revalidate all mutable
    // evidence; never bypass the manual guard policy or a synthetic Guard.
    private bool StillGuardedBio(ActionManager* manager, Plan plan)
    {
        var cfg = Preferences.Current;
        if (plan.Action != Mch.Bio || plan.Enemy != plan.Target || plan.SupportOnly ||
            !cfg.PvpMachinistGuardAdvance || !cfg.PvpMachinistAdvance || !cfg.PvpMachinistAllAttacks ||
            !AutomaticOffense || !InPvpFight || !DuelTargetValid(plan.Target) ||
            objects.LocalPlayer is not { Address: not 0 } player || player.ClassJob.RowId != Mch.Job ||
            manager->GetAdjustedActionId(Mch.Drill) != Mch.Bio || GcdRemaining(manager) > 0 ||
            ActionManager.MemberFunctionPointers.GetCurrentCharges == null ||
            !ToolsNearCap(manager, manager->GetCurrentCharges(Mch.Drill))) return false;
        Span<uint> own = stackalloc uint[64];
        var self = own[..CopyStatuses(player, own)];
        if (!self.Contains(3151u) || self.Contains(3158u) || self.Contains(2018u) || self.Contains(3149u) ||
            ShouldAvoidEngage || Health(player) <= 50) return false;
        var sheet = data.GetExcelSheet<Skill>();
        return sheet.GetRowOrDefault(Mch.Bio) is { } bio && sheet.GetRowOrDefault(Mch.Anchor) is { } anchor &&
            GuardAdvanceCandidate(player, bio, anchor, visibleTarget(), Environment.TickCount64, false)?.GameObjectId == plan.Target;
    }

    private void ObserveToolAdvance(IPlayerCharacter player, long now)
    {
        var shot = toolReceipt;
        if (shot.At == 0) return;
        if (player.EntityId != shot.Owner || client.TerritoryType != shot.Zone ||
            !Preferences.Current.PvpOffenseDiagnostics) { toolReceipt = default; return; }
        var ready = player.StatusList.Any(s => s.StatusId == 3152);
        if (now - shot.At < 2200 && !(ready && shot.Confirmed)) return;
        toolReceipt = default;
        log.Information("[机工士] [工具推进] 毒菌 #{Seq}，防御例外 {Guard}，游戏确认 {Confirmed}，观察到空气锚启动 {Ready}，请求后 {Ms} 毫秒。状态切换不代表已造成伤害。",
            shot.Seq, shot.Guard, shot.Confirmed, ready, now - shot.At);
    }
}
