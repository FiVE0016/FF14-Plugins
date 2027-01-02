using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using Skill = Lumina.Excel.Sheets.Action;
using Territory = Lumina.Excel.Sheets.TerritoryType;
using Contact = LocalToolkit.PvpAwareness.Contact;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace LocalToolkit;

internal sealed record PvpMapFrame(uint Zone, Vector3 Self, float Rotation, int Range, Contact[] Players)
{
    // These positions are map-only. Never feed them into combat or threat scans.
    internal PvpFieldMarker[] Field = [];
    // Draw-thread accounting only, after projection and before final window occlusion.
    internal readonly record struct DrawCounts(int Slots, int ViaContact, int Direct, int Outside, int Other, int Fallback);
    internal DrawCounts LastDraw;
    internal PvpWorqorSites.Site[] Sites = [];
    internal PvpRadarTeam OwnTeam;
    internal int HomeSide;
    internal PvpCrystalCourse.Sample? Crystal;
    internal PvpMapSettings Display = PvpMapSettings.Default;
    internal RadarAxes? SquareView;
    internal bool HasField => Field.Length != 0 || Sites.Length != 0 || !PvpBaseZones.For(Zone).IsEmpty;
    internal float MiniRange;
    internal Vector2 Look;
    internal bool NativeZoom;

    internal static Contact Move(in Contact previous, uint id, Vector3 delta) =>
        previous.Id == id && id != 0 && float.IsFinite(delta.LengthSquared())
            ? previous with { X = delta.X, Z = delta.Z, HeightDelta = delta.Y } : default;
}

internal sealed unsafe partial class PvpCombatModule
{
    private long nextFieldWarning, nextFieldSummary, nextAreaDraw, nextMiniDraw;
    private uint drawZone;
    private (uint Zone, bool Viewer, bool AreaSeen, string Area, string Mini) layerState;
    private long lastLayerReport;

    internal void ReportMapLayers(uint zone, bool viewer, bool areaSeen, string area, string mini)
    {
        if (completed || !Preferences.Current.PvpMap.FieldDiagnostics) return;
        var now = Environment.TickCount64;
        var state = (zone, viewer, areaSeen, area, mini);
        if (zone == layerState.Zone && now - lastLayerReport < (state == layerState ? 30000 : 2000)) return;
        layerState = state;
        lastLayerReport = now;
        // This is a UI-thread check of the actual addon, including while temporarily
        // showing the original map. Marker cache presence does not imply visibility.
        bool? open = areaSeen;
        if (!areaSeen)
        {
            try { open = NativeAreaOpen(); }
            catch { open = null; }
        }
        log.Information("[地图接管] 区域 {Zone}，全局页近两帧绘制 {Viewer}，原生大图可见 {Open}，大图 {Area}，小图 {Mini}。结果在窗口遮挡前。",
            zone, viewer, open.HasValue ? open.Value ? "是" : "否" : "未知", area, mini);
    }

    internal void ReportFieldDraw(PvpMapFrame frame, bool small)
    {
        if (completed || !frame.Display.FieldMarkers || !frame.Display.FieldDiagnostics ||
            PvpMapSheet.Find(frame.Zone) is not { IsLargeBattle: true }) return;
        if (drawZone != frame.Zone)
        {
            nextAreaDraw = nextMiniDraw = 0;
            drawZone = frame.Zone;
        }
        ref var due = ref (small ? ref nextMiniDraw : ref nextAreaDraw);
        var now = Environment.TickCount64;
        if (now < due) return;
        due = now + 30000;
        var counts = frame.LastDraw;
        log.Information("[标记绘制] 区域 {Zone} {Map}，槽位 {Slots}，沿用附近角色 {Via}，单独绘制 {Direct}，视野外 {Outside}，其他标记 {Other}，未分类符号 {Fallback}。计数在窗口遮挡前。",
            frame.Zone, small ? "小地图" : "大地图", counts.Slots, counts.ViaContact, counts.Direct,
            counts.Outside, counts.Other, counts.Fallback);
    }
    private uint fieldSummaryZone;
    private PvpMapDirector? mapDirector;

    private (uint Zone, uint Owner, int Side) wingsHome;

