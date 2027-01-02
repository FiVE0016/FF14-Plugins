using System.Reflection;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using Skill = Lumina.Excel.Sheets.Action;
using Mch = LocalToolkit.PvpMachinistPolicy;
using Smn = LocalToolkit.PvpSummonerPolicy;
using Pld = LocalToolkit.PvpPaladinPolicy;
using War = LocalToolkit.PvpWarriorPolicy;
using Ast = LocalToolkit.PvpAstrologianPolicy;
using static LocalToolkit.PvpTargetPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private Assembly? wrath;
    private PvpWrathResolver? resolver;
    private readonly PvpWrathMode wrathMode = new();
    private long nextProbe;
    private readonly PvpCadence cadence = new();
    // A rotation includes read-only Wrath probes with automatic=false. Scope
    // the adjustment to the whole pass, never to separately routed user input.
    private int rotationOffset;
    private int ActiveOffset => routing ? 0 : rotationOffset;
    private int RotationRange(int original) => PvpRadarRange.Search(original, ActiveOffset);
    private int ProbeRange(int original) => ActiveOffset == 0 ? original + 1 : RotationRange(original);

    private string RangeStatus()
    {
        var job = CurrentJob;
        if (!PvpRadarRange.Jobs.Contains(job)) return "";
        var basic = RadarBasicRange(job);
        var config = Preferences.Current;
        var offset = config.RotationOffsetFor(job, basic);
        var reach = PvpRadarRange.Search(PvpRadarRange.Default(job, basic), offset);
        return $"自动选敌{(config.HasRadarRange(job) ? "独立" : "统一")} {offset:+0;-0;0} 米，基础攻击搜索 {reach} 米。";
    }

    private static bool CanQueryActions() =>
        ActionManager.MemberFunctionPointers.GetAdjustedActionId != null &&
        ActionManager.MemberFunctionPointers.GetActionStatus != null &&
        ActionManager.MemberFunctionPointers.UseAction != null &&
        ActionManager.MemberFunctionPointers.CanUseActionOnTarget != null &&
        ActionManager.MemberFunctionPointers.GetActionInRangeOrLoS != null;

    // Read the same configured button as the hotbar. Never change Wrath settings
    // or activate Wrath's own rotation. Rebind if Wrath was reloaded.
    private bool WrathReady(long now)
    {
        if (wrath != null && pi.GetPlugin(wrath) is not { IsLoaded: true })
            ClearWrath();
        if (wrath == null && now >= nextProbe)
        {
            nextProbe = now + 2000;
            var loaded = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a =>
                a.GetName() is { Name: "WrathCombo", Version: { } v } && v == new Version(1, 0, 4, 29) &&
                pi.GetPlugin(a) is { IsLoaded: true });
            if (loaded == null) return false;
            var service = loaded.GetType("WrathCombo.Services.Service", true)!;
            var replacer = service.GetProperty("ActionReplacer", BindingFlags.Static | BindingFlags.NonPublic)
                ?.GetValue(null);
            if (replacer == null) return false;
            resolver = PvpWrathResolver.Bind(loaded, replacer);
            resolver.IsPve = IsPveAction;
            wrath = loaded;
        }
        return resolver?.Ready == true;
    }

    private void ClearWrath()
    {
        wrath = null;
        resolver = null;
    }

    private void Update(IFramework sender)
    {
        if (disposed || sender.IsFrameworkUnloading) return;
        weightChange = default;
        var loggedIn = client.IsLoggedIn;
        if (wasLoggedIn != loggedIn)
        {
            scene.Reset();
            distanceLens = null;
            ResetMapFrame();
            initialLogin = loggedIn;
            wasLoggedIn = loggedIn;
            if (!loggedIn) ResetControl();
        }
        var now = Environment.TickCount64;
        try
        {
            if (!RefreshSession()) scene.Reset();
            CheckElixirPursuit(now);
            RefreshRide(now);
            SampleWhiteMage(now);
            SampleCastSafety(now);
        }
        catch (Exception ex) { EndElixirPursuit(); Report(ex); return; }
        if (loggedIn && session.SameOwner(SessionActor))
        {
            try { RefreshScene(now); }
            catch (Exception ex) { ResetMapFrame(); Report(ex); return; }
        }
        if (client.IsLoggedIn && client.TerritoryType != 0 &&
            !condition[ConditionFlag.BetweenAreas] && !condition[ConditionFlag.BetweenAreas51])
            wrathMode.Update(pi, log, now, client.IsPvP, CurrentJob);
        UpdateControl(now);
        UpdateIcon(now);
        RefreshGuardWatch(now);
        RefreshRadarAudio();
        UpdateLimitSound(now);
        RefreshAwareness(now);
#if JOURNAL
        JournalSample(now);
#endif
        if (defenseQueued)
        {
            try { DrainExecutionDefense(now); }
            catch (Exception ex) { Report(ex); }
        }
        ReportRadarAudioIssues(now);
        RefreshMapFrame(now);
        RefreshReview(now);
        RefreshProtection(now);
        try
        {
            if (pendingObservation == 0 && now < nextTick && !cadence.Due(now))
            {
                ProbeCriticalHeal(now);
                return;
            }
            if (pendingObservation != 0)
            {
                var action = pendingObservation;
                pendingObservation = 0;
                if (InPvp())
                    log.Information("[PvP] 技能 {Action} 提交后的下一次检查，主目标仍为空 {Empty}。",
                        action, visibleTarget() == 0);
            }
            if (now < nextTick)
            {
                // Only a previously observed lock/cooldown boundary can wake us early.
                // Never rescan the battlefield on a speculative wake-up.
                if (!cadence.Due(now) || !RotationEnabled || !Preferences.Current.PvpFastCadence ||
                    !InPvpFight || completed || !InPvp() ||
                    now < holdUntil || now < failedUntil || !CanQueryActions()) return;
                var probe = ActionManager.Instance();
                if (probe == null || !cadence.Released(probe->AnimationLock,
                    probe->CastActionId != 0 && probe->CastTimeTotal > probe->CastTimeElapsed ||
                    condition[ConditionFlag.Casting] || objects.LocalPlayer?.IsCasting != false,
                    probe->ActionQueued, probe->AreaTargetingActionId != 0,
                    cadence.WaitGcd ? GcdRemaining(probe) : 0)) return;
            }
            cadence.Reset();
            RefreshMatch(now);
            RefreshFocus(now);
            var fast = Preferences.Current.PvpFastCadence;
            nextTick = now + PvpCadence.Interval(fast, client.IsPvP && !completed, RotationEnabled, watchingFocus);
            fast &= InPvpFight;
            if (wrath != null && (!client.IsPvP || (!RotationEnabled && pi.GetPlugin(wrath) is not { IsLoaded: true })))
                ClearWrath();
            if (control.Pending)
            {
                pressed = client.IsLoggedIn && control.Consume(Mode, now, client.TerritoryType,
                    objects.LocalPlayer?.EntityId ?? 0, CurrentJob, visibleTarget(), scene.Duel.Opponent);
                if (!pressed) control.Clear();
            }
            previewing = Mode == PvpControlMode.Recommend;
            if (previewing)
            {
                previewAction = 0;
                nextTick = now + 160;
            }
            if (yieldToSolver && !previewing)
            {
                if (objects.LocalPlayer is { } paused) HealBlocked(paused, now, "外部接管");
                state = WrathPauseStatus;
                return;
            }
            var waitingForMount = WaitingForMount(now);
            if (!Driving)
            {
                if (objects.LocalPlayer is { } idle) HealBlocked(idle, now, "未启用自动");
                return;
            }
            if (now < failedUntil)
            {
                if (objects.LocalPlayer is { } failed) HealBlocked(failed, now, "接口暂停");
                if (statsOwner != 0) diagnostics.Wait(RotationCheck.Unavailable);
                return;
            }
            if (!loggedIn) return;
            if (waitingForMount)
            {
                if (objects.LocalPlayer is { } rider) HealBlocked(rider, now, "骑乘");
                SprintWait(SprintBlock.Mount);
                return;
            }
            if (!InPvp() || completed)
            {
                if (!completed && client.IsPvP && objects.LocalPlayer is { } unavailable)
                    HealBlocked(unavailable, now, condition[ConditionFlag.Mounted] ? "骑乘" : "场景限制");
                if (statsOwner != 0) diagnostics.Wait(condition[ConditionFlag.Mounted]
                    ? RotationCheck.Mounted : RotationCheck.Unavailable);
                ResetMachinist();
                burst.Reset();
                state = completed ? "本场已结束。" : client.IsPvP && condition[ConditionFlag.Mounted]
                    ? "骑乘中，下坐骑后自动继续。" : "等待进入 PvP 区域。";
                return;
            }
            if (!ready() || !CanQueryActions())
            {
                if (objects.LocalPlayer is { } initializing) HealBlocked(initializing, now, "暂不可用");
                if (statsOwner != 0) diagnostics.Wait(RotationCheck.Unavailable);
                ResetMachinist();
                burst.Reset();
                state = "等待 DREDGEN 技能接口就绪。";
                return;
            }
            var manager = ActionManager.Instance();
            if (manager == null || objects.LocalPlayer is not { IsDead: false, Address: not 0, CurrentHp: > 0 } player)
            {
                if (statsOwner != 0) diagnostics.Wait(RotationCheck.Unavailable);
                ResetMachinist();
                burst.Reset();
                state = "等待角色就绪。";
                return;
            }
            var drawn = ((Character*)player.Address)->IsWeaponDrawn;
            var casting = player.IsCasting || condition[ConditionFlag.Casting] ||
                (manager->CastActionId != 0 && manager->CastTimeTotal > manager->CastTimeElapsed);
            var locked = manager->AnimationLock > 0 || manager->AreaTargetingActionId != 0;
            var guarding = player.StatusList.Any(s => s.StatusId is 3054 or 3673);
            var config = Preferences.Current;
            if (client.TerritoryType == Den && scene.Duel.BlocksPractice && !InDuel)
            {
                state = "等待单挑对手可攻击，暂停木人练习。";
                return;
            }
            if (player.ClassJob.RowId == War.Job) SampleWarrior(player, now);
            else if (warriorOwner != 0) ResetWarrior();
            if (statsOwner != 0 && (AllSkills || player.ClassJob.RowId == War.Job))
                warriorTiming.ObserveSequence(now, manager->LastUsedActionSequence, manager->LastHandledActionSequence);
            var practice = config.PvpPractice;
            // Sample during animation lock as well. Do not carry recent losses
            // through a death, a new combat, a paused rotation or an existing Guard.
            var pausedBySheath = !drawn && !config.PvpWhileSheathed;
            ObserveSprint(player, now);
            SampleSummonerMovement(player, now, !pausedBySheath && !guarding &&
                (player.ClassJob.RowId == Smn.Job || AllSkills && player.ClassJob.RowId is 25 or 35 or 42),
                now >= holdUntil && config.PvpAutoRole && config.PvpSummonerComet &&
                client.IsPvPExcludingDen && condition[ConditionFlag.InCombat]);
            var mchActive = !pausedBySheath && PvpMachinistPolicy.FullMode(Driving, player.ClassJob.RowId,
                config.PvpMachinistAllAttacks);
            if (mchActive || !pausedBySheath && !guarding && AllSkills && config.PvpExecute &&
                config.PvpImpactPrediction && (RotationEnabled || impactTiming.HasHits)) SampleFinisher(player, now);
            else ResetFinisher();
            DrainArrivals(now);
            if (toolReceipt.At != 0) ObserveToolAdvance(player, now);
            if (mchActive)
            {
                SampleTurretMovement(player, now);
                TraceRifleWindow(player, now);
            }
            else ResetTurret();
            if (pausedBySheath || guarding || !config.PvpAutoGuard || !config.PvpBurstGuard ||
                (client.TerritoryType == Den && !InDuel && !practice))
                burst.Reset();
            else
            {
                if (!condition[ConditionFlag.InCombat]) burst.Reset();
                burst.Sample(now, player.CurrentHp, player.MaxHp);
            }
            SampleLimitSafety(player, now, !pausedBySheath && !guarding && condition[ConditionFlag.InCombat]);
            if (!MayRotate(Driving, client.IsPvP, client.TerritoryType, practice, drawn,
                    casting, manager->ActionQueued, locked, guarding, now < holdUntil, config.PvpWhileSheathed, scene.Duel))
            {
#if JOURNAL
                HealBlocked(player, now, guarding ? "防御中" : casting ? "咏唱中" : pausedBySheath ? "收刀暂停" :
                    now < holdUntil ? "输入保护" : locked ? "动作锁" : manager->ActionQueued ? "技能队列" : "场景限制");
                JournalPause(guarding ? "防御中" : casting ? "咏唱中" : pausedBySheath ? "收刀暂停" :
                    now < holdUntil ? "输入保护期" : locked ? "动作锁定" : "技能队列或场景限制");
#endif
                SkipElixir(ElixirCheck.Busy);
                SprintWait(guarding ? SprintBlock.Guard : casting ? SprintBlock.Cast :
                    manager->ActionQueued ? SprintBlock.Queue : locked ? SprintBlock.Lock :
                    now < holdUntil ? SprintBlock.Manual : SprintBlock.Pause);
                sprintWindow.Reset();
                if (statsOwner != 0)
                    diagnostics.Wait(guarding ? RotationCheck.Guard : casting ? RotationCheck.Casting :
                        manager->ActionQueued ? RotationCheck.Queue : locked ? RotationCheck.Locked :
                        now < holdUntil ? RotationCheck.Manual : RotationCheck.Other);
                if (fast && !guarding && !pausedBySheath && !manager->ActionQueued &&
                    manager->AreaTargetingActionId == 0 && now >= holdUntil && (casting || locked))
                    nextTick = now + cadence.WatchBusy(now, manager->AnimationLock, manager->CastActionId == 0
                        ? 0 : Math.Max(0, manager->CastTimeTotal - manager->CastTimeElapsed));
                state = client.TerritoryType == Den && !InDuel && !practice ? "狼狱木人自动练习未开启。" :
                    pausedBySheath ? "已收刀，等待拔刀。" : guarding ? "防御中，自动循环暂停。" :
                    now < holdUntil ? "等待手动操作结束。" : "等待技能或队列空闲。";
                return;
            }
            if (stats.Waiting(now, manager->LastHandledActionSequence))
            {
#if JOURNAL
                HealBlocked(player, now, "等待回执");
                JournalPause("等待上次技能回执");
#endif
                if (statsOwner != 0) diagnostics.Wait(RotationCheck.Reply);
                SkipElixir(ElixirCheck.Busy);
                sprintWindow.Reset();
                SprintWait(SprintBlock.Reply);
                state = "等待上一技能回执。";
                return;
            }
            var job = player.ClassJob.RowId;
#if JOURNAL
            JournalPause("");
#endif
            rotationOffset = Preferences.Current.RotationOffsetFor(job, RadarBasicRange(job));
            try { Rotate(manager, player, now); }
            finally { rotationOffset = 0; }
            // All submission paths reserve their own delay. Never shorten it.
            if (fast && nextTick == now + PvpCadence.NormalMs && condition[ConditionFlag.InCombat])
                cadence.WatchGcd(now, GcdRemaining(manager));
        }
        catch (Exception ex) { EndElixirPursuit(); ClearWrath(); Report(ex); }
        finally
        {
            if (previewing) state = ComboHint;
            if (pressed) control.Clear();
            pressed = previewing = false;
        }
    }

    private static uint WarriorAttack(ActionManager* manager, IPlayerCharacter player) =>
        WarriorStep(manager->Combo.Action, manager->Combo.Timer, player.StatusList.Any(s => s.StatusId == 1303));

    private uint NormalAttack(ActionManager* manager, uint job, ulong target)
    {
        if (job == 31) return manager->GetAdjustedActionId(BasicAttack(job));
        if (job != 20) return 0;
        // Read the client's Phantom Rush route, not a second job rotation.
        var route = data.GetExcelSheet<Lumina.Excel.Sheets.ActionComboRoute>().GetRow(55).Action;
        for (var i = 1; i <= route.Count; i++)
        {
            var step = route[i % route.Count].Value;
            // A directional step may still need the separate turn + recheck.
            if (IsHostile(step, job, true) &&
                manager->GetActionStatus(ActionType.Action, step.RowId, target, false, false) is 0 or 565)
                return step.RowId;
        }
        return 0;
    }

    // The game's selected target is only a preference. It is never required
    // for a cast and is never set, cleared or restored by the PvP module.
    private readonly record struct Plan(uint Action, ulong Target, ulong Enemy, bool SkippedOnslaught = false,
        bool SupportOnly = false, bool ExactHeal = false, bool SelectedAid = false, bool GuardedBio = false);

    private bool PlanCombo(ActionManager* manager, IPlayerCharacter player, ulong preferred, bool automatic,
        out Plan plan)
    {
        plan = default;
        var job = player.ClassJob.RowId;
        var actions = data.GetExcelSheet<Skill>();
        if (actions.GetRowOrDefault(BasicAttack(job)) is not { } basic || !IsHostile(basic, job, true))
            return false;

        var candidate = Choose(player, basic, preferred, false, probe: true, opening: automatic);
        var guardedProbe = candidate == null && automatic && probeImmune && Preferences.Current.PvpAvoidGuarded;
        var autoWar = automatic && job == War.Job;
        uint extension = 0;
        if (autoWar && candidate == null)
        {
            candidate = WarriorReach(manager, player, preferred, basic, out extension);
            if (candidate != null && statsOwner != 0) ++diagnostics.AlternateProbes;
        }
        if (autoWar && extension == 0 && candidate != null &&
            (!Preferences.Current.PvpPreferSelected || candidate.GameObjectId != preferred))
        {
            Span<uint> statuses = stackalloc uint[64];
            if (!PvpMitigation.CanFocus(basic.RowId, statuses[..CopyEnemyStatuses(candidate, statuses)]))
                candidate = Choose(player, basic, preferred, false, probe: true, skipGuard: true) ?? candidate;
        }
        var fullMch = Mch.FullMode(automatic, job, Preferences.Current.PvpMachinistAllAttacks);
        if (candidate == null && fullMch && (selectionFailure == 565 || player.StatusList.Any(x => x.StatusId == 3149)))
        {
            // Range hint only. Neither turning nor casting is allowed until
            // Wrath has supplied a valid recommendation for this exact enemy.
            var hint = Mch.AlternateProbe(selectionFailure, manager->GetAdjustedActionId(Mch.Basic));
            if (hint != 0 && actions.GetRowOrDefault(hint) is { } alternative && IsHostile(alternative, job, true))
            {
                var previous = (selectionFailure, probeObstructed, probeImmune, probeDistant);
                candidate = Choose(player, alternative, preferred, false, probe: true);
                if (candidate == null)
                    (selectionFailure, probeObstructed, probeImmune, probeDistant) = previous;
                else if (statsOwner != 0) ++diagnostics.AlternateProbes;
            }
        }
        if (candidate == null && automatic && job == Pld.Job &&
            actions.GetRowOrDefault(Pld.Holy) is { Range: 25 } holy && IsHostile(holy, job, true))
        {
            // Range probe only. It does not spend Holy Spirit or ignore
            // Wrath's missing-HP slider when the target is outside melee.
            candidate = Choose(player, holy, preferred, false, probe: true, opening: true);
            if (candidate != null && statsOwner != 0) ++diagnostics.AlternateProbes;
        }
        if (candidate == null && !fullMch && !autoWar && !(automatic && job == Pld.Job))
        {
            // A combo may currently have a longer reach than its opening step.
            // Full MCH already probes the 50y LB independently. Do not refresh
            // the visible Wrath button repeatedly while no target is available.
            // The hotbar value is only a range hint, never a firing decision.
            var hint = manager->GetAdjustedActionId(SingleTarget);
            if (hint is > 0 and < SingleTarget && actions.GetRowOrDefault(hint) is { } ranged &&
                ranged.Range > basic.Range && IsHostile(ranged, job, automatic))
                candidate = Choose(player, ranged, preferred, false, probe: true);
        }
        // Drill is on its own button. A blocked Charged Blast must not keep
        // an otherwise usable Drill from ever reaching the Wrath weave path.
        if (candidate == null && guardedProbe && fullMch && !waitingForTurn && GcdRemaining(manager) <= 0 &&
            (rejectedAction != Mch.Drill || Environment.TickCount64 >= retryRejected) &&
            manager->GetAdjustedActionId(Mch.Drill) == Mch.Drill &&
            actions.GetRowOrDefault(Mch.Drill) is { } drill && IsHostile(drill, job, true) &&
            Choose(player, drill, preferred, false, probe: true) is { } victim && HasActiveGuard(victim) &&
            manager->GetActionStatus(ActionType.Action, Mch.Drill, victim.GameObjectId) is 0 or 565 &&
            Mch.PlayerSkill(resolver!.Recommend(victim)) &&
            Choose(player, drill, preferred, true, only: victim.GameObjectId) != null)
        {
            plan = new(Mch.Drill, victim.GameObjectId, victim.GameObjectId);
            return true;
        }
        if (guardedProbe && waitingForTurn) return false;
        // A blocked opener can still transform into a lethal skill. This probe
        // grants no cast permission. Re-rank and validate the resolved ID below.
        if (candidate == null && guardedProbe)
            candidate = Choose(player, basic, preferred, false, probe: true, guardHint: true);
        if (candidate == null)
        {
            if (automatic)
            {
                state = "等待射程和视线内可攻击的目标。";
                if (statsOwner != 0)
                    diagnostics.Wait(PvpMatchDiagnostics.Selection(selectionFailure, probeObstructed,
                        probeImmune, probeDistant), selectionFailure);
            }
            return false;
        }

        // Re-rank using the actual skill (e.g. Drill ignores Guard, Bio Blaster
        // has a shorter reach). Never use a recommendation for a different enemy.
        uint nonBasic = 0;
        Plan first = default;
        for (var pass = 0; pass < 2; pass++)
        {
            var enemyId = candidate.GameObjectId;
            var id = resolver!.Recommend(candidate, out var issue);
            if (issue is PvpRecommendationIssue.PvePreset or PvpRecommendationIssue.PveAdjustment)
            {
                if (issue == PvpRecommendationIssue.PvePreset) ++diagnostics.PvePresets;
                else ++diagnostics.PveAdjustments;
                // Only a concrete, wrong-mode row qualifies. Busy, pause and
                // unresolved results must never trigger a substitute attack.
                return RecoverPvpAttack(manager, player, preferred, automatic, enemyId, out plan);
            }
            if (id == 0 || actions.GetRowOrDefault(id) is not { IsPvP: true } row)
            {
                if (automatic)
                {
                    var (reason, description) = issue switch
                    {
                        PvpRecommendationIssue.Busy => (RotationCheck.Busy, "Wrath 临时目标被占用。"),
                        PvpRecommendationIssue.TargetChanged => (RotationCheck.Changed, "Wrath 临时目标已变化。"),
                        PvpRecommendationIssue.Paused => (RotationCheck.Pause, "Wrath 已暂停技能替换。"),
                        _ => (RotationCheck.Missing, "单体键暂无技能，请检查当前职业的 PvP 连击。"),
                    };
                    if (statsOwner != 0) diagnostics.Wait(reason);
                    state = description;
                }
                return false;
            }
            if (automatic && pass == 0 && statsOwner != 0)
                diagnostics.Recommend(Environment.TickCount64, id, enemyId);

            if (automatic && job == PvpBlackMagePolicy.Job && client.TerritoryType == Den && !InDuel)
                return PlanBlackMagePractice(manager, player, candidate, preferred, id, out plan);

            if (automatic && job == Pld.Job)
                return PlanPaladin(manager, player, preferred, enemyId, id, out plan);

            if (automatic && job == Ast.Job && Ast.Card(id))
                return PlanAstCard(manager, player, preferred, id, basic, out plan);

            if (autoWar)
            {
                id = WarriorChoice(manager, player, id, extension);
                if (id == 0 || actions.GetRowOrDefault(id) is not { IsPvP: true } attack)
                {
                    if (statsOwner != 0) diagnostics.Wait(RotationCheck.Skill);
                    state = "等待战士技能就绪或目标进入近战范围。";
                    return false;
                }
                row = attack;
            }

            if (Smn.SkipDash(job, id, automatic))
            {
                id = SummonerRanged(manager, player, preferred, enemyId);
                if (id == 0 || actions.GetRowOrDefault(id) is not { } spell || !IsHostile(spell, job, true))
                {
                    if (statsOwner != 0) diagnostics.Wait(RotationCheck.Skill);
                    state = "等待召唤师远程魔法就绪。";
                    return false;
                }
                row = spell;
            }

            // Avoid a permanent first-hit fallback when a movement skill tops
            // the WAR preset. Only replace it for automatic requests.
            var warrior = WarriorNeedsStep(job, id, automatic);
            var skippedOnslaught = warrior && id == 29079;
            // Wrath's native Monk readiness checks can still use the default
            // target. If that step isn't valid, query the route for this enemy.
            var retryMonk = job == 20 && IsMonkStep(id) &&
                manager->GetActionStatus(ActionType.Action, id, enemyId, false, false) is not (0 or 565);
            // In full mode, all automatic knockbacks must pass TryScatter, even
            // if Wrath recommended Scattergun itself. Manual keys stay unchanged.
            var checkScatter = automatic && job == PvpMachinistPolicy.Job && id == PvpMachinistPolicy.Scatter &&
                Preferences.Current.PvpMachinistAllAttacks;
            if (warrior || retryMonk || checkScatter || (row.ClassJob.RowId == job && UseNormalAttack(job, id) &&
                    (automatic || id == 29484)))
            {
                id = warrior ? WarriorAttack(manager, player) : NormalAttack(manager, job, enemyId);
                if (id is 0 or >= SingleTarget || actions.GetRowOrDefault(id) is not { } replacement ||
                    !IsHostile(replacement, job, true))
                {
                    if (automatic) state = "等待普通连击可用。";
                    return false;
                }
                row = replacement;
            }

            if (id != basic.RowId) nonBasic = id;
            if (automatic && !AllowsOffensiveDash(id))
                return Blocked(id, 0, "当前输出轮次跳过位移");
            var self = AllowSelfRecommendation(id, automatic) && row.ClassJob.RowId == job && row.CanTargetSelf &&
                !row.TargetArea && !row.AffectsPosition && row.ActionCategory.RowId is 2 or 3 or 4;
            if (!self && !IsHostile(row, job, automatic))
            {
                if (automatic && row.ClassJob.RowId == job)
                    return Blocked(id, 0, "推荐为手动技能");
                if (automatic) state = $"「{row.Name}」需手动使用，等待下一次推荐。";
                return false;
            }

            var circle = autoWar && self && id is War.Cyclone or War.Wrath or War.Orogeny;
            var radius = self ? (float)row.EffectRange : 0;
            var button = self ? WrathSelfButton(id) : 0;
            if (button != 0 && !CheckWrathSelf(manager, player, candidate, button, row, out radius))
                return Blocked(id, 0, "自身技能变招、发动条件或覆盖范围已变化");
            // Bloodwhetting is a self buff. A visible melee opponent is enough,
            // including behind the player. Do not turn to use the shield.
            var chosen = Choose(player, self ? basic : row, preferred, automatic && !self, radius,
                probe: button != 0 || autoWar && self && id == War.Bloodwhetting,
                only: button != 0 || autoWar && !circle ? enemyId : 0,
                warriorCircle: circle ? id : 0, frontlinePull: autoWar && extension == War.Blota && FrontlinePull(),
                selfAction: self ? id : 0);
            if (chosen == null)
                return automatic && Blocked(id, selectionFailure, "技能射程、视线或目标状态检查");
            if (chosen.GameObjectId != enemyId)
            {
                if (pass == 0)
                {
                    if (automatic && statsOwner != 0) ++diagnostics.Reranks;
                    if (!self) first = new(id, enemyId, enemyId);
                }
                else if (PvpMachinistPolicy.RestoreFirst(job, first.Enemy, first.Action, enemyId, chosen.GameObjectId) &&
                    actions.GetRowOrDefault(first.Action) is { } original &&
                    Choose(player, original, preferred, automatic, only: first.Enemy) != null)
                {
                    if (automatic && statsOwner != 0) ++diagnostics.Rescued;
                    plan = first;
                    return true;
                }
                candidate = chosen;
                continue;
            }
            plan = new(id, self ? player.GameObjectId : enemyId, enemyId, skippedOnslaught);
            return true;
        }
        return automatic && Blocked(nonBasic != 0 ? nonBasic : basic.RowId, 0, "推荐技能和候选目标反复变化");
    }


    private void Rotate(ActionManager* manager, IPlayerCharacter player, long now)
    {
        escapeRequested = false;
        var visible = visibleTarget();
        if (hasSoftTarget())
        {
            // An explicit cleanse or self-heal never uses a temporary target.
            if (SelfOnlyRecovery(manager, player, now, condition[ConditionFlag.InCombat])) return;
            if (statsOwner != 0) diagnostics.Wait(RotationCheck.SoftTarget);
            SkipElixir(ElixirCheck.Busy);
            sprintWindow.Reset();
            SprintWait(SprintBlock.Manual);
            state = "等待临时选中操作结束。";
            return;
        }
        waitingForTurn = false;
        blockedAction = blockedCode = 0;
        var combat = condition[ConditionFlag.InCombat];
        if (client.TerritoryType == Den && !InDuel)
        {
            PracticeRotation(manager, player, visible, now, combat);
            return;
        }
        if (!InPvpFight) return;
        // A hostile finisher can itself be the opener. Do not start a drink
        // while it is pending, even if the combat flag hasn't arrived yet.
        var warning = CurrentExecutionThreat(Environment.TickCount64);
        if (!combat && warning.Source == 0 && ninjaLockCount != 0 && ExecutionDefenseEnabled)
        {
            // An opener can target a wounded player between fights. Do not
            // extend ordinary Guard, Purify, or job defenses to this case.
            Span<uint> storage = stackalloc uint[64];
            var self = storage[..CopyStatuses(player, storage)];
            if (!PvpAbilityPolicy.Incapacitated(self) && TryExecutionDefense(manager, player, now, self, default)) return;
        }
        // Resolve survival before scanning for drinkers, pursuit, rest, movement or attacks.
        if ((combat || warning.Source != 0) && TrySurvival(manager, player, now, warning, !combat)) return;
        if (!combat && warning.Source == 0 && SelfOnlyRecovery(manager, player, now, false)) return;
        Field? observed = null;
        if (CanTrackElixir && PvpTargetPolicy.BasicAttack(player.ClassJob.RowId) != 0)
        {
            var field = ScanField(manager, player, visible, now, combat, pursue: true);
            observed = field;
            TrackElixir(field);
        }
        else EndElixirPursuit();
        if (warning.Source == 0 && pursuitId == 0 && RotationEnabled && TryElixir(manager, player, now)) return;
        if ((AllSkills || player.ClassJob.RowId == War.Job) && warriorTiming.YieldAttack(now))
        {
            if (statsOwner != 0) diagnostics.Wait(RotationCheck.ExternalReply);
            state = "等待手动或其他来源的技能回执。";
            return;
        }
        if (player.ClassJob.RowId == War.Job && warriorTiming.Waiting(now))
        {
            if (statsOwner != 0) diagnostics.Wait(RotationCheck.Reply);
            state = warriorTiming.ScreamPending(now) ? "等待怒号回血与禁防效果。" : "等待战士技能回执。";
            return;
        }
        if (observed is { Pursuit: not null } active && TryElixirPursuit(manager, active)) return;
        if (combat && player.ClassJob.RowId == PvpDancerPolicy.Job && TryDancerFollow(manager, player, visible, now)) return;
        if (!previewing && combat && TryDefensiveDash(manager, player, visible, now)) return;
        if (combat && AutomaticOffense && HoldForFocus(manager, player, now)) return;
        if (Preferences.Current.PvpAllSkills)
            FullRotation(manager, player, visible, now, combat, observed);
        else
            BasicRotation(manager, player, visible, now);
    }

    private bool SubmitPlan(ActionManager* manager, Plan plan, ulong visible, long now,
        PvpTargetRetry.Aim? prepared = null)
    {
        if (!DuelTargetValid(plan.Enemy)) return true;
        if (data.GetExcelSheet<Skill>().GetRowOrDefault(plan.Action) is not { IsPvP: true } row)
        {
            ++diagnostics.InvalidPlans;
            return false;
        }
        if (ObjectiveBlocksDash(plan.Action, affectsPosition: row.AffectsPosition)) return false;
        var aim = prepared.GetValueOrDefault();
        if (!prepared.HasValue && !PrepareAttack(row, plan.Enemy == plan.Target ? plan.Enemy : 0, now, out aim)) return false;
        if (PvpWhiteMagePolicy.Aid(plan.Action) && !PrepareWhiteMageAid(row, plan.Target, out aim)) return false;
        if (!TravelAllowsSubmission(manager, plan.Action)) return true;
        submitting = true;
        try
        {
            var before = manager->LastUsedActionSequence;
            var requestAt = Environment.TickCount64;
            var sent = PvpDisplacementCatalog.Get(plan.Action).EnemyTargeted ? SendEnemyDash(manager, plan, visible) :
                plan.Action == PvpSagePolicy.Kardia ? SendSageKardia(manager, plan) :
                plan.SelectedAid ? SendSelectedAid(manager, plan.Action, plan.Target) :
                plan.ExactHeal ? SendAstHeal(manager, plan) :
                SendAutomatic(manager, plan.Action, plan.Target);
            if (sent == null)
            {
#if JOURNAL
                JournalCheck(plan.Action,0,"提交前目标或技能状态已变化");
#endif
                state = "目标或技能状态已变化，等待重新检查。";
                return !MayScanAfterVeto(manager, visible, before);
            }
            nextTick = now + 200;
            if (prepared.HasValue) retryFull[plan.Action] = now + (sent.Value ? 450 : 800);
            if (!RecordAttempt(manager, plan.Action, now, before, sent.Value, plan.Enemy, requestAt, aim: aim))
            {
                rejectedAction = plan.Action;
                retryRejected = now + 800;
                Blocked(plan.Action, 0, before != manager->LastUsedActionSequence || manager->ActionQueued ?
                    "请求归属未确认，等待游戏状态稳定" : "技能提交被拒绝");
                DescribeBlock(now);
                return true;
            }
            lastCast = now;
            if (plan.Action == Mch.Bio && sent.Value && manager->LastUsedActionSequence != before &&
                AutomaticOffense && Preferences.Current.PvpMachinistAdvance &&
                Preferences.Current.PvpOffenseDiagnostics && objects.LocalPlayer is { } gunner)
            {
                toolReceipt = (requestAt, gunner.EntityId, client.TerritoryType, manager->LastUsedActionSequence,
                    plan.GuardedBio, false);
                log.Information("[机工士] [工具推进] 已发出毒菌请求 #{Seq}，防御例外 {Guard}，等待游戏确认与空气锚启动。",
                    toolReceipt.Seq, plan.GuardedBio);
            }
            if (PvpDisplacementCatalog.Get(plan.Action).EnemyTargeted)
                nextMove = now + Preferences.Current.PvpDash.DamageIntervalMs;
            if (CurrentJob == PvpBlackMagePolicy.Job && blackMageSubmitted.Add(plan.Action))
                log.Information("[PvP] 黑魔法师首次自动提交「{Name}」({Action})，模式 {Mode}。",
                    data.GetExcelSheet<Skill>().GetRow(plan.Action).Name.ExtractText(useSoftHyphen: false), plan.Action,
                    InDuel ? "狼狱单挑" : AllSkills ? "正式全技能" : client.TerritoryType == Den ? "木人练习" : "Wrath 单体");
            if (CurrentJob == Ast.Job && astrologianSubmitted.Add(plan.Action))
                log.Information("[PvP] 占星首次自动提交「{Name}」({Action})，模式 {Mode}。",
                    data.GetExcelSheet<Skill>().GetRow(plan.Action).Name.ExtractText(useSoftHyphen: false), plan.Action,
                    InDuel ? "狼狱单挑" : AllSkills ? "正式全技能" : client.TerritoryType == Den ? "木人练习" : "Wrath 单体");
            if (plan.Enemy != 0 && AutoMount) diagnostics.Mount.Attacked(now);
            if (plan.Action == Pld.Confiteor) lastConfiteorRequest = now;
            if (plan.Action == War.Scream)
            {
                nextScream = now + 3000;
                ++warriorLimits;
                log.Information("[PvP] 已自动提交原初的怒号。");
            }
            if (plan.Action == Smn.Mountain && ++summonerMountains == 1)
                log.Information("[PvP] 召唤师首次自动提交山崩。");
            if (plan.Action == Smn.Slipstream && ++summonerWinds == 1)
                log.Information("[PvP] 召唤师首次自动提交螺旋气流。");
            if (plan.Action == PvpMachinistPolicy.Spite)
            {
                nextSpite = now + 3000;
                ++limitBreaks;
                log.Information("[PvP] 已自动提交魔弹射手，目标预计在可击倒范围内。");
            }
            if (plan.Action == PvpMachinistPolicy.Scatter && ++scatterShots == 1)
                log.Information("[PvP] 首次自动提交霰弹枪。");
            if (blockedAction != 0 && now >= nextBlockLog)
            {
                nextBlockLog = now + 10000;
                log.Information("[PvP] 推荐技能 {Action} 未就绪，返回值 {Code}，已改用 {Basic}。",
                    blockedAction, blockedCode, plan.Action);
            }
            if (plan.Enemy != 0 && plan.Enemy != visible) ++redirected;
            ++submitted;
            ObserveFocusedCast(plan, now);
            if (visible == 0 && plan.Target == plan.Enemy) ObserveEmptyCast(plan.Action, true);
            state = "自动循环中。";
            return true;
        }
        finally { submitting = false; }
    }

    private bool MayScanAfterVeto(ActionManager* manager, ulong visible, ushort before) =>
        PvpControl.MayScanNext(null, AutomaticOffense && Driving && !completed,
            visibleTarget() == visible && !hasSoftTarget() && InPvp() && Environment.TickCount64 >= holdUntil,
            manager->ActionQueued || manager->AreaTargetingActionId != 0 || manager->AnimationLock > 0,
            before, manager->LastUsedActionSequence);
}
