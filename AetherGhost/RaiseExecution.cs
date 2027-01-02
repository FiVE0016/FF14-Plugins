using System.Collections.Concurrent;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Hooking;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

// Only the framework thread can acquire or advance a raise. Network callbacks enqueue
// value types. Neither a failed call nor a lost reply is permission to cast a second time.
internal sealed unsafe class RaiseExecution : IDisposable
{
    private readonly record struct Receipt(long Time, uint Spell, uint Sequence, uint Error, uint Target, bool Invitation);
    private readonly ConcurrentQueue<Receipt> replies = new();
    private readonly RaiseFlow flow = new();
    private readonly BossActionRejections rejected;
    private readonly RaiseManualQueue manualQueue;
    private readonly RaiseTargets selection;
    private readonly ToolboxPreferences prefs;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IObjectTable objects;
    private readonly ICondition condition;
    private readonly IPluginLog log;
    private readonly IDalamudPluginInterface pi;
    private readonly Func<bool> paused;
    private readonly Hook<ActionManager.Delegates.UseAction> use;
    private readonly Hook<ActionManager.Delegates.UseActionLocation> location;
    private bool disposed, sending, passthrough, preferSwift, hadInstant, castSeen, swiftEffect;
    private uint localId, job, zone;
    private nint recipient;
    private ushort baseline;
    private long nextLog, nextWarning, nextCheck, castEnd, nextDuplicate;
    private int duplicates;
    private const uint Swift = RaiseFlow.Swift;
    [ThreadStatic] private static (uint Spell, ulong Target) dispatch;

    internal static bool FixedTarget(uint spell, ulong target) =>
        spell != 0 && target != 0 && dispatch == (spell, target);
    internal bool Manual => !disposed && prefs.Current.ManageManualRaise && RaisePolicy.Preference(prefs.Current).HasValue;
    internal bool Automatic => !disposed && prefs.Current.ManageAutomaticRaise && RaisePolicy.Preference(prefs.Current).HasValue;
    internal ManualActionPriority? ManualPriority => prefs.ManualActions;
    internal bool ManualPending => Manual && flow.ManualPending(Environment.TickCount64);
    internal bool ReservingInstant => Automatic && flow.ReservingInstant(Environment.TickCount64);
    private bool OutsideDuty => RaisePolicy.OutsideDuty(prefs.Current, condition);
    internal Func<bool>? YieldToEvade { get; set; }
    internal string Status { get; private set; } = "等待复活操作。";

    internal RaiseExecution(IDalamudPluginInterface pi, IFramework framework, IClientState client, ICondition condition,
        IObjectTable objects, RaiseTargets selection, IGameInteropProvider interop, IPluginLog log,
        ToolboxPreferences prefs, Func<bool> paused)
    {
        this.pi = pi;
        this.framework = framework;
        this.client = client;
        this.objects = objects;
        this.condition = condition;
        this.selection = selection;
        this.log = log;
        this.prefs = prefs;
        this.paused = paused;
        manualQueue = new(pi, log, this);
        rejected = new(pi, (action, seq, error) =>
        {
            if (action == Swift || RaiseTargets.IsRaise(action))
                replies.Enqueue(new(Environment.TickCount64, action, seq, error, 0, false));
        });
        try
        {
            location = interop.HookFromAddress<ActionManager.Delegates.UseActionLocation>(
                ActionManager.Addresses.UseActionLocation.Value, AtLocation);
            use = interop.HookFromAddress<ActionManager.Delegates.UseAction>(
                ActionManager.Addresses.UseAction.Value, Use);
            location.Enable();
            use.Enable();
            log.Information("[复活管理] 手动、自动复活保护就绪，手动 {Manual}，自动 {Auto}。", Manual, Automatic);
        }
        catch { Dispose(); throw; }
    }

    internal void Effect(uint caster, uint action, uint target, uint sequence, bool invitation)
    {
        if (caster == 0 || caster != Volatile.Read(ref localId) || disposed) return;
        replies.Enqueue(new(Environment.TickCount64, action, sequence, 0, target, invitation));
    }

