using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using Policy = LocalToolkit.PvpTargetPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private ulong pursuitId;
    private uint pursuitZone, pursuitOwner, pursuitJob;
    private long pursuitUntil;
    private PvpPursuitControl pursuitControl;
    private string pursuitReason = "";

    private bool CanTrackElixir => AutomaticOffense && !completed &&
        Preferences.Current is { PvpPrioritizeElixir: true, PvpPursueElixir: true };

    private bool PursuitVulnerable(IPlayerCharacter enemy)
    {
        Span<uint> statuses = stackalloc uint[64];
        return !PvpMitigation.IsInvulnerable(statuses[..CopyEnemyStatuses(enemy, statuses)]);
    }

    private void EndElixirPursuit()
    {
        if (pursuitId == 0) return;
        StopElixirRoute();
#if JOURNAL
        journalYield = default;
        JournalNotice("结束圣灵药追击","当前追击目标或条件已失效");
#endif
        pursuitId = 0;
        pursuitReason = "";
    }

    // Runs even while the attack loop is sleeping through an animation lock.
    // Only the already tracked object is checked here. Never rescan the field.
    private void CheckElixirPursuit(long now)
    {
        if (pursuitId == 0) return;
        if (hasSoftTarget())
        {
            pursuitControl.ReleaseFor(PvpPursuitInput.OtherAction, now);
            EndElixirPursuit();
            return;
        }
        if (now >= pursuitUntil || now < failedUntil || !CanTrackElixir ||
            !InPvp() || client.TerritoryType != pursuitZone ||
            condition[ConditionFlag.Casting] ||
            objects.LocalPlayer is not { Address: not 0, IsDead: false, CurrentHp: > 0, IsCasting: false } player ||
            player.EntityId != pursuitOwner || player.ClassJob.RowId != pursuitJob ||
            objects.SearchById(pursuitId) is not IPlayerCharacter
                { Address: not 0, IsDead: false, CurrentHp: > 0, IsTargetable: true } enemy ||
            !DrinkingElixir(enemy) || !IsDuelOpponent(enemy.EntityId) || Edge(player, enemy) > 40)
        {
            EndElixirPursuit();
            return;
        }
        if (YieldPursuitMovement(ActionManager.Instance()) || pvpGround?.Active != true) return;
        if (HoldObjectivePosition() ||
            !Preferences.Current.PvpWhileSheathed &&
                !((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address)->IsWeaponDrawn ||
            player.StatusList.Any(s => s.StatusId is 3054 or 3673 or 1345))
        {
            StopElixirRoute();
            return;
        }
        var step = PvpPursuitStep.Interrupted;
        try { step = pvpGround.Watch(player.Position, enemy.Position, now); }
        catch (Exception ex)
        {
            if (Preferences.Current.PvpOffenseDiagnostics)
                log.Debug("[圣灵药] 无法确认原路线，{Kind}。", ex.GetType().Name);
        }
#if JOURNAL
        JournalRoute(step);
#endif
        if (!pursuitControl.Observe(step, now)) StopElixirRoute();
    }

    private void TrackElixir(Field f)
    {
        if (f.Pursuit == null) { EndElixirPursuit(); return; }
        if (pursuitId == f.Pursuit.GameObjectId) return;
        EndElixirPursuit();
        pvpGround?.BeginPursuit();
        pursuitId = f.Pursuit.GameObjectId;
        pursuitZone = client.TerritoryType;
        pursuitOwner = f.Player.EntityId;
        pursuitJob = f.Job;
        pursuitUntil = f.Now + (long)Math.Clamp((f.Pursuit.TotalCastTime - f.Pursuit.CurrentCastTime) * 1000 + 150, 100, 5000);
        pursuitControl.Begin(pursuitId, pursuitOwner, pursuitZone, pursuitJob, f.Now, pursuitUntil);
#if JOURNAL
        JournalMotion(Feed.Track, "开始追击检查", "目标正在读圣灵药，检查打断和接近条件", 600);
#endif
        SkipElixir(ElixirCheck.Busy);
    }

    private void TracePursuit(string reason, float edge, float remaining, bool clear)
    {
        if (pursuitReason == reason) return;
        pursuitReason = reason;
#if JOURNAL
        JournalPursuit(reason,edge,remaining,clear);
#endif
        if (Preferences.Current.PvpOffenseDiagnostics)
            log.Information("[圣灵药追击] {Reason}，距离 {Distance:F1} 米，读条剩余 {Left:F2} 秒，视线 {Clear}。",
                reason, edge, remaining, clear);
    }

    // One cast owns the offensive decision. No unrelated follow-up, alternate
    // engage, automatic mount or head-count retreat may steal this tick.
    private bool TryElixirPursuit(ActionManager* manager, Field f)
    {
        if (!CanTrackElixir || f.Pursuit is not { } enemy || enemy.GameObjectId != pursuitId ||
            !DrinkingElixir(enemy)) { EndElixirPursuit(); return false; }

        var player = f.Player;
        var edge = Edge(player, enemy);
        var left = enemy.TotalCastTime - enemy.CurrentCastTime;
        var clear = InPvpSight(enemy);
        var cfg = Preferences.Current;
        if (f.Combat && Policy.PursuitEmergency(focusPlan.Critical, burst.Threatened, f.Focused, f.Hp, cfg.PvpDash))
        {
            TracePursuit("危急保命", edge, left, clear);
            StopElixirRoute();
            if (!YieldPursuitMovement(manager) && TryDefensiveDash(manager, player, f.Visible, f.Now, escapeOnly: true) ||
                HoldForFocus(manager, player, f.Now)) return true;
            escapeRequested = true;
        }
        Span<uint> storage = stackalloc uint[64];
        var self = storage[..CopyStatuses(player, storage)];
        if (PvpAbilityPolicy.Incapacitated(self)) { StopElixirRoute(); return true; }
        var basic = data.GetExcelSheet<Skill>().GetRow(Policy.BasicAttack(f.Job));
        var reached = clear && InBasicReach(player, enemy, basic, edge);
        if (reached) StopElixirRoute();
        // A moving target can emerge from cover between normal combat ticks.
        // Only shorten the idle interval. Action requests, animation locks and defensive holds still win.
        if (cfg.PvpFastCadence && !reached && left > .35f)
            nextTick = Math.Min(nextTick, f.Now + 32);
        if (cfg.PvpAllSkills)
        {
            if (TryElixirHit(manager, f, self, left))
            {
                TracePursuit("优先打断", edge, left, clear);
                StopElixirRoute();
                return true;
            }
        }
        else if (clear)
        {
            var before = nextTick;
            BasicRotation(manager, player, f.Visible, f.Now, pursuitId);
            if (nextTick != before || waitingForTurn) { StopElixirRoute(); return true; }
        }

        var bound = self.Contains(1345u);
        var hold = escapeRequested || HoldObjectivePosition() || LiveKuzushi(player, true, enemy.Position) ||
            GuardianLinkFor(player, PvpPaladinPolicy.Intervene, true).Required;
        if (!Policy.PursuitCanMove(clear, reached, edge, left, bound && f.Job != 22, hold))
        {
            StopElixirRoute();
            TracePursuit(reached ? "射程内等待出手" : "保持站位", edge, left, clear);
            state = reached ? "圣灵药追击，等待可用的打断技能。" : "已锁定喝药者，保持站位。";
            return true;
        }
        if (YieldPursuitMovement(manager))
        {
            TracePursuit(pursuitControl.ReleasedFor switch
            {
                PvpPursuitInput.Steering => "移动按键接管",
                PvpPursuitInput.OtherAction => "其他操作接管",
                PvpPursuitInput.Unavailable => "无法确认输入状态",
                _ => "路线中断或归属变化"
            }, edge, left, clear);
            state = "已暂让追击移动，待操作结束再检查当前读条。";
            return true;
        }
        if (cfg.PvpAutoDash && pursuitControl.CanDash && TryElixirDash(manager, player, enemy, f.Visible, f.Now, self))
        {
            StopElixirRoute();
            TracePursuit("向喝药者位移", edge, left, clear);
            return true;
        }
        if (bound || waitingForTurn || !DrinkingElixir(enemy)) { StopElixirRoute(); return true; }
        var walking = RunElixirRoute(manager, enemy.Position, f.Now);
        if (pursuitControl.Yielded) return true;
        var reason = walking ? "地面接近" : "等待路线或位移";
        TracePursuit(reason, edge, left, clear);
        state = $"圣灵药追击，{reason}。";
        // Do not let an unrelated reachable enemy or wall suppress Sprint.
        // Keep the game's ordinary sprint, recast and manual-cancel checks.
        if ((walking || sprintMoving) && left > .8f && (!clear || edge > basic.Range + 3) &&
            SprintEnabled && SprintSafe(manager, player))
            TrySupplement(manager, player, PvpAbilityPolicy.Sprint, f.Now);
        return true;
    }

    private bool TryElixirHit(ActionManager* manager, Field f, ReadOnlySpan<uint> self, float left)
    {
        if (f.Pursuit is not { } enemy) return false;
        // Scope all job-specific contact checks to the pursued drinker too.
        var distance = Edge(f.Player, enemy);
        f = f with { Nearest = enemy, OpenTarget = enemy, SearchTarget = enemy, SearchOpen = enemy,
            ElixirEnemy = enemy, SelectedEnemy = null, Distance = distance, SearchDistance = DirectedEdge(f.Player, enemy) };
        if (f.Job == PvpBlackMagePolicy.Job) PrepareBlackMage(manager, f, self);
        Span<uint> actions = stackalloc uint[18];
        var count = JobActions(manager, f, self, actions[..17]);
        if (f.Role is 43251 or 43257) actions[count++] = f.Role;
        Span<(int Delay, uint Action)> candidates = stackalloc (int, uint)[18];
        var n = 0;
        var sheet = data.GetExcelSheet<Skill>();
        foreach (var id in actions[..count])
        {
            if (PvpDisplacementCatalog.Get(id).IsMovement ||
                sheet.GetRowOrDefault(id) is not { CanTargetHostile: true, TargetArea: false, AffectsPosition: false } row ||
                f.SearchDistance > ProbeRange(row.Range) || PvpExecution.Estimate(id, self, client.TerritoryType) <= 0)
                continue;
            var cast = row.Cast100ms * 100;
            if (cast > 0 && ActionManager.MemberFunctionPointers.GetAdjustedCastTime != null)
                cast = (int)ActionManager.GetAdjustedCastTime(ActionType.Action, id, true);
            int observed = Preferences.Current.PvpImpactPrediction ? impactTiming.Typical(id) : 0;
            var delay = Policy.PursuitImpact(id, observed, PvpArrivalPolicy.Delay(id, observed, cast), cast);
            if (cast >= left * 1000 || delay >= 5000) continue;
            var at = n++;
            while (at > 0 && candidates[at - 1].Delay > delay)
            {
                candidates[at] = candidates[at - 1];
                at--;
            }
            candidates[at] = (delay, id);
        }
        foreach (var candidate in candidates[..n])
        {
            if (!DrinkingElixir(enemy)) return false;
            var sent = submitted;
            if (TryOffensiveButton(manager, f, self, candidate.Action, pass: Policy.AttackPass.Elixir) ||
                waitingForTurn)
            {
                if (sent != submitted && Preferences.Current.PvpOffenseDiagnostics)
                    log.Information("[圣灵药追击] 提交技能 {Action}，预计首击 {Delay} 毫秒，剩余 {Left} 毫秒，预计余量 {Margin} 毫秒，实际命中以回执为准。",
                        candidate.Action, candidate.Delay, (int)(left * 1000), (int)(left * 1000) - candidate.Delay);
                return true;
            }
        }
        return false;
    }
}
