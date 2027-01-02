using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using PlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;
using Lumina.Excel.Sheets;
using Quote = Wayfinder.AetheryteQuote;

namespace LocalToolkit;

internal sealed partial class QuickWorldVisit
{
    private const string TravelCommand = "/agtravel";
    private readonly IDataManager data;
    private readonly ICallGateSubscriber<uint, Vector3, float, bool, Dictionary<string, object>, Task> toDesk;
    private readonly NavigationChannel deskGate;
    private readonly bool travelRegistered;
    private enum Trip { None, Inn, Crystal, Company, House }
    private Trip journey;
    private DepartureSweep? departure;
    private InnRoom[]? rooms;
    private InnRoom destinationRoom;
    private string argument = "";
    private Quote? chosenCrystal;
    private bool sawLoading;
    private Quote[] available = [], homes = [];
    private static Wayfinder.Residence Kind(Quote q) =>
        Wayfinder.AetheryteTravel.HouseKind(q.Id, q.SubIndex, q.Territory);
    private Dictionary<uint, string> areas = [], regions = [];
    private string region = "";
    private string[] regionNames = [];
    private ulong listOwner;
    private uint listWorld, listZone;
    private bool refreshQuotes;
    private long refreshAt;

    private void HandleTravel(string _, string text)
    {
        if (disposed) return;
        var parts = text.Trim().Split(' ', 2, StringSplitOptions.TrimEntries);
        var arg = parts.Length > 1 ? parts[1] : "";
        switch (parts[0].ToLowerInvariant())
        {
            case "stop" when arg.Length == 0:
                StopTravel();
                return;
            case "world" or "跨服" when arg.Length != 0: Request(arg); return;
            case "house" or "房屋" when arg.Length != 0:
                RequestHouse(HousingAddress.Parse(worlds, player.HomeWorld.RowId, arg));
                return;
            case "house" or "房屋": page = Page.House; break;
            case "home" or "回原服" when arg.Length == 0: Request("home"); return;
            case "inn" or "回旅馆": BeginTravel(Trip.Inn, arg); return;
            case "tp" or "传送" when arg.Length != 0: BeginTravel(Trip.Crystal, arg); return;
            case "flag" or "旗标" when arg.Length == 0:
                if (Active) chat.Print("[机灵] 请先停止当前旅行。");
                else if (navigation.Flag == null) chat.Print("[机灵] 前往旗标未就绪。");
                else navigation.Flag.Toggle();
                return;
            case "world" or "跨服": page = Page.World; break;
            case "" or "tp" or "传送": page = Page.Crystals; break;
            default:
                chat.Print("[AETHER GHOST] /agtravel 可用参数有 tp 水晶名或编号、house 服务器 主城 区号 房号、inn 旅馆名、world 服务器名、home、flag、stop。");
                return;
        }
        commands.ProcessCommand(page switch { Page.House => "/windowfix house", Page.World => "/windowfix world", _ => "/windowfix travel" });
    }

    private void BeginTravel(Trip type, string value = "", Quote? quote = null)
    {
        if (disposed) return;
        if (Active || navigation.Flag?.Busy == true) { chat.Print("[机灵] 请先停止当前旅行。"); return; }
#if JOURNAL
        TrackVisit(type switch
        {
            Trip.House => "前往住宅",
            Trip.Company => "前往军团",
            Trip.Inn => "前往旅馆",
            _ => "水晶传送",
        });
#endif
        if (!client.IsLoggedIn || player.ContentId == 0 || player.CurrentWorld.RowId == 0 ||
            client.TerritoryType == 0 || objects.LocalPlayer is not { IsDead: false })
        { End("请等待角色和当前地图就绪。"); return; }
        source = player.CurrentWorld.RowId;
        character = player.ContentId;
        journey = type;
        chosenCrystal = quote;
        argument = value;
        visitInputs = prefs.ManualActions?.VisitInputs ?? default;
        requested = Environment.TickCount64;
        stable = 0;
        next = requested + 100;
        // Resuming a house visit on the new world is not a new user request.
        if (residence == null) departure = new(requested);
        deadline = requested + (type is Trip.Inn or Trip.Company or Trip.House ? 900_000 : 90_000);
        if (type == Trip.House) { Stage("正在核对住宅地址和出发位置。"); return; }
        Stage(type == Trip.Company ? "正在核对军团目的地与路线。" : type == Trip.Crystal ? "正在复核水晶报价和组队状态。" : "正在核对旅馆与路线。");
    }