    private int MapHomeSide(uint zone, IPlayerCharacter self, Vector3 position)
    {
        if (completed) return 0;
        if (zone is not (729 or 791))
            return mapDirector?.Zone == zone && crystalLocal == self.EntityId ? crystalHome : 0;

        // Rival Wings does not publish Grand Company crests. Only a player
        // in their spawn before the start or under spawn protection identifies
        // a side. The ordering of the two bases differs between the maps.
        if (wingsHome.Zone == zone && wingsHome.Owner == self.EntityId) return wingsHome.Side;
        if (self.IsDead || self.CurrentHp == 0) return 0;
        var zones = PvpBaseZones.For(zone);
        for (var i = 0; i < zones.Length; ++i)
        {
            if (!zones[i].Contains(new(position.X, position.Z))) continue;
            if (duties.IsDutyStarted && !self.StatusList.Any(s => s.StatusId == 895)) return 0;
            wingsHome = (zone, self.EntityId, i + 1);
            return i + 1;
        }
        return 0;
    }

    private void ReleaseField()
    {
        mapDots.Reset();
        StopFieldDiagnostics();
        drawZone = fieldSummaryZone = 0;
        layerState = default;
        mapDirector?.Dispose();
        mapDirector = null;
        ResetCrystal();
        wingsHome = default;
        supplementalSites.Reset();
        nextSupplementReport = 0;
        sealInteraction = 0;
        nextResourceScan = 0;
        borderResources.Clear();
        lastBorderSites = mergedBorderSites = null;
        ResetPublished();
    }

    private const int MapIntervalMs = 150;
    private volatile PvpMapFrame? mapFrame;
    private Contact[]? mapBack;
    private readonly List<int> mapIndices = [];
    private readonly Dictionary<uint, Contact> mapRadar = [];
    private readonly List<Contact> mapPlayers = [];
    private readonly PvpMapDots mapDots = new();
    private uint mapOwner;
    private int mapRequested;
    private long nextMapScan, nextMapWarning;
    private long lastMapRead;
    private volatile uint originalMapZone;

    // Temporary override, scoped to a single territory. It never writes plugin or game settings.
    internal bool OriginalMapsRequested => originalMapZone != 0;
    internal uint PvPMapZone => !disposed && client is { IsLoggedIn: true, IsPvP: true } ? client.TerritoryType : 0;

    internal void ReportMapDraw(uint zone, bool large) =>
        log.Information("[PvP] 战术{Map}已绘制，区域 {Zone}。按住 {Key} 查看原版。", large ? "大地图" : "小地图", zone, Preferences.Current.OriginalMapKey.Label);

    private (uint Zone, string? Reason) miniDrawState;
    private long miniDrawSince;
    private bool miniDrawLogged;
    private uint auditZone;
    private long lastMiniCallback;
    private bool missingCallback;