    private bool Eligible(ActionManager* m, ActionType type, uint id) =>
        !disposed && !sending && type == ActionType.Action && RaiseTargets.IsRaise(id) &&
        m != null && framework.IsInFrameworkUpdateThread && client.IsLoggedIn && !client.IsPvP;

    private bool Use(ActionManager* m, ActionType type, uint id, ulong target, uint extra,
        ActionManager.UseActionMode mode, uint combo, bool* area)
    {
        var spell = id;
        if (id == Swift && type == ActionType.Action && !disposed && !sending && Manual && m != null &&
            framework.IsInFrameworkUpdateThread && client.IsLoggedIn && !client.IsPvP &&
            !RaiseWrath.InRotation && mode == ActionManager.UseActionMode.None)
        {
            var replacement = m->GetAdjustedActionId(id);
            if (RaiseTargets.IsRaise(replacement)) spell = replacement;
        }
        if (Eligible(m, type, spell))
        {
            try
            {
                var source = RaiseWrath.InRotation || MovementCast.AutomaticSource.Identify(pi) != null
                    ? RaiseSource.External : mode switch
                    {
                        ActionManager.UseActionMode.Macro => RaiseSource.Macro,
                        ActionManager.UseActionMode.Queue => RaiseSource.External,
                        _ => RaiseSource.Manual,
                    };
                if (source == RaiseSource.External ? Automatic : ManagesButton(spell))
                {
                    // Keep intentionally different manual actions, including Thin Air,
                    // Vercure and Wrath's blocked-action sentinel, under their original owner.
                    var adjusted = id != spell || source == RaiseSource.External ? spell : m->GetAdjustedActionId(id);
                    if (adjusted == spell || adjusted == Swift)
                    {
                        if (area != null) *area = false;
                        return Request(source, spell, target, source != RaiseSource.External, false);
                    }
                }
                var prior = passthrough;
                passthrough = true;
                try { return use.Original(m, type, id, target, extra, mode, combo, area); }
                finally { passthrough = prior; }
            }
            catch (Exception error) { Warn(error); return false; }
        }
        return use.Original(m, type, id, target, extra, mode, combo, area);
    }

    internal bool HandleQueuedInput(uint spell, ulong target)
    {
        if (disposed || sending || passthrough || !framework.IsInFrameworkUpdateThread || !InWorld()) return false;
        var auto = RaiseWrath.InRotation || MovementCast.AutomaticSource.Identify(pi) != null;
        if (auto ? !Automatic : !ManagesButton(spell)) return false;
        Request(auto ? RaiseSource.External : RaiseSource.Manual, spell, target, !auto, false);
        return true;
    }

    internal bool SkipWrathRaise(ActionManager* manager)
    {
        if (!framework.IsInFrameworkUpdateThread || !InWorld()) return true;
        var now = Environment.TickCount64;
        if (!flow.MayScanWrath(now)) return true;
        var spell = flow.WaitingSpell;
        if (spell == 0) return false;
        if (objects.LocalPlayer is not { IsDead: false } player) return true;
        var available = Instant(player, spell) ||
            RaiseTargets.CanSwiftcast(spell, player.ClassJob.RowId) && !RaisePolicy.ReserveWrath(prefs.Current) &&
            manager->GetActionStatus(ActionType.Action, Swift, player.GameObjectId) == 0;
        return !flow.CheckWrathInstant(now, available);
    }

    internal bool Candidate(uint spell, ulong target)
    {
        if (!Automatic || !framework.IsInFrameworkUpdateThread || !RaiseTargets.IsRaise(spell)) return true;
        if (OutsideDuty || prefs.WaitingForCountdown || paused()) return false;
        // A filtered candidate is not a second button press or a new action.
        if (!flow.Eligible(Environment.TickCount64, target)) return false;
        if (selection.TryResolve(spell, target, false, out _, out var reason)) return true;
        Note(RaiseSource.Wrath, spell, $"跳过候选 · {reason}", true);
        return false;
    }

