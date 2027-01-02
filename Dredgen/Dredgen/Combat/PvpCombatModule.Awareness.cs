using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly record struct TacticalEffect(long At, uint Source, uint Target, uint Action, ulong Sequence);
    private const int TacticalCapacity = 192;
    private readonly Queue<TacticalEffect> tacticalQueue = new(TacticalCapacity);
    // Keep multi-target damage separate from single-target focus votes.
    private readonly record struct PressureHit(long At, uint Source, uint Target, bool Primary);
    private readonly Queue<PressureHit> pressureQueue = new(TacticalCapacity);
    private volatile bool collectPressure;
    private volatile uint tacticalSelf;
    private int tacticalGeneration;
    private uint tacticalZone, soundOnlyOwner, soundOnlyZone;
    internal int RadarLockCount => radarAlert?.LockCount ?? 0;
    private System.Numerics.Vector2 tacticalOrigin;
    internal (uint Zone, System.Numerics.Vector2 Origin) TacticalMapCenter => (tacticalZone, tacticalOrigin);
    private long nextTacticalScan, nextTacticalWarning;
    internal PvpAwareness Awareness { get; } = new();

    // A hint never starts movement. Use the same live providers and occupancy
    // checks as pursuit, and reject points on a different floor.
    private sealed partial class PvpGround
    {
        private readonly NavigationChannel nav = new(api.GetIpcSubscriber<Vector2, Vector3?>("Navex.Query.ResolveWorldXZ"));
        private readonly NavigationChannel precise = new(api.GetIpcSubscriber<Vector3, Vector3, Vector3?>("Navex.Query.Ground.NearestPoint"));
        private readonly NavigationChannel ground = new(api.GetIpcSubscriber<bool>("Navex.Nav.IsGroundReady"));
        private readonly NavigationChannel building = new(api.GetIpcSubscriber<bool>("Navex.Nav.IsBuilding"));
        private readonly NavigationChannel vna = new(api.GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint"));
        private readonly NavigationChannel nearest = new(api.GetIpcSubscriber<Vector3, float, float, Vector3?>("MappingTheRealm.GetNearestPointOnMesh"));
        private readonly NavigationChannel mesh = new(api.GetIpcSubscriber<(uint, bool, bool, bool, bool, float)>("MappingTheRealm.GetMeshStatus"));

        private static T? Bind<T>(NavigationChannel channel, Assembly a) where T : Delegate =>
            channel.Handler is T f && f.Method.Module.Assembly == a ? f : null;

        internal Vector3? Sample(Vector3 floor, bool layered, uint area)
        {
            if (Active || area == 0 || area != territory() || !TryRead(out var state, out var providers) || state.Yield)
                return null;
            Vector3? Sparrow(Vector3 point, float xz, float y) =>
                providers.Sparrow is { } sp && state.Sparrow.State == NavigationState.Idle
                    ? sparrow.Nearest(sp, point, xz, y) : null;
            Func<Vector2, Vector3?>? flat = null;
            Func<Vector3, Vector3, Vector3?>? spatial = null;
            if (providers.Navex is { } n && state.Navex.State == NavigationState.Idle &&
                Bind<Func<bool>>(ground, n)?.Invoke() == true && Bind<Func<bool>>(building, n)?.Invoke() == false)
            {
                flat = Bind<Func<Vector2, Vector3?>>(nav, n);
                spatial = Bind<Func<Vector3, Vector3, Vector3?>>(precise, n);
            }
            Vector3? Vnav(Vector3 point, float xz, float y) =>
                providers.Vnav is { } v && state.Vnav.State == NavigationState.Idle
                    ? Bind<Func<Vector3, float, float, Vector3?>>(vna, v)?.Invoke(point, xz, y) : null;
            Vector3? Realm(Vector3 point, float xz, float y)
            {
                if (providers.Realm is not { } r || state.Realm.State != NavigationState.Idle ||
                    Bind<Func<(uint, bool, bool, bool, bool, float)>>(mesh, r)?.Invoke() is not
                        { Item2: true, Item5: false } status || status.Item1 != area) return null;
                return Bind<Func<Vector3, float, float, Vector3?>>(nearest, r)?.Invoke(point, xz, y);
            }
            return PvpAwareness.MeshPoint(floor, layered, flat, spatial, Vnav, Realm, Sparrow);
        }
    }

    private bool? RetreatClear(Vector3 origin, Vector3 end)
    {
        // Reject walls and missing floors before touching any optional service.
        // Check halfway as well, so an isolated platform is not a valid exit.
        if (!TryPvpGround(origin, Vector3.Lerp(origin, end, .5f), 4, out var mid) ||
            !TryPvpGround(origin, end, 7, out var floor) ||
            MathF.Abs(mid.Y - origin.Y) > 1.25f || MathF.Abs(floor.Y - mid.Y) > 1.25f ||
            !GroundLineClear(mid, floor)) return false;
        var layered = MathF.Abs(floor.Y - origin.Y) > .5f;
        foreach (ref readonly var c in Awareness.Contacts)
            if (c.DistanceSquared < 144 && MathF.Abs(c.HeightDelta) > 2) { layered = true; break; }
        // At most one candidate reaches IPC per scan. A missing/ambiguous
        // mesh is not evidence of an obstacle and must not produce a new hint.
        return GroundNavigation.Sample(floor, layered, tacticalZone) != null ? true : null;
    }

    // This receiver can run on a network thread. Never store native pointers, resolve
    // objects or inspect the game sheets here. Drop excess events instead of blocking a frame.
    private void QueueTacticalEffect(uint source, ActionEffectHandler.Header* header,
        ActionEffectHandler.TargetEffects* effects, GameObjectId* targets)
    {
        try
        {
            var generation = Volatile.Read(ref tacticalGeneration);
            var self = tacticalSelf;
            var feed = threatFeed;
            var tactical = self != 0 && source != self;
            if (!tactical && feed == 0 || source is 0 or 0xE0000000 || header == null || header->ActionType != 1)
                return;
            var action = header->ActionId;
            if (tactical)
            {
                if (PvpExecutionDefense.Supported(action))
                    QueueExecutionDefense(generation, self, source, header, effects, targets);
                QueueArrival(generation, self, source, header, effects, targets);
                if (collectSpiteHeals) QueueSpiteHeals(generation, self, header, effects, targets);
            }
            var sequence = PvpAwareness.ObservationKey(action, header->SourceSequence, header->GlobalSequence,
                header->NumTargets > 0 && targets != null && effects != null);
            var observed = (feed & ObserveCooldowns) != 0 ? PvpThreatView.Receipt(action,
                header->SourceSequence, header->GlobalSequence, header->NumTargets > 0 && targets != null && effects != null) : 0;
            var trackHits = (feed & ObserveFocus) != 0;
            uint primary = 0, damaged = 0;
            Span<uint> victims = stackalloc uint[32];
            var scanPressure = tactical && collectPressure;
            var n = 0;
            if ((tactical || trackHits) && effects != null && targets != null)
            {
                var count = Math.Min((int)header->NumTargets, 32);
                for (var i = 0; i < count && (scanPressure || damaged == 0 || trackHits && primary == 0); ++i)
                {
                    var id = targets[i].ObjectId;
                    var main = trackHits && PvpThreatView.Primary(id, header->AnimationTargetId.ObjectId, header->NumTargets);
                    if (id is 0 or 0xE0000000 || id == source || !main && !scanPressure && id != self && count != 1) continue;
                    foreach (var effect in effects[i].Effects)
                    {
                        if (effect.Type is not (3 or 5 or 6) || (effect.Param4 & 0x80) != 0 ||
                            effect.Value == 0 && ((effect.Param4 & 0x40) == 0 || effect.Param3 == 0)) continue;
                        if (main) primary = id;
                        if (id == self || count == 1) damaged = id;
                        if (scanPressure && id != self) victims[n++] = id;
                        break;
                    }
                }
            }
            if (observed == 0 && primary == 0 && (!tactical || sequence == 0 && damaged == 0 && n == 0)) return;
            lock (tacticalQueue)
            {
                if (generation != tacticalGeneration || self != tacticalSelf) return;
                var at = Environment.TickCount64;
                if (feed == threatFeed && (observed != 0 || primary != 0))
                {
                    if (threatQueue.Count >= TacticalCapacity) threatQueue.Dequeue();
                    threatQueue.Enqueue(new(at, source, primary, action, observed,
                        header->AnimationTargetId.ObjectId is 0 or 0xE0000000));
                }
                if (!tactical) return; // Never feed manual or one-key actions back to the rotation.
                for (var i = 0; i < n; ++i)
                {
                    if (pressureQueue.Count >= TacticalCapacity) pressureQueue.Dequeue();
                    pressureQueue.Enqueue(new(at, source, victims[i], header->NumTargets == 1 || victims[i] == header->AnimationTargetId.ObjectId));
                }
                if (sequence == 0 && damaged == 0) return;
                if (tacticalQueue.Count >= TacticalCapacity) tacticalQueue.Dequeue();
                tacticalQueue.Enqueue(new(Environment.TickCount64, source, damaged, action, sequence));
            }
        }
        catch (Exception) { /* Optional observations cannot affect action processing. */ }
    }

    private void ResetAwareness()
    {
        ResetLimitSafety();
        wildfireTarget = default;
        teamEpoch = Environment.TickCount64;
        sight.Clear();
        tacticalSelf = tacticalZone = soundOnlyOwner = soundOnlyZone = 0;
        nextTacticalScan = 0;
        lock (tacticalQueue)
        {
            Interlocked.Increment(ref tacticalGeneration);
            tacticalQueue.Clear();
            pressureQueue.Clear();
            threatFeed = 0;
            threatQueue.Clear();
            arrivals.Clear();
            spiteHeals.Clear();
            collectSpiteHeals = false;
            incomingLimits.Clear();
            collectArrivals = false;
            collectPressure = false;
        }
        radarAlert.Reset();
        StopRadarEvents();
        Awareness.Reset();
        engagePressure = default;
        nextDiveTrace = 0;
        Threats.Reset();
        nextThreatLog = nextPriorityLog = 0;
        lastThreat = default;
        ResetExecutionDefense();
    }

    private void RefreshAwareness(long now)
    {
        try
        {
            var cfg = Preferences.Current;
            var enabledCues = cfg.RadarCues;
            var sound = enabledCues != RadarCue.None && (RotationEnabled || Mode == PvpControlMode.OneKey);
            var show = cfg.PvpTacticalHud && (RotationEnabled || now - Interlocked.Read(ref lastMapRead) is >= 0 and <= 300);
            var flags = new PvpThreatView.Options(show && cfg.PvpCooldownWatch, show && cfg.PvpBurstWatch,
                show && cfg.PvpLockLinks, show && cfg.PvpFocusLinks,
                RotationEnabled && cfg.PvpHighThreat && cfg.PvpAllSkills);
            var monitor = flags.Enabled;
            // Maps can listen independently of the rotation. The existing combat
            // snapshot and all automatic consumers stay disabled in this mode.
            var passive = !RotationEnabled;
            if (passive && !sound && !monitor || disposed || completed || !client.IsLoggedIn || !InPvpFight ||
                !(monitor || cfg.PvpEnemyWatch || cfg.PvpRadar || cfg.PvpPredictGuard || cfg.PvpRetreat || cfg.PvpSmartBurst ||
                  ExecutionDefenseEnabled || cfg.PvpFocusDefense || cfg.PvpRecoveryBudget ||
                  cfg.PvpTeamAssist || cfg.PvpResourceRead || cfg.PvpComboFollow || cfg.PvpSmartFinisher ||
                  cfg.PvpSmartRecovery && cfg.PvpAllSkills ||
                  cfg.PvpMeleeRetreat && cfg.PvpAutoDash && CurrentJob is 30 or 41 ||
                  cfg.PvpAllSkills && (cfg.PvpBlackMageDrain || cfg.PvpBlackMageElements) && CurrentJob == PvpBlackMagePolicy.Job ||
                  cfg.PvpSmartFocus || cfg.PvpSmartLimit || cfg.PvpExecute || cfg.PvpAvoidGuarded ||
                  cfg.PvpBurstAfterGuard || cfg.PvpManualGuard || cfg.PvpLimitSafety || cfg.PvpImpactPrediction || cfg.PvpOffenseRecheck && cfg.PvpMovingSight) ||
                condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
                condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78] ||
                condition[ConditionFlag.OccupiedInCutSceneEvent] ||
                ActionManager.MemberFunctionPointers.ClassifyTarget == null ||
                objects.LocalPlayer is not IPlayerCharacter { IsDead: false, CurrentHp: > 0, MaxHp: > 0,
                    EntityId: not (0 or 0xE0000000), Address: not 0 } player)
            {
                if (tacticalSelf != 0 || soundOnlyOwner != 0 || Awareness.Active) ResetAwareness();
                return;
            }
            if (tacticalSelf != 0 && (passive || tacticalSelf != player.EntityId || tacticalZone != client.TerritoryType) ||
                soundOnlyOwner != 0 && (!passive || soundOnlyOwner != player.EntityId || soundOnlyZone != client.TerritoryType))
                ResetAwareness();
            if (!sound && radarAlert.Active)
            {
                radarAlert.Reset();
                StopRadarEvents();
            }
            if (now < nextTacticalScan) return;
            nextTacticalScan = now + 100;
            var origin = player.Position;
            var scan = passive && !monitor ? 0 : DistanceFor(cfg.PvpDistances.TacticalMode, cfg.PvpDistances.Tactical);
            if (passive)
            {
                soundOnlyOwner = player.EntityId;
                soundOnlyZone = client.TerritoryType;
            }
            else
            {
                tacticalZone = client.TerritoryType;
                tacticalSelf = player.EntityId;
                Awareness.BeginScan(now, player.Rotation, scan);
                tacticalOrigin = new(origin.X, origin.Z);
            }
            var radar = cfg.PvpRadar && cfg.PvpTacticalHud;
            var frontline = !passive && radar &&
                data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(tacticalZone)
                    is { IsPvpZone: true, TerritoryIntendedUse.RowId: 18 };
            var sheet = data.GetExcelSheet<Skill>();
            var job = player.ClassJob.RowId;
            var basic = radar ? RadarBasicSkill(job) : null;
            var radarRange = radar ? cfg.RadarRangeFor(job, RadarBasicRange(job)) : 0;
            var visibleOnly = sound && cfg.PvpRadarSoundVisibleOnly;
            bool? pain = null;
            Span<uint> inRange = stackalloc uint[128];
            var inRangeCount = 0;
            var watchLocks = (enabledCues & RadarCue.Locked) != 0;
            Span<uint> targeting = stackalloc uint[128];
            var targetingCount = 0;
            var self = player.GameObjectId;
            var owner = player.EntityId;
            var trackSight = !passive && (UseMovingSight ||
                job == PvpBlackMagePolicy.Job && cfg.PvpAllSkills && cfg.PvpBlackMageElements && AutomaticOffense);
            if (trackSight) sight.Sample(now, self, origin);
            else sight.Clear();
            var occupied = RadarCue.None;
            PrepareThreats(now, owner, job, flags, monitor ? (uint)visibleTarget() : 0);
            var watchNinja = !passive && cfg.PvpNinjaPreheal && cfg.PvpAutoRecuperate && AutomaticOffense;
            ninjaLockCount = 0;
            Span<uint> statusBuffer = stackalloc uint[64];
            foreach (var obj in objects.CharacterManagerObjects)
            {
                if (obj is not IPlayerCharacter { IsDead: false, CurrentHp: > 0, MaxHp: > 0,
                        EntityId: not (0 or 0xE0000000), Address: not 0 } other || other.EntityId == owner ||
                    !IsDuelOpponent(other.EntityId)) continue;
                var delta = other.Position - origin;
                var distanceSquared = delta.X * delta.X + delta.Z * delta.Z;
                if (trackSight && distanceSquared <= 60 * 60 && other.IsTargetable)
                    sight.Sample(now, other.GameObjectId, other.Position);
                var observe = monitor && distanceSquared <= scan * scan;
                var watched = !passive && distanceSquared <= scan * scan;
                var checkRange = sound && distanceSquared <= radarRange * radarRange;
                // Only an actual, loaded enemy player's current target counts.
                // No range, cover, damage history or remote map marker infers a lock.
                var ninja = watchNinja && distanceSquared <= 24 * 24 && other.ClassJob.RowId == 30;
                if (!watched && !observe && !checkRange && !watchLocks && !ninja) continue;
                var aim = other.TargetObjectId;
                var aiming = self is not (0 or 0xE0000000) && aim == self;
                if (!watched && !observe && !checkRange && !((watchLocks || ninja) && aiming)) continue;
                var character = (Character*)other.Address;
                var enemy = InDuel || ActionManager.ClassifyTarget(character) == ActionManager.TargetCategory.Enemy;
                if (ninja && aiming && enemy && ninjaLockCount < ninjaLocks.Length)
                    ninjaLocks[ninjaLockCount++] = other.EntityId;
                if (watchLocks && enemy && aiming && targetingCount < targeting.Length)
                    targeting[targetingCount++] = other.EntityId;
                if (!watched && !observe && !(checkRange && enemy)) continue;
                // In display-only mode, lock/impact links need no status lists or native raycasts.
                var readStatuses = watched && (enemy || radar) ||
                    enemy && (checkRange || observe && (flags.Evaluate || flags.Cooldowns));
                var effects = statusBuffer[..(readStatuses ? CopyStatuses(other, statusBuffer) : 0)];
                var guarding = PvpGuardPolicy.Guarded(effects);
                if (watched && enemy && statsOwner != 0) guardWatch.Observe(other.EntityId, other.ClassJob.RowId, now, guarding);
                var protectedTarget = enemy && (PvpMitigation.IsInvulnerable(effects) || effects.Contains(3119u) ||
                    effects.Contains(3248u) || !other.IsTargetable);
                if (observe)
                {
                    var cast = flags.Evaluate && enemy && other.IsCasting && (uint)other.CastActionType == 1 &&
                        other.CurrentCastTime < other.TotalCastTime ? other.CastActionId : 0;
                    Threats.Add(other.EntityId, other.ClassJob.RowId, enemy, (uint)aim, distanceSquared, guarding,
                        protectedTarget, effects, cast);
                }
                var inside = (watched || checkRange) && radar && enemy && distanceSquared <= radarRange * radarRange;
                var blocked = false;
                var terrainBlocked = false;
                var heightBlocked = false;
                var rangeBlocked = false;
                PvpRadarSight radarSight = default;
                if (inside)
                {
                    if (!guarding)
                    {
                        if (effects.Contains(3119u)) pain ??= player.StatusList.Any(s => s.StatusId == 3120);
                        blocked = PvpRadarSight.Protected(effects, other.IsTargetable, pain == true);
                    }
                    var checkCover = !guarding && !blocked;
                    if (sound || checkCover)
                    {
                        radarSight = CheckRadarSight(player, other, basic, radarRange, checkCover);
                        // Only positive sight evidence may produce a dashed rim. Keep status and Guard
                        // solid even when the optional sound filter also encounters cover.
                        terrainBlocked = checkCover && radarSight.TerrainBlocked;
                        heightBlocked = checkCover && radarSight.HeightBlocked;
                        rangeBlocked = checkCover && radarSight.RangeBlocked;
                        blocked |= radarSight.Blocked;
                    }
                }
                var added = watched && Awareness.Add(other.EntityId, other.ClassJob.RowId, delta.X, delta.Z, Health(other), enemy,
                    aiming, guarding, protectedTarget,
                    PvpRadarColors.TeamFor(frontline, character->Battalion), blocked, delta.Y, terrainBlocked,
                    drinkingElixir: radar && cfg.PvpShowElixirOutline && enemy && DrinkingElixir(other),
                    heightBlocked: heightBlocked, rangeBlocked: rangeBlocked);
                if (added && !enemy && cfg.PvpTeamAssist && cfg.PvpSmartFocus && cfg.PvpFocusFire)
                    Awareness.AllyAim(other.EntityId, (uint)aim);
                if ((added || !watched) && sound && inside)
                {
                    occupied |= radarSight.Occupancy(guarding, blocked);
                    if (radarSight.Entry(visibleOnly) && inRangeCount < inRange.Length) inRange[inRangeCount++] = other.EntityId;
                }
            }
            if (monitor) CompleteThreats(now, flags, cfg.PvpThreatDiagnostics, sheet);
            if (!passive)
            {
                if (trackSight) sight.Prune(now);
                collectArrivals = UseArrival;
                collectSpiteHeals = job == PvpMachinistPolicy.Job && cfg.PvpImpactPrediction &&
                    cfg.PvpSmartFinisher && AutomaticOffense;
                var assist = cfg.PvpTeamAssist && cfg.PvpSmartFocus && cfg.PvpFocusFire && AllSkills;
                var trackPressure = cfg.PvpImpactPrediction && cfg.PvpExecute && AllSkills;
                collectPressure = trackPressure || assist;
                Span<PressureHit> pressureHits = stackalloc PressureHit[TacticalCapacity];
                var n = 0;
                Span<TacticalEffect> pending = stackalloc TacticalEffect[TacticalCapacity];
                var count = 0;
                lock (tacticalQueue)
                {
                    while (tacticalQueue.TryDequeue(out var e)) pending[count++] = e;
                    while (pressureQueue.TryDequeue(out var hit)) pressureHits[n++] = hit;
                }
                if (collectPressure)
                    foreach (var hit in pressureHits[..n])
                    {
                        if (assist && hit.Primary)
                            Awareness.TeamHit(Math.Min(hit.At, now), hit.Source, hit.Target);
                        if (trackPressure && now - hit.At <= PvpFinisherPolicy.ImpactMs &&
                            finisherHistory.TryGetValue(hit.Target, out var victim) &&
                            objects.SearchById(hit.Source) is IPlayerCharacter)
                            victim.ObservePressure(Math.Min(hit.At, now), hit.Source);
                    }
                var at = Environment.TickCount64;
                foreach (var effect in pending[..count])
                {
                    if (at - effect.At > PvpFocusTracker.WindowMs) continue;
                    var stamp = Math.Min(effect.At, now);
                    if (effect.Sequence != 0) Awareness.Used(stamp, effect.Source, effect.Action, effect.Sequence);
                    if (effect.Target == 0) continue;
                    var single = effect.Target != tacticalSelf && sheet.GetRowOrDefault(effect.Action) is { } row && FocusAction(row);
                    Awareness.Hit(stamp, effect.Source, effect.Target, tacticalSelf, single);
                }
                Awareness.Complete(Health(player));
                if (cfg.PvpRetreat && Awareness.Retreat)
                {
                    try { Awareness.CheckRetreat(origin, RetreatClear); }
                    catch (Exception) { /* Optional mesh failures must never reset combat awareness. */ }
                }
                if (cfg.PvpAutoDash && cfg.PvpFocusDefense && cfg.PvpRetreat && Mode == PvpControlMode.Automatic)
                    engagePressure.Observe(now, PvpGuardPolicy.Guarded(statusBuffer[..CopyStatuses(player, statusBuffer)]),
                        Awareness.Targeting, Awareness.Attackers);
                else engagePressure = default;
            }
            if (sound)
            {
                var periods = new PvpRadarAlert.Intervals(
                    cfg.RawTone(RadarCue.Enter).IntervalMs, cfg.RawTone(RadarCue.Exit).IntervalMs,
                    cfg.RawTone(RadarCue.Stay).IntervalMs, cfg.RawTone(RadarCue.Blocked).IntervalMs,
                    cfg.RawTone(RadarCue.Locked).IntervalMs);
                var cues = radarAlert.ObserveTimed(now, job, inRange[..inRangeCount], occupied, enabledCues,
                    cfg.PvpRadarIndependentSounds, targeting[..targetingCount], periods, cfg.RadarSoundOrder);
                soundBus?.StopInactive(occupied | (radarAlert.LockCount > 0 ? RadarCue.Locked : RadarCue.None));
                if (cues != RadarCue.None) PlayRadarCues(cfg, cues);
            }
        }
        catch (Exception ex)
        {
            ResetAwareness();
            nextTacticalScan = now + 2000;
            if (now < nextTacticalWarning) return;
            nextTacticalWarning = now + 15000;
            log.Warning("[PvP] 战场态势暂不可用，继续常规循环。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }
}