    internal DepartureStep PrepareFlag(DepartureSweep sweep, long now) => menu.Prepare(sweep, 0, false, now);

    private bool PrepareDeparture(long now)
    {
        if (departure is not { } sweep) return true;
        if (navigation.Poll(true).Yield) { End("已有其他导航接管，停止准备出发。"); return false; }
        if (WorldQueueBusy())
        { End("游戏正在跨服排队，等待实际落点。"); return false; }
        var house = journey == Trip.House ? residence : null;
        var expected = house != null && client.TerritoryType == house.Address.District.CityZone
            ? house.Address.District.Hub : target.Id != 0 && client.TerritoryType == hub.Territory ? hub.Id : 0u;
        var action = menu.Prepare(sweep, expected, house != null, now);
        if (action == DepartureStep.Waiting) { if (sweep.Status.Length > 0) Stage(sweep.Status); return false; }
#if JOURNAL
        JourneyJournal.Note("出发菜单复核", action.ToString(), action == DepartureStep.Stopped);
#endif
        departure = null;
        if (action == DepartureStep.Stopped) { End(sweep.Status); return false; }
        requested = now;
        if (action == DepartureStep.Ready) return !TryPathfinder(now);
        if (house != null)
        {
            if (!menu.StartWard(wardMenu, house.Address, now, sweep.Page))
            { End(wardMenu.Status.Length > 0 ? wardMenu.Status : "未找到当前菜单对应的主城大水晶。"); return false; }
            house.Step = HouseStep.WardMenu;
            Stage(wardMenu.Status);
        }
        else
        {
            if (!menu.Begin(expected, target.Id, now, sweep.Page)) { End(menu.Status); return false; }
            started = true;
            deadline = now + 45_000;
            Stage(menu.Status);
        }
        return false;
    }

    private bool CurrentList => client.IsLoggedIn && listOwner != 0 && player.ContentId == listOwner &&
        player.CurrentWorld.RowId == listWorld && listZone == client.TerritoryType &&
        !flags[ConditionFlag.BetweenAreas] && !flags[ConditionFlag.BetweenAreas51];

    // Refresh the game's teleport list on the framework thread. The panel
    // holds only copied values. Submitting always obtains a second quote.
    private void RefreshQuotes(long now)
    {
        refreshQuotes = false;
        refreshAt = now + 8000;
        listOwner = 0;
        available = homes = [];
        if (!client.IsLoggedIn || player.ContentId == 0 || flags[ConditionFlag.InCombat] ||
            objects.LocalPlayer is not { IsDead: false, IsCasting: false }) return;
        var all = crystals.ReadList(true);
        homes = all.Where(q => Kind(q) != Wayfinder.Residence.None).ToArray();
        available = all.Where(q => Kind(q) == Wayfinder.Residence.None).ToArray();
        var sheet = data.GetExcelSheet<TerritoryType>();
        areas = available.Select(q => (uint)q.Territory).Distinct().ToDictionary(id => id,
            id => sheet.GetRowOrDefault(id)?.PlaceName.ValueNullable?.Name.ToString() ?? "");
        regions = areas.Keys.ToDictionary(id => id, id => TravelCatalog.Region(sheet.GetRowOrDefault(id)));
        regionNames = regions.Values.Distinct().OrderBy(x => x, Comparer<string>.Create(PinyinOrder.Compare)).ToArray();
        if (!regionNames.Contains(region)) region = "";
        listZone = client.TerritoryType;
        listWorld = player.CurrentWorld.RowId;
        listOwner = player.ContentId;
        if (available.Length == 0 && homes.Length == 0) refreshAt = now + 3000;
    }

    private InnRoom[] Inns => rooms ??= TravelCatalog.Rooms(data.GetExcelSheet<Warp>(), data.GetExcelSheet<Aetheryte>());