    // This is invoked inside Wrath's ordinary output pass only. A blocked,
    // rejected or unready target must not reserve the next damage action.
    internal bool PrioritizeParty(WrathAllianceHealing rotation)
    {
        if (!Automatic || !InWorld() || OutsideDuty || !condition[ConditionFlag.InCombat] ||
            condition[ConditionFlag.Mounted] || condition[ConditionFlag.RidingPillion] ||
            prefs.WaitingForCountdown || paused() || sending ||
            objects.LocalPlayer is not { IsDead: false, IsCasting: false, CurrentHp: > 0 } player ||
            !RaisePolicy.PartyJob(player.ClassJob.RowId)) return false;
        Sync(player);
        var now = Environment.TickCount64;
        var m = ActionManager.Instance();
        if (m == null || m->ActionQueued || m->AreaTargetingActionId != 0) return false;
        if (flow.Active)
        {
            // If RezParty already prepared Swiftcast it keeps ownership. Our
            // fallback never changes its target or starts a second preparation.
            if (flow.Source is not (RaiseSource.Party or RaiseSource.Wrath) ||
                flow.Step is not (RaiseStep.SwiftSent or RaiseStep.Prepared) ||
                !selection.InParty(flow.Target) || !Valid(m, player, now, out var ready)) return false;
            if (flow.Source == RaiseSource.Party && ready)
                return rotation.CanRaiseParty(job, out _) && Send(m);
            if (YieldToEvade?.Invoke() == true) return false;
            return flow.Step == RaiseStep.Prepared || now - flow.SentAt < 1200;
        }
        if (m->AnimationLock > 0 || !flow.Eligible(now, 0) || !selection.HasPartyKo() ||
            !rotation.CanRaiseParty(job, out var supportOnly)) return false;
        var spell = RaiseTargets.ForJob(job);
        var active = HasFreshInstant(player);
        var prefer = RaisePolicy.Preference(prefs.Current) == true;
        var prepare = !active && prefer && m->GetActionStatus(ActionType.Action, Swift, player.GameObjectId) == 0;
        if (!RaisePolicy.PartyInstant(job, active, prefer, prepare) ||
            active && ActionManager.GetAdjustedCastTime(ActionType.Action, spell, true) != 0) return false;
        var candidate = selection.PartyTarget(spell, supportOnly, flow, now, out var transient);
        if (candidate == 0 || manualQueue.Pending() || transient && !RaiseTargets.EndingRecast(m, spell)) return false;
        if (YieldToEvade?.Invoke() == true) return false;
        // Do not let a queued GCD consume Dualcast just before the recast opens.
        if (transient && active) return true;
        return Request(RaiseSource.Party, spell, candidate, prepare, true);
    }

    internal bool ManagesButton(uint id)
    {
        if (!Manual) return false;
        var key = id is 125 or 3603 or 24287 || id == 173 && objects.LocalPlayer?.ClassJob.RowId == 28
            ? "Wrath.Healer" : "Wrath.Caster";
        return prefs.Current.RaiseSettings?.TryGetValue(key, out var option) != true || option?.Previous == null;
    }

    // Independent, already selected casts (including a queued timeline action) never
    // trigger Swiftcast or target substitution. A repeated callback cannot issue a retry.
    private bool AtLocation(ActionManager* m, ActionType type, uint id, ulong target, Vector3* pos, uint extra, byte flags)
    {
        if (passthrough || !Eligible(m, type, id) || !Automatic)
            return location.Original(m, type, id, target, pos, extra, flags);
        try
        {
            // A manual opt-out does not disable the automatic gate for a known
            // rotation. Leave unclassified buttons and manual exceptions alone.
            if (!ManagesButton(id) && !RaiseWrath.InRotation)
            {
                var identified = MovementCast.AutomaticSource.Identify(pi) != null;
                if (identified && OutsideDuty) return false;
                if (!identified || !prefs.Current.InstantRaiseOnly)
                    return location.Original(m, type, id, target, pos, extra, flags);
            }
            if (!Start(m, RaiseSource.External, id, target, false, false, out var ready) || !ready) return false;
            if (objects.LocalPlayer is not { } player) return Fail("本人状态已变化");
            if (!CheckInstant(player, id)) return false;
            var before = m->LastUsedActionSequence;
            var accepted = location.Original(m, type, id, target, pos, extra, flags);
            return Record(m, id, before, accepted);
        }
        catch (Exception error) { Warn(error); return false; }
    }

