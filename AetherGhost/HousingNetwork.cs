using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Entry = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentTelepotTownData.AetheryteEntry;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace LocalToolkit;

// Only the free network within one outdoor ward, including its subdivision.
// The public shard event object and the arrival PopRange are distinct points.
internal sealed unsafe class HousingNetwork(IGameGui gui, IObjectTable objects, IPlayerState player,
    IClientState client, ICondition flags, IDataManager data, System.Action<string>? trace = null)
{
    internal readonly record struct Node(uint Zone, uint Id, uint BaseId, uint Level, uint Place,
        int Division, string Name, Vector3 Position, Vector3 Arrival);
    private enum Step { Idle, Ready, List, Observe, Done, Failed }
    private Step step;
    private HousingAddress request;
    private FlagHop? flagTrip;
    private Node source, target;
    private readonly CrystalOpening opening = new();
    private ulong owner, instance;
    private long since, next, stable;
    private uint listId;
    private nint listAddress;
    private bool listSeen;
    private readonly ListCheck selection = new();
    private string listReason = "";
    private int snapshots;
    private (int Count, int Current, int Target, string Reason)? lastSnapshot;
    internal bool Submitted => step == Step.Observe;
    internal string Status { get; private set; } = "";

    internal void Reset()
    {
        step = Step.Idle;
        request = default;
        flagTrip = null;
        source = target = default;
        owner = instance = 0;
        listId = 0;
        listAddress = 0;
        listSeen = false;
        selection.Reset();
        listReason = "";
        snapshots = 0;
        lastSnapshot = null;
        since = next = stable = 0;
        Status = "";
    }

    internal static Node[] Nodes(IDataManager data, uint zone)
    {
        if (!HousingDistrict.All.Any(x => x.Zone == zone)) return [];
        List<Node> found = [];
        foreach (var row in data.GetExcelSheet<HousingAethernet>())
        {
            if (row.TerritoryType.RowId != zone) continue;
            var level = row.Level.RowId;
            var baseId = HousingPlots.ShardBase(data, zone, level);
            var name = row.PlaceName.ValueNullable?.Name.ToString().Trim();
            if (row.RowId == 0 || level == 0 || baseId == 0 || row.PlaceName.RowId == 0 || string.IsNullOrEmpty(name) ||
                HousingPlots.ShardObject(data, zone, level) is not { } position ||
                HousingPlots.Shard(data, zone, level) is not { } arrival ||
                found.Any(x => x.BaseId == baseId || x.Level == level || x.Place == row.PlaceName.RowId || x.Name == name))
                return [];
            int division = name.StartsWith("[扩建区]", StringComparison.Ordinal) ? 2 : 1;
            found.Add(new(zone, row.RowId, baseId, level, row.PlaceName.RowId, division, name, position, arrival));
        }
        return found.Count > 0 && found.Count(x => x.Division == 1) * 2 == found.Count ? [.. found] : [];
    }

    internal static Vector3? Approach(IDataManager data, uint zone, int division, Vector3 from)
    {
        if (division is not (1 or 2) || !float.IsFinite(from.LengthSquared())) return null;
        return Nodes(data, zone).Where(n => n.Division == division)
            .OrderBy(n => Vector3.DistanceSquared(from, n.Position)).ThenBy(n => n.Id)
            .Select(n => (Vector3?)n.Position).FirstOrDefault();
    }

    // Flags do not identify a ward or plot. Only use the outdoor ward we
    // observed at departure, never the address book or a guessed plot number.
    internal readonly record struct FlagHop(ulong Character, uint World, uint Zone, int Ward,
        uint SourceMap, uint FlagMap, uint Map, Vector2 Target, Node From, Node To, float Approach, float Remaining)
    {
        internal bool Cross => From.Division != To.Division;
        internal bool Matches(ulong actor, uint world, uint zone, int ward, int division, uint map) =>
            Character == actor && World == world && Zone == zone && Ward == ward &&
            From.Division == division && SourceMap == map;
    }

    // Each of the two groups of 30 parcels has its own map. The world
    // coordinate does not need to be rotated or offset a second time.
    private static int DivisionAt(Map main, Map extension, Vector2 point)
    {
        static bool Contains(Map map, Vector2 p)
        {
            if (map.SizeFactor == 0) return false;
            var half = 1024f * 100 / map.SizeFactor;
            return MathF.Abs(p.X + map.OffsetX) < half && MathF.Abs(p.Y + map.OffsetY) < half;
        }
        var a = Contains(main, point);
        var b = Contains(extension, point);
        return a == b ? 0 : a ? 1 : 2;
    }

    internal static FlagHop? FindFlag(IDataManager data, ulong actor, uint world, uint zone, int ward,
        int division, uint currentMap, Vector3 here, uint flagMap, Vector2 target)
    {
        if (actor == 0 || world == 0 || ward is < 1 or > 30 || division is not (1 or 2) ||
            !float.IsFinite(here.LengthSquared()) || !float.IsFinite(target.LengthSquared()) ||
            !HousingDistrict.All.Any(d => d.Zone == zone) ||
            data.GetSubrowExcelSheet<HousingMapMarkerInfo>().GetRowOrDefault(zone) is not { Count: >= 60 } marks ||
            marks[0].Map.ValueNullable is not { SizeFactor: > 0 } main ||
            marks[30].Map.ValueNullable is not { SizeFactor: > 0 } extension ||
            main.RowId == 0 || extension.RowId == 0 || main.RowId == extension.RowId ||
            main.TerritoryType.RowId != zone || extension.TerritoryType.RowId != zone ||
            (division == 1 ? main.RowId : extension.RowId) != currentMap ||
            (flagMap != main.RowId && flagMap != extension.RowId) ||
            DivisionAt(main, extension, new(here.X, here.Z)) != division) return null;
        for (ushort i = 0; i < 60; ++i)
            if (marks[i].SubrowId != i || marks[i].Map.RowId != (i < 30 ? main.RowId : extension.RowId))
                return null;

        // The retained source MapId can accompany a pin on the other half.
        // Accept it only if the pin is unambiguously on that other map.
        int dest = DivisionAt(main, extension, target);
        uint map = dest == 1 ? main.RowId : extension.RowId;
        if (dest == 0 || flagMap != map && flagMap != currentMap) return null;
        // Use the layout even when no source object has streamed in yet.
        // Validate its unique live instance and range only after walking there.
        var nodes = Nodes(data, zone);
        var from = nodes.Where(n => n.Division == division)
            .OrderBy(n => Vector3.DistanceSquared(here, n.Position)).ThenBy(n => n.Id).FirstOrDefault();
        var to = nodes.Where(n => n.Division == dest)
            .OrderBy(n => Vector2.DistanceSquared(target, new(n.Arrival.X, n.Arrival.Z))).ThenBy(n => n.Id).FirstOrDefault();
        if (!Distinct(from, to) || DivisionAt(main, extension, new(from.Position.X, from.Position.Z)) != division ||
            DivisionAt(main, extension, new(to.Arrival.X, to.Arrival.Z)) != dest) return null;
        var approach = Vector3.Distance(here, from.Position);
        var remaining = Vector2.Distance(target, new(to.Arrival.X, to.Arrival.Z));
        if (division == dest && approach + remaining >= Vector2.Distance(target, new(here.X, here.Z))) return null;
        return new(actor, world, zone, ward, currentMap, flagMap, map, target, from, to, approach, remaining);
    }

    internal FlagHop? PlanFlag(uint zone, uint map, Vector2 target)
    {
        if (client.TerritoryType != zone || !HousingDistrict.All.Any(d => d.Zone == zone) ||
            !client.IsLoggedIn || client.IsPvP || Loading || objects.LocalPlayer is not { IsDead: false } actor) return null;
        var candidate = FindFlag(data, player.ContentId, player.CurrentWorld.RowId, zone, HousingMenu.CurrentWard(),
            HousingMenu.CurrentDivision(), CurrentMapId(), actor.Position, map, target);
        return candidate is { } hop && AtSource(hop) ? hop : null;
    }

    internal bool AtSource(FlagHop hop)
    {
        var agent = AgentMap.Instance();
        if (agent == null || agent->FlagMarkerCount == 0 ||
            !hop.Matches(player.ContentId, player.CurrentWorld.RowId, client.TerritoryType, HousingMenu.CurrentWard(),
                HousingMenu.CurrentDivision(), agent->CurrentMapId)) return false;
        var pin = agent->FlagMapMarkers[0];
        return pin.TerritoryId == hop.Zone && pin.MapId == hop.FlagMap && new Vector2(pin.XFloat, pin.YFloat) == hop.Target;
    }

    private static uint CurrentMapId()
    {
        var agent = AgentMap.Instance();
        return agent == null ? 0 : agent->CurrentMapId;
    }

    private bool SourceMatches() => flagTrip is { } hop ? AtSource(hop) :
        request.InWard(player.CurrentWorld.RowId, client.TerritoryType, HousingMenu.CurrentWard()) &&
        HousingMenu.CurrentDivision() == source.Division;

    // Compare like for like: both routes end at the same verified street spawn.
    // Do not substitute a distant boarding crystal when the nearest one is unhelpful.
    internal static Vector3? Shortcut(IDataManager data, HousingAddress address, int division, Vector3 here, Vector3 door)
    {
        if (!address.Valid || division != address.Division || here == default || !float.IsFinite(here.LengthSquared()) ||
            HousingPlots.Street(data, address.District.Zone, address.Plot) is not { } street ||
            Approach(data, address.District.Zone, division, here) is not { } approach ||
            Vector3.DistanceSquared(here, approach) > 35 * 35 ||
            !Pair(data, address, division, door, approach, out _, out var destination)) return null;
        var walk = Vector3.Distance(here, approach) + Vector3.Distance(destination.Arrival, street);
        return Vector3.Distance(here, street) >= walk + 60 ? approach : null;
    }

    internal static bool Pair(IDataManager data, HousingAddress address, int current, Vector3 door, Vector3 approach,
        out Node from, out Node to)
    {
        from = to = default;
        var zone = address.District.Zone;
        if (!address.Valid || current is not (1 or 2) ||
            !float.IsFinite(Vector3.DistanceSquared(door, approach)) ||
            HousingPlots.Entrance(data, zone, address.Plot) != door) return false;
        var nodes = Nodes(data, zone);
        var matches = nodes.Where(n => n.Division == current && n.Position == approach).ToArray();
        if (matches.Length != 1) return false;
        from = matches[0];
        var same = current == address.Division;
        var goal = same ? HousingPlots.Street(data, zone, address.Plot) : door;
        if (goal is not { } point) return false;
        to = nodes.Where(n => n.Division == address.Division)
            .OrderBy(n => Vector3.DistanceSquared(point, n.Arrival)).ThenBy(n => n.Id).FirstOrDefault();
        return Distinct(from, to) && (!same ||
            Vector3.Distance(from.Position, point) >= Vector3.Distance(to.Arrival, point) + 60);
    }

    private static bool Distinct(Node from, Node to) =>
        from.Zone != 0 && from.Zone == to.Zone && from.Division is 1 or 2 && to.Division is 1 or 2 &&
        from.Id != 0 && to.Id != 0 && from.Id != to.Id &&
        from.Level != 0 && to.Level != 0 && from.Level != to.Level &&
        from.Place != 0 && to.Place != 0 && from.Place != to.Place &&
        from.BaseId != 0 && to.BaseId != 0 && from.BaseId != to.BaseId &&
        float.IsFinite(Vector3.DistanceSquared(from.Position, to.Arrival)) &&
        (from.Division != to.Division || Vector3.DistanceSquared(from.Position, to.Arrival) >= 60 * 60);

    private bool Window(string name, int index = 1)
    {
        var unit = gui.GetAddonByName(name, index);
        return !unit.IsNull && unit.IsVisible;
    }

    private bool Conflict => Window("SelectString") || Window("SelectYesno") || Window("SelectIconString") ||
        Window("SelectOk") || Window("Talk") || Window("HousingSelectBlock") || Window("WorldTravelSelect") ||
        Window("Request") || Window("ContentsFinderConfirm") || Window("TelepotTown", 2);

    private bool Loading => flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51] ||
        objects.LocalPlayer == null || client.TerritoryType == 0;

    private bool Unsafe => Loading || !client.IsLoggedIn || client.IsPvP || gui.GameUiHidden ||
        flags[ConditionFlag.LoggingOut] || flags[ConditionFlag.InCombat] || flags[ConditionFlag.Unconscious] ||
        flags[ConditionFlag.BoundByDuty] || flags[ConditionFlag.BoundByDuty56] || flags[ConditionFlag.BoundByDuty95] ||
        flags[ConditionFlag.Mounted] || flags[ConditionFlag.Mounting] || flags[ConditionFlag.Mounting71] ||
        flags[ConditionFlag.MountOrOrnamentTransition] || flags[ConditionFlag.RidingPillion] ||
        flags[ConditionFlag.InFlight] || flags[ConditionFlag.Diving] || flags[ConditionFlag.Casting] ||
        flags[ConditionFlag.Casting87] ||
        flags[ConditionFlag.OccupiedInCutSceneEvent] || flags[ConditionFlag.WatchingCutscene] ||
        flags[ConditionFlag.WatchingCutscene78] || objects.LocalPlayer is not { Address: not 0, IsDead: false, IsCasting: false };

    internal IGameObject? FlagObject(FlagHop hop) =>
        objects.Where(o => MatchesShard(o, hop.From)).Take(2).ToArray() is [var obj] ? obj : null;

    private bool Match(IGameObject obj) => MatchesShard(obj, source);

    private static bool MatchesShard(IGameObject obj, Node source) =>
        obj.ObjectKind == ObjectKind.EventObj && obj.BaseId == source.BaseId &&
        obj.Address != 0 && obj.GameObjectId is not (0 or 0xE0000000 or ulong.MaxValue) &&
        Vector3.DistanceSquared(obj.Position, source.Position) <= 4;

    internal static bool Arrived(Node node, int division, Vector3 position) =>
        node.Id != 0 && division == node.Division && division is 1 or 2 &&
        Vector3.DistanceSquared(position, node.Arrival) <= 10 * 10;

    internal static bool Arrived(Node from, Node to, int division, Vector3 position) =>
        Distinct(from, to) && Arrived(to, division, position) &&
        Vector3.DistanceSquared(position, from.Position) > 10 * 10;

    private HousingMenuState Block(string message)
    {
#if JOURNAL
        JourneyJournal.Note("住宅小水晶核验失败", step == Step.List ? $"List · {message}" : step.ToString(), true);
#endif
        step = Step.Failed;
        Status = message;
        return HousingMenuState.Blocked;
    }
    private bool Refuse(string message) { Block(message); return false; }

    internal bool Begin(HousingAddress address, Vector3 door, Vector3 approach, long now)
    {
        if (step is Step.Ready or Step.List or Step.Observe) return false;
        Reset();
        request = address;
        if (!CanStart || !address.InWard(player.CurrentWorld.RowId, client.TerritoryType, HousingMenu.CurrentWard()) ||
            !Pair(data, address, HousingMenu.CurrentDivision(), door, approach, out source, out target))
            return Refuse("未核实本次住宅区分区、地址或小水晶。");
        return Start(now);
    }

    internal bool BeginFlag(FlagHop hop, long now)
    {
        if (step is Step.Ready or Step.List or Step.Observe) return false;
        Reset();
        if (!CanStart || PlanFlag(hop.Zone, hop.FlagMap, hop.Target) is not { } fresh ||
            fresh.Character != hop.Character || fresh.World != hop.World || fresh.Ward != hop.Ward ||
            fresh.From != hop.From || fresh.To != hop.To || fresh.Map != hop.Map || fresh.SourceMap != hop.SourceMap)
            return Refuse("旗标、住宅区或小水晶已改变，未打开传送网。");
        flagTrip = fresh;
        source = fresh.From;
        target = fresh.To;
        return Start(now);
    }

    private bool CanStart => !Unsafe && !flags[ConditionFlag.Occupied] && !flags[ConditionFlag.OccupiedInEvent] &&
        !flags[ConditionFlag.OccupiedInQuestEvent] && player.ContentId != 0;

    private bool Start(long now)
    {
        if (objects.LocalPlayer is not { } actor || !(Vector3.DistanceSquared(actor.Position, source.Position) <= 8 * 8))
            return Refuse("未核实本次住宅区位置或小水晶。");
        var agent = AgentTelepotTown.Instance();
        if (agent != null && agent->IsAgentActive() || Window("TelepotTown") || Conflict ||
            AgentTelepotTown.MemberFunctionPointers.TeleportToAetheryte == null)
            return Refuse("已有交互窗口或住宅区传送网未就绪。");
        owner = player.ContentId;
        step = Step.Ready;
#if JOURNAL
        JourneyJournal.Note("住宅小水晶", "起终点已核实");
#endif
        since = now;
        next = now + 150;
        Status = "等待住宅区小水晶加载并核实交互范围。";
        return true;
    }

    // A street or shard can load before the live object and range query.
    // No input until the exact source is unique and CrystalOpening verifies it again.
    private HousingMenuState Ready(long now)
    {
        if (now - since > 5000) return Block("未找到唯一可交互的住宅区小水晶。");
        var agent = AgentTelepotTown.Instance();
        if (Unsafe || Conflict || Window("TelepotTown") || agent != null && agent->IsAgentActive() ||
            flags[ConditionFlag.Occupied] || flags[ConditionFlag.OccupiedInEvent] || flags[ConditionFlag.OccupiedInQuestEvent] ||
            !SourceMatches() || objects.LocalPlayer is not { Address: not 0 } actor ||
            !(Vector3.DistanceSquared(actor.Position, source.Position) <= 8 * 8))
            return Block("住宅区分区或交互状态已改变，未打开小水晶。");
        var found = objects.Where(Match).Take(2).ToArray();
        if (found.Length > 1) return Block("住宅区小水晶不唯一，未打开传送网。");
        var events = EventFramework.Instance();
        if (agent == null || events == null || TargetSystem.Instance() == null ||
            EventFramework.MemberFunctionPointers.CheckInteractRange == null ||
            TargetSystem.MemberFunctionPointers.InteractWithObject == null ||
            found.Length == 0 || !found[0].IsTargetable) return HousingMenuState.Waiting;
        var obj = found[0];
        var crystal = (NativeObject*)obj.Address;
        if (crystal->GetGameObjectId().Id != obj.GameObjectId || !crystal->GetIsTargetable() ||
            !events->CheckInteractRange((NativeObject*)actor.Address, crystal, 1, false)) return HousingMenuState.Waiting;
        instance = obj.GameObjectId;
        step = Step.List;
#if JOURNAL
        JourneyJournal.Note("住宅小水晶", "核对传送列表");
#endif
        since = now;
        Status = $"正在核对住宅区传送网的{target.Name}。";
        opening.Begin(instance, now);
        return HousingMenuState.Waiting;
    }

    // CN housing entries carry the complete HousingAethernet row key, not its
    // low 16 bits (those collide with city aetherytes). LevelId is normally zero.
    private static bool Matches(in Entry row, in Node node) =>
        row.AetheryteId == node.Id && row.TerritoryTypeId == node.Zone &&
        row.PlaceNameId == node.Place && (row.PlaceNameId2 == 0 || row.PlaceNameId2 == node.Place) &&
        (row.LevelId == 0 || row.LevelId == node.Level);

    // TeleportToAetheryte uses CurrentAetheryte and the destination's zero-based
    // index in Entries. The SDK's IsCurrent flag is a separate display marker.
    internal static int Index(ReadOnlySpan<Entry> entries, int current, Node from, Node to, out string reason)
    {
        reason = "列表或起终点无效";
        if (entries.Length is < 2 or > 64 || !Distinct(from, to)) return -1;
        reason = "当前站序号越界";
        if ((uint)current >= (uint)entries.Length) return -1;
        reason = "当前站与交互水晶不符";
        if (!Matches(entries[current], from)) return -1;
        int target = -1;
        for (int i = 0; i < entries.Length; i++)
        {
            ref readonly var row = ref entries[i];
            if (i == current) continue;
            if (row.AetheryteId == from.Id || row.PlaceNameId == from.Place || row.PlaceNameId2 == from.Place)
            {
                reason = "当前站重复";
                return -1;
            }
            if (row.AetheryteId != to.Id && row.PlaceNameId != to.Place && row.PlaceNameId2 != to.Place) continue;
            if (target >= 0) { reason = "目标站重复"; return -1; }
            if (!Matches(row, to)) { reason = "目标站编号、区域或地名不符"; return -1; }
            if (row.IsLocked || row.IsUnusable) { reason = "目标站锁定或不可用"; return -1; }
            target = i;
        }
        reason = target < 0 ? "未找到目标站" : "";
        return target;
    }

    // Do not carry a successful sample through an incomplete or reordered list.
    internal sealed class ListCheck
    {
        private (int Current, int Target, int Count)? candidate;
        private long since;
        internal void Reset() => candidate = null;

        internal bool Ready(long now, int current, int index, int count)
        {
            if (index < 0 || index >= count || current < 0 || current >= count || current == index)
            {
                Reset();
                return false;
            }
            if (candidate != (current, index, count))
            {
                candidate = (current, index, count);
                since = now;
                return false;
            }
            return now - since >= 250;
        }
    }

    private HousingMenuState WaitList(string reason)
    {
        selection.Reset();
        listReason = reason;
        Status = $"正在核对{target.Name}（{reason}）。";
        return HousingMenuState.Waiting;
    }

    private void TraceRows(ReadOnlySpan<Entry> rows, int current, int index, string reason)
    {
        if (trace == null || snapshots >= 3 || lastSnapshot == (rows.Length, current, index, reason)) return;
        lastSnapshot = (rows.Length, current, index, reason);
        ++snapshots;
        var text = new System.Text.StringBuilder();
        text.Append($"住宅区 {source.Zone}，起点 {source.Id}/{source.Place}，目标 {target.Id}/{target.Place}，");
        text.Append($"共 {rows.Length} 行，当前 {current}，目标行 {index}，{(index < 0 ? reason : "核对通过")}。");
        text.Append(" 行号=住宅编号/地名1/地名2/区域/落点/组/锁定/禁用/标记");
        for (int i = 0; i < rows.Length; i++)
        {
            ref readonly var r = ref rows[i];
            text.Append($" {i}={r.AetheryteId}/{r.PlaceNameId}/{r.PlaceNameId2}/{r.TerritoryTypeId}/{r.LevelId}/{r.GroupIndex}/");
            text.Append($"{(r.IsLocked ? 1 : 0)}/{(r.IsUnusable ? 1 : 0)}/{(r.IsCurrent ? 1 : 0)}");
        }
        trace(text.ToString());
    }

    internal HousingMenuState Poll(long now, long lastStateError = 0)
    {
        if (step == Step.Done) return HousingMenuState.Complete;
        if (step is Step.Idle or Step.Failed) return HousingMenuState.Blocked;
        if (flags[ConditionFlag.LoggingOut] || player.ContentId != 0 && player.ContentId != owner ||
            player.CurrentWorld.RowId != 0 && player.CurrentWorld.RowId != (flagTrip?.World ?? request.World.Id))
            return Block("角色或服务器已改变，停止分区中转。");
        if (step == Step.Observe)
        {
            if (now - since > 30000) Status = "正在核对小水晶传送落点。";
            if (Loading || !client.IsLoggedIn || player.ContentId == 0 || player.CurrentWorld.RowId == 0)
            {
                stable = 0;
                return HousingMenuState.Submitted;
            }
            if (client.TerritoryType != target.Zone) return Block("住宅区传送落点不符。");
            var ward = HousingMenu.CurrentWard();
            var division = HousingMenu.CurrentDivision();
            if (ward != 0 && ward != (flagTrip?.Ward ?? request.Ward)) return Block("住宅区区号已改变。");
            if (ward == 0 || division == 0 || objects.LocalPlayer is not { } actor ||
                flagTrip is { } hop && CurrentMapId() != hop.Map ||
                !Arrived(source, target, division, actor.Position))
            {
                stable = 0;
                return HousingMenuState.Submitted;
            }
            if (stable == 0) stable = now;
            if (now - stable < 250) return HousingMenuState.Submitted;
            step = Step.Done;
#if JOURNAL
            JourneyJournal.Note("住宅小水晶", "落点已核实");
#endif
            Status = $"已确认抵达{target.Name}。";
            return HousingMenuState.Complete;
        }
        if (now < next) return HousingMenuState.Waiting;
        next = now + 150;
        if (step == Step.Ready) return Ready(now);
        if (now - since > 12000)
            return Block($"住宅小水晶核验超时（{(listReason.Length == 0 ? "未收到菜单反馈" : listReason)}）。");
        if (opening.ForeignEvent(flags[ConditionFlag.OccupiedInQuestEvent], instance))
            return Block("打开住宅小水晶前已有其他事件，未接管。");
        if (Unsafe || Conflict || !SourceMatches() ||
            objects.SearchById(instance) is not { } crystal || !Match(crystal) ||
            objects.LocalPlayer is not { } local || !(Vector3.DistanceSquared(local.Position, source.Position) <= 8 * 8))
            return Block("分区、小水晶或交互状态已改变。");
        var unit = gui.GetAddonByName("TelepotTown");
        var agent = AgentTelepotTown.Instance();
        var visible = !unit.IsNull && unit.IsVisible;
        if (listSeen && !visible) return Block("住宅区传送窗口已关闭。");
        listSeen |= visible;
        var response = visible || agent != null && agent->IsAgentActive();
        var decision = opening.Poll(now, flags, objects, response, lastStateError);
        if (decision == CrystalOpening.Decision.Stop)
            return Block("住宅小水晶或传送窗口归属已改变，未操作。");
        if (decision != CrystalOpening.Decision.Observe)
        {
            Status = opening.WaitingFor("住宅小水晶菜单");
            return HousingMenuState.Waiting;
        }
        if (unit.IsNull || !unit.IsVisible || !unit.IsReady || unit.Name != "TelepotTown" ||
            agent == null || !agent->IsAgentActive() || !agent->IsAddonReady() || agent->Data == null)
        {
            if (listId != 0) return Block("住宅区传送窗口已关闭。");
            return WaitList(unit.IsNull || !unit.IsVisible ? "传送窗口尚未显示" :
                !unit.IsReady || unit.Name != "TelepotTown" ? "传送窗口尚未就绪" :
                agent == null || !agent->IsAgentActive() ? "传送代理未激活" :
                !agent->IsAddonReady() ? "传送代理尚未就绪" : "列表数据为空");
        }
        var menu = (AtkUnitBase*)unit.Address;
        if (menu == null || menu->Id == 0 || agent->GetAddonId() != menu->Id ||
            listId != 0 && (listId != menu->Id || listAddress != (nint)menu))
            return Block("住宅区传送窗口与当前行程不符。");
        if (menu->UiFlagsHideCount != 0 || menu->RootNode == null || !menu->RootNode->IsVisible() ||
            menu->Alpha == 0 || menu->NumBlockingAddons != 0)
            return listId == 0 ? WaitList("等待传送窗口可用") : Block("住宅区传送窗口已隐藏或被遮挡。");
        listId = menu->Id;
        listAddress = (nint)menu;
        int count = agent->Data->AetheryteCount;
        int current = agent->Data->CurrentAetheryte;
        var rows = agent->Data->Entries;
        if (count < 2 || count > rows.Length) return WaitList($"列表行数异常 {count}/{rows.Length}");
        var entries = rows[..count];
        int index = Index(entries, current, source, target, out var reason);
        TraceRows(entries, current, index, reason);
        if (index < 0) return WaitList(reason);
        listReason = "等待起终点序号稳定";
        if (!selection.Ready(now, current, index, count))
        {
            Status = $"已核对{source.Name}至{target.Name}，等待传送列表稳定。";
            return HousingMenuState.Waiting;
        }
        step = Step.Observe;
        stable = 0;
        since = now;
        Status = $"已请求免费传送至{target.Name}，等待确认落点。";
        agent->TeleportToAetheryte((byte)index);
#if JOURNAL
        JourneyJournal.Note("已提交住宅小水晶中转", $"行 {current} → {index}，免费，等待游戏落点");
#endif
        return HousingMenuState.Submitted;
    }
}