    private void ContinueTravel(long now)
    {
        if (journey == Trip.House) { ContinueHouse(now); return; }
        if (journey == Trip.Company) { ContinueCompany(now); return; }
        if (transfer is { } direct)
        {
            if (flags[ConditionFlag.Casting] || flags[ConditionFlag.Occupied] || crystals.ConfirmPending) return;
            if (TravelCatalog.Arrived(direct.Origin, direct.Territory, client.TerritoryType, sawLoading))
                Finish($"已抵达{direct.Name}所在区域。");
            else if (client.TerritoryType != direct.Origin || sawLoading)
                End("传送落点与所选区域不符，未重试。");
            else if (now - requested > 15000) End("未观察到传送完成，未重复提交。");
            return;
        }

        var snapshot = navigation.Poll(true);
        if (deskVisit != null)
        {
            if (snapshot.Yield) { deskVisit.Resting = 0; return; }
            PollDesk(deskVisit, now);
            return;
        }
        if (route != null)
        {
            if (!route.IsCompleted)
            {
                if (provider != navigation.VisitProvider || !Owns() || snapshot.Navex.Yield || snapshot.Vnav.Yield || snapshot.Sparrow.Yield)
                    End("原旅馆路线已停止或其他导航接管。");
                return;
            }
#if JOURNAL
            JourneyJournal.Note("MTR 旅馆路线回执", route.IsCompletedSuccessfully ? "核对落点" :
                route.IsCanceled ? "已取消" : "未完成", !route.IsCompletedSuccessfully);
#endif
            if (client.TerritoryType == destinationRoom.Id)
            { Finish($"已进入{destinationRoom.Name}。"); return; }
            if (!route.IsCompletedSuccessfully || client.TerritoryType != InnDesk.For(destinationRoom.Id).Zone)
            { End($"未到达{destinationRoom.Name}前台，已停止，未重复发起跨区行程。"); return; }
            route = null;
            provider = null;
            mayTeleport = false;
            BeginDesk(now);
            return;
        }
        if (snapshot.Yield) { End("其他导航正在工作或暂停，未发起旅行。"); return; }
        if (prefs.ManualActions?.Holding == true && now - requested < 3000) return;
        if (prefs.ManualActions?.Holding == true || flags[ConditionFlag.Casting] || flags[ConditionFlag.Casting87] ||
            flags[ConditionFlag.Occupied] || flags[ConditionFlag.OccupiedInEvent] ||
            flags[ConditionFlag.OccupiedInQuestEvent] || flags[ConditionFlag.OccupiedInCutSceneEvent] ||
            gui.GameUiHidden || crystals.ConfirmPending)
        { End("请先结束读条、对话或当前操作。"); return; }

        if (journey == Trip.Crystal)
        {
            if (crystals.InParty) { End("组队中不会发起可能向队友发送邀请的大水晶传送。"); return; }
            if (chosenCrystal == null)
            {
                var rows = crystals.ReadList(true);
                var matches = rows.Where(q => string.Equals(q.Name, argument, StringComparison.OrdinalIgnoreCase) ||
                    Kind(q) == Wayfinder.Residence.None && CrystalKey(q.Id) == argument).Take(2).ToArray();
                if (matches.Length == 1) chosenCrystal = matches[0];
            }
            if (chosenCrystal is not { } quote) { End("没有唯一匹配的已解锁水晶，请输入完整名称或编号。"); return; }
            if (Kind(quote) != Wayfinder.Residence.None && player.HomeWorld.RowId != source)
            { End("请先回原服，再使用住宅直达。"); return; }
            if (prefs.Current.FlagFare == FlagRoute.FreeOnly && quote.Cost > 0)
            { End("当前设置为不许付款，未发起付费传送。"); return; }
#if JOURNAL
            JourneyJournal.Note("请求直达传送", $"报价 {quote.Cost} 金币");
#endif
            if (!crystals.TryTeleport(quote, quote.Cost, out var reason))
            { End(reason); return; }
            transfer = quote;
#if JOURNAL
            JourneyJournal.Note("直达传送已受理", "等待游戏落点");
#endif
            nativeTeleport = new(now, client.TerritoryType, visitInputs);
            requested = now;
            Stage(reason);
            return;
        }
        LaunchInn(now);
    }