    // Wrath still selects its candidate using its own effective IPC settings, role and
    // time-dead filters. Cross-party support still owns its own priority and rechecks.
    internal bool Request(RaiseSource source, uint spell, ulong target, bool allowSwift, bool requireInstant)
    {
        if (!framework.IsInFrameworkUpdateThread || !client.IsLoggedIn || client.IsPvP || disposed || sending) return false;
        try
        {
            var m = ActionManager.Instance();
            if (m == null || !Start(m, source, spell, target, allowSwift, requireInstant, out var ready)) return false;
            if (!ready) return flow.Manual && flow.Step is RaiseStep.Ready or RaiseStep.SwiftSent or RaiseStep.Prepared;
            return Send(m);
        }
        catch (Exception error) { Warn(error); return false; }
    }

    private bool Start(ActionManager* m, RaiseSource source, uint spell, ulong target,
        bool allowSwift, bool requireInstant, out bool ready)
    {
        ready = false;
        var manual = source is RaiseSource.Manual or RaiseSource.Macro;
        if (!(manual ? Manual : Automatic) || !RaiseTargets.IsRaise(spell)) return false;
        var now = Environment.TickCount64;
        if (objects.LocalPlayer is not { IsDead: false } player || !InWorld()) return false;
        Sync(player);
        // A Queue replay can also belong to a player. Treat an external source as
        // automation only when we know who issued it, before reserving any action.
        if (!manual && (source != RaiseSource.External || RaiseWrath.InRotation ||
            MovementCast.AutomaticSource.Identify(pi) != null))
        {
            if (OutsideDuty)
            {
                Note(source, spell, "副本外禁止自动复活，未提交即刻或复活", true);
                return false;
            }
            if (prefs.WaitingForCountdown || paused()) return false;
        }
        if (flow.Active)
        {
            if (manual && prefs.Current.ManualActionPriority && !flow.Manual &&
                flow.Step is RaiseStep.SwiftSent or RaiseStep.Prepared && flow.Spell == spell &&
                m->LastUsedActionSequence == baseline && !m->ActionQueued && m->AreaTargetingActionId == 0 &&
                !player.IsCasting && !manualQueue.Pending() &&
                selection.TryCheck(spell, target, source == RaiseSource.Manual, out var requested,
                    out _, out _, out _) && objects.SearchById(requested) is { Address: not 0 } ally &&
                flow.TakePreparation(now, source, spell, requested))
            {
                recipient = ally.Address;
                nextCheck = now;
                ObserveInput(source, spell, requested);
                Note(source, spell, "接手自动复活的即刻准备，已重新核验手动目标，等待本人状态");
                return true;
            }
            if ((source == RaiseSource.Wrath || source == RaiseSource.Alliance && !allowSwift) &&
                flow.Continue(source, spell, target))
            {
                if (!Valid(m, player, now, out ready) || !ready) return false;
                return true;
            }
            Repeated(source, spell);
            return false;
        }
        if (!selection.TryCheck(spell, target, source == RaiseSource.Manual, out var chosen, out var reason, out _, out var transient))
        {
            Note(source, spell, $"目标核验未通过 · {reason}", true);
            return false;
        }
        if (source == RaiseSource.Wrath && RaisePolicy.PartyJob(job) && selection.InParty(chosen) &&
            YieldToEvade?.Invoke() == true) return false;
        if (!flow.Begin(now, source, spell, chosen)) { Repeated(source, spell); return false; }
        recipient = objects.SearchById(chosen)?.Address ?? 0;
        baseline = m->LastUsedActionSequence;
        castSeen = swiftEffect = false;
        castEnd = 0;
        nextCheck = now;
        hadInstant = Instant(player, spell);
        preferSwift = !hadInstant && allowSwift && RaiseTargets.CanSwiftcast(spell, job) &&
            (source == RaiseSource.Wrath ? !RaisePolicy.ReserveWrath(prefs.Current) : RaisePolicy.Preference(prefs.Current) == true) &&
            m->GetActionStatus(ActionType.Action, Swift, player.GameObjectId) == 0;
        if (manualQueue.Pending()) return Fail("已有 BMR 手动动作，保留原队列");
        if (recipient == 0 || m->ActionQueued || m->AreaTargetingActionId != 0 || player.IsCasting)
            return Fail("对象消失或已有玩家动作");
        if (!hadInstant && !preferSwift && (requireInstant || prefs.Current.InstantRaiseOnly))
        {
            if (flow.WaitForWrathInstant(now))
            {
                Note(source, spell, "无可用瞬发，暂缓自动复活候选扫描，未提交动作", true);
                return false;
            }
            return Fail(prefs.Current.InstantRaiseOnly ? "仅瞬发复活，等待本人可用瞬发状态" : "等待真实瞬发状态");
        }
        if (source == RaiseSource.Alliance && allowSwift && !preferSwift) return Fail("跨队即刻条件已变");
        if (manual)
        {
            ObserveInput(source, spell, chosen);
            Note(source, spell, "收到复活输入，已核验并固定目标");
        }
        ready = m->AnimationLock <= 0 && (!transient || preferSwift);
        if (!manual && !ready) { flow.ResetPending(); return false; }
        return true;
    }