    // UiBuilder can pause the complete draw callback. Track this separately from
    // a deliberate skip inside the renderer so a stale first-frame log can't mislead.
    private void AuditCrystalDraw(long now)
    {
        var zone = PvPMapZone;
        if (zone == 0 || PvpMapSheet.Find(zone) is not { IsCrystal: true } || !Preferences.Current.WantsTacticalMinimap ||
            !Preferences.Current.PvpMap.CrystalIndependent)
        {
            auditZone = 0;
            missingCallback = false;
            return;
        }
        if (auditZone != zone)
        {
            auditZone = zone;
            lastMiniCallback = now;
            missingCallback = false;
        }
        if (missingCallback || now - lastMiniCallback < 5000) return;
        missingCallback = true;
        log.Information("[PvP] 区域 {Zone} 已超过 5 秒未收到独立雷达绘制检查，游戏界面隐藏 {Hidden}，过场 {Cutscene}，转场 {Transition}。",
            zone, gameGui.GameUiHidden, pi.UiBuilder.CutsceneActive,
            condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]);
    }

    internal void ObserveMiniDraw(uint zone, string? reason, int masks = 0)
    {
        var now = Environment.TickCount64;
        lastMiniCallback = now;
        if (missingCallback)
        {
            missingCallback = false;
            log.Information("[PvP] 区域 {Zone} 恢复独立雷达绘制检查。", zone);
        }
        if (miniDrawState != (zone, reason))
        {
            if (reason == null && miniDrawLogged && zone == miniDrawState.Zone)
                log.Information("[PvP] 区域 {Zone} 战术小地图已恢复，之前暂停原因 {Reason}，持续 {Duration} 毫秒。",
                    zone, miniDrawState.Reason ?? "未记录", now - miniDrawSince);
            miniDrawState = (zone, reason);
            miniDrawSince = now;
            miniDrawLogged = false;
        }
        if (reason == null || miniDrawLogged || now - miniDrawSince < 2500) return;
        miniDrawLogged = true;
        log.Information("[PvP] 区域 {Zone} 暂未绘制战术小地图，{Reason}，上层区域 {Count}。", zone, reason, masks);
    }

    internal void SelectOriginalMaps(bool original)
    {
        var zone = PvPMapZone;
        originalMapZone = original ? zone : 0;
        if (zone != 0) log.Information("[PvP] 区域 {Zone} 地图切换，临时原图 {Original}。", zone, original);
        chat.Print(zone == 0 ? "[DREDGEN] 当前不在 PvP 区域，保持原版地图。" :
            original ? "[DREDGEN] 本区域暂用原版地图。再点切换键或输入 /dredgen tactical 恢复。" :
            "[DREDGEN] 已按保存的大小地图开关恢复战术地图。");
    }

    internal bool CanToggleCrystalArea()
    {
        if (PvpMapSheet.Find(PvPMapZone)?.IsCrystal != true)
            chat.Print("[DREDGEN] 进入水晶冲突后可展开战术大地图。");
        else if (!Preferences.Current.WantsTacticalMinimap)
            chat.Print("[DREDGEN] 请先在「战术与地图 → 地图接管」启用战术小地图。");
        else if (OriginalMapsRequested)
            chat.Print("[DREDGEN] 当前使用原图，输入 /dredgen tactical 恢复战术地图。");
        else return true;
        return false;
    }

    internal void ToggleMaps()
    {
        var cfg = Preferences.Current;
        if (PvpMapSheet.Find(PvPMapZone)?.SupportsNative != true || !cfg.PvpMap.ReplaceMap && !cfg.WantsTacticalMinimap)
        {
            chat.Print("[DREDGEN] 当前只能使用原版。请在支持的 PvP 场地启用大地图或小地图接管。");
            return;
        }
        SelectOriginalMaps(!OriginalMapsRequested);
    }

    // Read on the draw thread. A temporarily hidden minimap can keep the last
    // verified scale in this territory, but never import one from a different map.
    internal void UpdateLens(PvpMapFrame frame, float measured = 0)
    {
        if (frame.Zone == 0 || frame.Zone != PvPMapZone) return;
        ReadLens(frame.Zone, measured);
        var current = MeasuredMinimapRange;
        frame.NativeZoom = current > 0 && !UsesCrystalMini(frame.Zone);
        frame.MiniRange = current > 0 ? current : Preferences.Current.PvpMap.MinimapRange;
        TryRadarCamera(out frame.Look);
        var cfg = Preferences.Current;
        frame.Display = cfg.PvpMap;
        frame.SquareView = cfg.WantsTacticalMinimap && cfg.PvpMap.SquareMinimap && !OriginalMapsRequested
            ? RadarAxes.From(cfg.PvpRadarAngle, cfg.PvpRadarFollowCamera ? frame.Look : default) : null;
    }

    // Drawing only requests the next frame. All object and status reads stay on the framework thread.
    internal PvpMapFrame? RequestMapFrame()
    {
        if (disposed) return null;
        var now = Environment.TickCount64;
        var last = Interlocked.Exchange(ref lastMapRead, now);
        Interlocked.Exchange(ref mapRequested, 1);
        // Do not display the previous view on a slow reopen before Update runs.
        return now - last > 2 * MapIntervalMs ? null : mapFrame;
    }

    private void ResetMapFrame()
    {
        mapDots.Reset();
        mapFrame = null;
        mapBack = null;
        mapOwner = 0;
        if (PvPMapZone == 0) fieldSummaryZone = 0;
        nextMapScan = 0;
        Interlocked.Exchange(ref lastMapRead, 0);
        Interlocked.Exchange(ref mapRequested, 0);
    }

    private PvpFieldMarker[] ReadBattlefield(uint zone, IPlayerCharacter self, Vector3 origin, PvpAwareness.Contact[] near, bool frontline, long now,
        ReadOnlySpan<PvpBattlefield.Identity> identities)
    {
        if (completed || condition[ConditionFlag.LoggingOut])
        {
            mapDots.Reset();
            return [];
        }
        mapDots.Begin(zone, self.EntityId, now, origin, near);
        var area = Fresh(published, zone, now);
        var mini = Fresh(miniPublished, zone, now);
        Span<PvpFrontlineProbe.Marker> slots = stackalloc PvpFrontlineProbe.Marker[PvpFrontlineProbe.Capacity];
        var count = 0;
        var supported = false;
        PvpFieldMarker[] field = [];
        try
        {
            var team = PvpRadarColors.TeamFor(frontline, ((Character*)self.Address)->Battalion);
            if (PvpFrontlineProbe.Expected(zone).Map != 0 &&
                EventFramework.StaticAddressPointers.ppInstance != null &&
                EventFramework.MemberFunctionPointers.GetContentDirector != null)
            {
                var events = EventFramework.Instance();
                supported = PvpFrontlineProbe.TrySnapshot(FieldVersion, zone,
                    events == null ? null : events->GetContentDirector(), AgentMap.Instance(), slots, out count);
            }
            field = PvpFieldReader.Read(zone, self.EntityId, team, near, area != null, mini != null, mapDots);
        }
        catch (Exception error)
        {
            if (now >= nextFieldWarning)
            {
                nextFieldWarning = now + 15000;
                log.Warning("[战场标记] 本次读取失败，保留独立地形与附近角色。{Error}", DiagnosticPrivacy.Error(error));
            }
        }

        var points = PvpBattlefield.Merge(slots[..count], identities, field,
            area?.Markers ?? [], mini?.Markers ?? [], out var stats, mapDots);
        if (zone is 431 or 888 or 1313 && mapDirector?.Zone == zone)
        {
            // ReadBattlefield only samples AgentMap layers with a currently
            // displayed map. Use the older input time for a mixed snapshot.
            var time = Math.Min(area?.Time ?? now, mini?.Time ?? now);
            var announced = mapDirector.Snapshot;
            var extra = supplementalSites.Update(zone, announced, area == null && mini == null ? [] : points, time);
            if (extra > 0 && now >= nextSupplementReport &&
                (Preferences.Current.PvpMap.FieldDiagnostics || Preferences.Current.PvpOffenseDiagnostics))
            {
                nextSupplementReport = now + 30000;
                log.Information("[战场据点] 区域 {Zone}，公告 {Reported}，实时标记补齐 {Extra}，仅在本次地图采样有效期内使用。", zone, announced.Length, extra);
            }
        }
        if (Preferences.Current.PvpMap.FieldDiagnostics && (zone != fieldSummaryZone || now >= nextFieldSummary))
        {
            fieldSummaryZone = zone;
            nextFieldSummary = now + 30000;
            var members = field.Count(p => p.Person && p.IconId == 0);
            var symbols = string.Join(",", points.Where(p => !p.Person && p.IconId != 0)
                .Select(p => p.IconId).Distinct().Order().Take(40));
            log.Information("[战场标记] 区域 {Zone}，附近角色 {Near}，补充同盟 {Members}，48 槽可用 {Supported}，当次 {Count}，关联角色 {Linked}，独立位置 {Extra}，大图标记缓存有效 {Cached}，原版大图 {Area}，原版小图 {Mini}，合并标记 {Total}，战场点位 {Sites}，图标编号 {Symbols}，去除重复圆点 {Dots}。",
                zone, near.Length, members, supported, stats.Slots, stats.Linked, stats.Separate,
                area != null, stats.Area, stats.Mini, stats.Combined, ActiveSites(zone).Length, symbols, mapDots.Suppressed);
        }
        return points;
    }

    private Skill? RadarBasicSkill(uint job)
    {
        var id = PvpTargetPolicy.BasicAttack(job);
        if (id == 0 || data == null || ActionManager.MemberFunctionPointers.CanUseActionOnTarget == null ||
            ActionManager.MemberFunctionPointers.GetActionInRangeOrLoS == null ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not
                { IsPvP: true, CanTargetHostile: true, Range: > 0 } row || row.ClassJob.RowId != job) return null;
        return row;
    }

    private void RefreshMapFrame(long now)
    {
        if (originalMapZone != 0 && originalMapZone != PvPMapZone) originalMapZone = 0;
        AuditCrystalDraw(now);
        UpdateField(now);
        SampleFieldDiagnostics(now);
        if (Interlocked.Exchange(ref mapRequested, 0) == 0)
        {
            // A capped UI can miss a framework tick. Stop scanning immediately,
            // but allow the last snapshot to span a brief gap between draws.
            if (mapFrame != null && now - Interlocked.Read(ref lastMapRead) > 2 * MapIntervalMs)
                ResetMapFrame();
            return;
        }
        try
        {
            // InPvp() deliberately excludes mounts. The map also works while dead or riding.
            var zone = client.TerritoryType;
            if (!client.IsLoggedIn || !client.IsPvP || zone == 0 || condition[ConditionFlag.BetweenAreas] ||
                condition[ConditionFlag.BetweenAreas51] || ActionManager.MemberFunctionPointers.ClassifyTarget == null ||
                objects.LocalPlayer is not IPlayerCharacter { Address: not 0, EntityId: not (0 or 0xE0000000) } self)
            {
                ResetMapFrame();
                return;
            }
            var origin = self.Position;
            var rotation = self.Rotation;
            if (!float.IsFinite(origin.LengthSquared()) || !float.IsFinite(rotation))
            {
                mapFrame = null;
                return;
            }
            var homeSide = MapHomeSide(zone, self, origin);
            // Only pose changes need frame-rate sampling. Re-read each table slot
            // by index and check its entity ID, never retain a game pointer.
            if (now < nextMapScan && mapFrame is { } prior && prior.Zone == zone && mapOwner == self.EntityId &&
                mapIndices.Count == prior.Players.Length && mapBack is { } back && back.Length == mapIndices.Count)
            {
                var length = objects.Length;
                for (var i = 0; i < back.Length; ++i)
                {
                    var index = mapIndices[i];
                    var obj = (uint)index < (uint)length ? (GameObject*)objects.GetObjectAddress(index) : null;
                    back[i] = obj == null ? default : PvpMapFrame.Move(prior.Players[i], obj->EntityId, (Vector3)obj->Position - origin);
                }
                if (!completed && Preferences.Current.PvpMap.FieldMarkers)
                    mapDots.Move(now, origin, back);
                mapFrame = new(zone, origin, rotation, prior.Range, back)
                {
                    Display = Preferences.Current.PvpMap,
                    Field = !completed && Preferences.Current.PvpMap.FieldMarkers ? prior.Field : [],
                    Sites = ActiveSites(zone),
                    OwnTeam = prior.OwnTeam,
                    HomeSide = homeSide,
                    Crystal = CrystalSample(zone, self, origin, back),
                };
                mapBack = prior.Players;
                return;
            }
            nextMapScan = now + MapIntervalMs;
            mapOwner = self.EntityId;
            var job = self.ClassJob.RowId;
            var cfg = Preferences.Current;
            var range = cfg.RadarRangeFor(job, RadarBasicRange(job));
            var frontline = data.GetExcelSheet<Territory>().GetRowOrDefault(zone)
                is { IsPvpZone: true, TerritoryIntendedUse.RowId: 18 };

            // A hidden overlay must not hide map markers. Reuse same-zone observations and
            // only check in-range enemies when the tactical scanner didn't.
            var radar = mapRadar;
            radar.Clear();
            var sampledSight = cfg.PvpRadar && cfg.PvpTacticalHud;
            if (Awareness.Active && tacticalSelf == self.EntityId &&
                tacticalZone == zone && now - Awareness.SampleTime is >= 0 and <= MapIntervalMs)
                foreach (ref readonly var c in Awareness.Contacts) radar[c.Id] = c;

            var players = mapPlayers;
            players.Clear();
            mapIndices.Clear();
            Span<uint> buffer = stackalloc uint[64];
            Span<PvpBattlefield.Identity> identities = stackalloc PvpBattlefield.Identity[72];
            var identityCount = 0;
            var useField = cfg.PvpMap.FieldMarkers && PvpMapSheet.Find(zone) is { IsLargeBattle: true };
            bool? pain = null;
            Skill? basic = null;
            var checkedBasic = false;
            foreach (var obj in objects.CharacterManagerObjects)
            {
                if (obj is not IPlayerCharacter { Address: not 0, EntityId: not (0 or 0xE0000000) } other ||
                    other.EntityId == self.EntityId || !other.IsDead && other.MaxHp == 0) continue;
                var delta = other.Position - origin;
                if (!float.IsFinite(delta.LengthSquared())) continue;
                var character = (Character*)other.Address;
                var team = PvpRadarColors.TeamFor(frontline, character->Battalion);
                var enemy = zone == PvpTargetPolicy.Den && scene.Duel.Opponent == other.EntityId ||
                    ActionManager.ClassifyTarget(character) == ActionManager.TargetCategory.Enemy;
                var hp = other.IsDead ? 0 : Health(other);
                var locked = hp > 0 && enemy && other.TargetObjectId == self.GameObjectId;
                var distanceSquared = delta.X * delta.X + delta.Z * delta.Z;
                var inside = enemy && distanceSquared <= range * range;
                var otherJob = other.ClassJob.RowId;
                var known = radar.TryGetValue(other.EntityId, out var c) && c.Job == otherJob && c.Enemy == enemy && hp > 0;
                var guarding = known && c.Guarding;
                var reuse = known && sampledSight && (!inside || c.DistanceSquared <= range * range);
                var blocked = reuse && inside && c.RadarBlocked;
                var terrain = blocked && c.TerrainBlocked;
                var heightBlocked = blocked && c.HeightBlocked;
                var rangeBlocked = blocked && c.RangeBlocked;
                if (!reuse && hp > 0)
                {
                    var effects = buffer[..CopyStatuses(other, buffer)];
                    guarding = PvpGuardPolicy.Guarded(effects);
                    if (inside && !guarding)
                    {
                        if (effects.Contains(3119u)) pain ??= self.StatusList.Any(s => s.StatusId == 3120);
                        blocked = PvpRadarSight.Protected(effects, other.IsTargetable, pain == true);
                        if (!blocked && !self.IsDead && !condition[ConditionFlag.Mounted])
                        {
                            if (!checkedBasic)
                            {
                                basic = RadarBasicSkill(job);
                                checkedBasic = true;
                            }
                            var sight = CheckRadarSight(self, other, basic, range, checkCover: true);
                            blocked = sight.Blocked;
                            terrain = sight.TerrainBlocked;
                            heightBlocked = sight.HeightBlocked;
                            rangeBlocked = sight.RangeBlocked;
                        }
                    }
                }
                if (useField && identityCount < identities.Length)
                    identities[identityCount++] = new(other.EntityId, other.GameObjectId, character->ContentId);
                mapIndices.Add(other.ObjectIndex);
                players.Add(new(other.EntityId, otherJob, delta.X, delta.Z, hp, enemy,
                    locked && distanceSquared <= PvpAwareness.AimRange * PvpAwareness.AimRange,
                    known && c.Attacking, guarding, known ? c.Focus : 0, known ? c.GuardAgo : -1,
                    known ? c.PurifyAgo : -1, known ? c.LimitAgo : -1, team, locked, blocked, delta.Y, terrain,
                    DrinkingElixir: cfg.PvpShowElixirOutline && enemy && hp > 0 && DrinkingElixir(other))
                {
                    HeightBlocked = heightBlocked, RangeBlocked = rangeBlocked
                });
            }
            var target = mapBack?.Length == players.Count ? mapBack : new Contact[players.Count];
            players.CopyTo(target);
            mapBack = mapFrame?.Players.Length == players.Count ? mapFrame.Players : new Contact[players.Count];
            if (!useField) mapDots.Reset();
            var field = useField ? ReadBattlefield(zone, self, origin, target, frontline, now, identities[..identityCount]) : [];
            mapFrame = new(zone, origin, rotation, range, target)
            {
                Display = cfg.PvpMap,
                HomeSide = homeSide,
                Field = field,
                Crystal = CrystalSample(zone, self, origin, target),
                Sites = ActiveSites(zone),
                OwnTeam = PvpRadarColors.TeamFor(frontline, ((Character*)self.Address)->Battalion),
            };
        }
        catch (Exception ex)
        {
            mapFrame = null;
            nextMapScan = now + 1000;
            if (now < nextMapWarning) return;
            nextMapWarning = now + 15000;
            log.Warning("[PvP] 地图玩家位置暂不可用。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }
}