    private void LaunchInn(long now)
    {
        if (destinationRoom.Id == 0)
        {
            var preferred = prefs.Current.TravelInn;
            if (argument.Length > 0)
            {
                preferred = TravelCatalog.Exact(Inns.Select(r => (r.Id, r.Name)), argument);
                if (preferred == 0) { End("请使用完整旅馆名或客房区域编号。"); return; }
            }
            var costs = crystals.Read().GroupBy(q => q.Id).ToDictionary(g => g.Key, g => g.Min(q => q.Cost));
            destinationRoom = TravelCatalog.Choose(Inns, preferred, client.TerritoryType, costs);
        }
        if (destinationRoom.Id == 0) { End("无法自动选定旅馆，请指定一座旅馆。"); return; }
        if (client.TerritoryType == destinationRoom.Id) { Finish($"已在{destinationRoom.Name}。"); return; }
        var desk = InnDesk.For(destinationRoom.Id);
        if (desk.Zone == 0) { End("没有核实这家旅馆的前台。"); return; }
        if (AtTravelPoint(desk.Zone, desk.Position, 2.75f)) { BeginDesk(now); return; }
        if (TryPathfinder(now, desk.Zone, desk.Position)) return;
        if (TrySparrow(desk.Zone, desk.Position, 2.75f, destinationRoom.Name + "前台", destinationRoom.Crystal)) return;
        LaunchToPoint(desk.Zone, desk.Position, destinationRoom.Name + "前台", 2.75f);
    }

    private bool TrySparrow(uint zone, Vector3 point, float tolerance, string label, uint crystal)
    {
        if (flags[ConditionFlag.Mounted] || flags[ConditionFlag.InFlight] || flags[ConditionFlag.Diving] ||
            navigation.Travel.Plan(crystals, client.TerritoryType, zone, point, tolerance,
                prefs.Current.FlagFare, label, hub: crystal) is not { } plan) return false;
        sparrow = plan;
#if JOURNAL
        JourneyJournal.Note("旅行选路", "SPARROW");
#endif
        Stage(plan.Status);
        return true;
    }

    private void LaunchToPoint(uint zone, Vector3 point, string label, float tolerance)
    {
        var mtr = navigation.VisitProvider;
        if (mtr == null || !deskGate.Matches(mtr) || !mineGate.Matches(mtr) || !stopGate.Matches(mtr) ||
            mineGate.Handler is not Func<bool> || stopGate.Handler is not Func<Task> ||
            deskGate.Handler is not { } endpoint || !FlagRoute.Accepts(mtr, endpoint.Method))
        { End(navigation.VisitNotice() ?? "未找到可用的地面或跨区路线，请检查骑乘状态、出口和传送设置。"); return; }
        var fare = prefs.Current.FlagFare;
        var requestedMount = prefs.Current.FlagMount;
        var mount = FlagRoute.ResolveMount(requestedMount, requestedMount > 0 && MountUnlocked((uint)requestedMount));
        var local = client.TerritoryType == zone;
        var options = FlagRoute.Options(local ? FlagRoute.FreeOnly : fare, mount, local);
        // The Limsa lift is a free zone transition. Let MTR use it even
        // under a zero-gil budget. Stop outside the room, before talking.
        options["UseWarps"] = !local;
        options["UseAethernet"] = true;
        options["LandAndDismount"] = true;
        mayTeleport = FlagRoute.ConfigureTeleport(options, crystals.InParty);
        provider = mtr;
#if JOURNAL
        JourneyJournal.Note("请求 MTR 目的地路线", $"允许传送 {mayTeleport}");
#endif
        route = toDesk.InvokeFunc(zone, point, tolerance, true, options);
        Observe(route);
#if JOURNAL
        JourneyJournal.Note("已发出 MTR 目的地路线", "等待回执");
#endif
        Stage($"正在前往{label}，{FlagRoute.FareName(local ? FlagRoute.FreeOnly : fare)}。");
    }

    private static unsafe bool MountUnlocked(uint id)
    {
        if (id is 0 or > ushort.MaxValue || PlayerState.Addresses.Instance.Value == 0 ||
            PlayerState.MemberFunctionPointers.IsMountUnlocked == null) return false;
        var state = PlayerState.Instance();
        return state != null && state->IsMountUnlocked(id);
    }
}