    private void ObserveInput(RaiseSource source, uint spell, ulong target) =>
        ManualPriority?.ObserveManual(spell, target, source == RaiseSource.Macro ? "复活宏" : "手动复活");

    private bool Send(ActionManager* m)
    {
        if (objects.LocalPlayer is not { } player || !flow.Active) return false;
        if (flow.Source is RaiseSource.Party or RaiseSource.Wrath && flow.Step == RaiseStep.Prepared &&
            selection.InParty(flow.Target) && YieldToEvade?.Invoke() == true) return false;
        var useSwift = flow.Step == RaiseStep.Ready && preferSwift && !Instant(player, flow.Spell);
        var id = useSwift ? Swift : flow.Spell;
        var target = useSwift ? player.GameObjectId : flow.Target;
        if (m->ActionQueued || m->AreaTargetingActionId != 0 || m->AnimationLock > 0 || player.IsCasting ||
            m->LastUsedActionSequence != baseline) return Fail("出现其他动作");
        if (!useSwift && !Instant(player, id) && RaiseTargets.CanSwiftcast(id, job) && AgentMap.Instance() != null &&
            AgentMap.Instance()->IsPlayerMoving) return Fail("移动中无法读条");
        var status = m->GetActionStatus(ActionType.Action, id, target);
        if (status != 0) return Fail($"{RaiseFlow.Reason(status)}（状态 {status}）");
        if (!useSwift && !CheckInstant(player, id)) return false;
        var before = m->LastUsedActionSequence;
        // Single-target PvE spells only. Use the same execution API as the BossMod
        // queue, once, without handing an unconfirmed request to a second manual queue.
        Vector3 pos = default;
        var prior = dispatch;
        dispatch = (id, target);
        sending = true;
        try
        {
            var accepted = flow.Source is RaiseSource.Party or RaiseSource.Alliance
                ? OwnedGameAction.Location(m,id,target,&pos)
                : m->UseActionLocation(ActionType.Action, id, target, &pos, 0, 0);
            return Record(m, id, before, accepted);
        }
        finally { sending = false; dispatch = prior; }
    }

    private bool Record(ActionManager* m, uint id, ushort before, bool accepted)
    {
        var now = Environment.TickCount64;
        var seq = m->LastUsedActionSequence;
        if (!accepted && before == seq) return Fail($"技能 {id} 提交未受理，无新请求序号");
        baseline = seq;
        var instant = objects.LocalPlayer is { } player && Instant(player, id);
        if (!flow.Commit(now, id, before == seq ? 0u : seq, instant)) return Fail("已结束或超时，停止后续动作");
        Note(flow.Source, id, before == seq ? "已提交，尚未观察到新请求序号" :
            $"已提交，观察到技能请求序号 {seq}，等待游戏确认");
        return true;
    }

    private bool InWorld() => client.IsLoggedIn && !client.IsPvP && !condition[ConditionFlag.BetweenAreas] &&
        !condition[ConditionFlag.BetweenAreas51];

    private bool Instant(IPlayerCharacter player, uint spell) => !prefs.Current.InstantRaiseOnly && flow.Source != RaiseSource.Party
        ? player.StatusList.Any(s => s.StatusId is 167 or 1249)
        : RaisePolicy.NaturalInstant(spell) || HasFreshInstant(player);

    private static bool HasFreshInstant(IPlayerCharacter player)
    {
        foreach (var status in player.StatusList)
            if (RaisePolicy.FreshInstant(status.StatusId, player.ClassJob.RowId, status.RemainingTime)) return true;
        return false;
    }

    // Immediately before either execution API. Do not treat a button replacement,
    // a Swiftcast request or a client-side cast-time override as an active proc.
    private bool CheckInstant(IPlayerCharacter player, uint spell)
    {
        if (!prefs.Current.InstantRaiseOnly && flow.Source != RaiseSource.Party) return true;
        var fresh = HasFreshInstant(player);
        var cast = ActionManager.GetAdjustedCastTime(ActionType.Action, spell, true);
        return RaisePolicy.MaySubmit(true, spell, fresh, cast) ||
            Fail($"仅瞬发复活，未确认可瞬发（有效状态 {fresh}，调整咏唱 {cast} 毫秒）");
    }

    private void Sync(IPlayerCharacter player)
    {
        if (player.EntityId == localId && job == player.ClassJob.RowId && zone == client.TerritoryType) return;
        Reset();
        localId = player.EntityId;
        job = player.ClassJob.RowId;
        zone = client.TerritoryType;
    }

    private void Reset()
    {
        localId = 0;
        flow.Reset();
        replies.Clear();
    }

    private bool Valid(ActionManager* m, IPlayerCharacter player, long now, out bool ready)
    {
        ready = false;
        if (now >= flow.Until) return Fail("等待动作或游戏确认超时");
        // Only these sources can prepare a delayed automatic follow-up. A player
        // may still use an instant, macro or manual raise in the same location.
        if (flow.Source is RaiseSource.Wrath or RaiseSource.Party or RaiseSource.Alliance && OutsideDuty)
            return Fail("已离开副本，停止自动复活后续动作");
        if (flow.Manual ? !Manual : !Automatic || prefs.WaitingForCountdown || paused()) return Fail("协调已关闭或自动暂停");
        if (m->LastUsedActionSequence != baseline || m->ActionQueued || m->AreaTargetingActionId != 0 ||
            player.IsCasting || manualQueue.Pending())
            return Fail("已改用其他动作");
        if (flow.Source == RaiseSource.Party && !selection.InParty(flow.Target)) return Fail("目标已离开小队");
        if (objects.SearchById(flow.Target)?.Address != recipient) return Fail("目标消失或对象已变化");
        if (!selection.TryCheck(flow.Spell, flow.Target, false, out var id, out var reason, out _, out var transient))
            return transient || Fail($"目标复核失败 · {reason}");
        if (id != flow.Target) return Fail("复活目标已改变");
        var instant = Instant(player, flow.Spell);
        if (flow.Step == RaiseStep.SwiftSent)
        {
            if (!instant || !player.StatusList.Any(s => s.StatusId == 167)) return true;
            if (!flow.Prepare(now)) return Fail("即刻已过期");
            Note(flow.Source, Swift, swiftEffect ? "已取得即刻状态" : "已观察到本人即刻状态，未匹配动作回执");
        }
        if ((flow.Step == RaiseStep.Prepared || hadInstant) && !instant) return Fail("瞬发状态已消失");
        ready = m->AnimationLock <= 0 && (!transient || flow.Step == RaiseStep.Ready && preferSwift);
        return true;
    }

    internal void Tick(bool pluginsReady)
    {
        if (disposed) return;
        try
        {
            var now = Environment.TickCount64;
            if (!Manual && !Automatic)
            {
                if (localId != 0 || flow.Active) Reset();
                rejected.Dispose();
                if (pluginsReady && prefs.Current.ManualActionPriority) manualQueue.Refresh(now);
                else manualQueue.Dispose();
                return;
            }
            if (!InWorld() || objects.LocalPlayer is not { IsDead: false } player)
            {
                if (localId != 0 || flow.Active || !replies.IsEmpty) Reset();
                return;
            }
            Sync(player);
            if (pluginsReady)
            {
                rejected.Refresh(now);
                manualQueue.Refresh(now);
            }
            while (replies.TryDequeue(out var e))
            {
                if (!flow.Matches(e.Spell, e.Sequence, e.Time)) continue;
                if (e.Error != 0)
                {
                    if (flow.Sequence != 0 && e.Sequence == flow.Sequence)
                        Fail($"游戏拒绝 {e.Error} · {RaiseFlow.Reason(e.Error)}");
                    continue;
                }
                if (e.Target != (e.Spell == Swift ? localId : (uint)flow.Target)) continue;
                if (e.Spell == Swift)
                {
                    swiftEffect = true;
                    Note(flow.Source, e.Spell, "游戏确认即刻咏唱，等待本人状态");
                }
                else
                {
                    Note(flow.Source, e.Spell, e.Invitation ? "游戏确认复活邀请，未判定目标起身" :
                        "游戏确认技能，未见匹配复活邀请效果");
                    flow.Finish(now, true);
                }
            }
            if (!flow.Active || now < nextCheck) return;
            nextCheck = now + 50;
            var m = ActionManager.Instance();
            if (m == null || now >= flow.Until) { Fail("未收到匹配确认或后续条件超时"); return; }
            if (flow.Step == RaiseStep.RaiseSent)
            {
                if (player.IsCasting && player.CastActionId == flow.Spell)
                {
                    castSeen = true;
                    castEnd = 0;
                }
                else if (castSeen)
                {
                    if (castEnd == 0) castEnd = now;
                    if (now - castEnd > 650) Fail("读条结束后未见匹配回执");
                }
                else if (now - flow.SentAt > 2350) Fail("未见本人读条或游戏确认");
                return;
            }
            if (Valid(m, player, now, out var ready) && ready && flow.Manual) Send(m);
        }
        catch (Exception error) { Warn(error); }
    }

    private bool Fail(string reason)
    {
        if (flow.Active)
        {
            Note(flow.Source, flow.Spell, $"停止并退避 · {reason}", flow.Expected == 0);
            flow.Finish(Environment.TickCount64, false);
        }
        return false;
    }

    private void Repeated(RaiseSource source, uint id)
    {
        duplicates++;
        var now = Environment.TickCount64;
        if (now < nextDuplicate) return;
        nextDuplicate = now + 1500;
        Note(source, id, $"重复拦截 · 正在处理或退避中（累计 {duplicates}）");
    }

    private void Note(RaiseSource source, uint spell, string text, bool limited = false)
    {
        var now = Environment.TickCount64;
        if (limited && now < nextLog) return;
        if (limited) nextLog = now + 1500;
        var label = source switch
        {
            RaiseSource.Manual => "手动入口", RaiseSource.Macro => "宏",
            RaiseSource.Wrath => "Wrath 自动", RaiseSource.Alliance => "机灵跨队",
            RaiseSource.Party => "同队瞬发优先",
            _ => "外部或已有队列",
        };
        Status = $"{label} · 技能 {spell} · {text}";
        if (prefs.Current.RaiseDiagnostics) log.Information("[复活诊断] {Status}", Status);
    }

    private void Warn(Exception error)
    {
        flow.Finish(Environment.TickCount64, false);
        var now = Environment.TickCount64;
        if (now < nextWarning) return;
        nextWarning = now + 10000;
        log.Warning("[复活管理] 已中止本次复活。{Error}", DiagnosticPrivacy.Error(error));
    }

    public void Dispose()
    {
        disposed = true;
        try { use?.Dispose(); }
        finally
        {
            try { location?.Dispose(); }
            finally
            {
                try { manualQueue.Dispose(); }
                finally { rejected.Dispose(); Reset(); }
            }
        }
    }
}
