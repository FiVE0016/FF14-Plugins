using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

// Link the production address runner, replacing only the surrounding
// framework, scene, dialog and movement endpoints. No native pointers.
namespace LocalToolkit
{
    internal sealed partial class QuickWorldVisit
    {
        private sealed class Scene
        {
            internal bool IsLoggedIn => true;
            internal uint TerritoryType { get; set; } = 135;
            internal Scene LocalPlayer => this;
            internal bool IsDead => false;
            internal Vector3 Position { get; set; }
            internal ulong ContentId => 123;
            internal uint RowId { get; set; } = 123;
            internal Scene CurrentWorld => this;
            internal bool this[ConditionFlag flag] => false;
            internal Scene Flag => this;
            internal bool Busy => false;
            internal object SparrowProvider => this;
            internal Scene Poll(bool force) => this;
            internal bool Yield { get; set; }
            internal bool GameUiHidden => false;
            internal bool ConfirmPending => false;
            internal Scene ManualActions => this;
            internal bool Holding => false;
            internal long LastStateError => 0;
            internal void Print(string text) => throw new InvalidOperationException(text);
        }
        private readonly Scene client = new();
        private Scene objects => client;
        private Scene player => client;
        private Scene flags => client;
        private Scene navigation => client;
        private Scene gui => client;
        private Scene crystals => client;
        private Scene prefs => client;
        private Scene chat => client;
        private readonly IDataManager data;
        private sealed class HousingMenu
        {
            internal static int Ward, Division;
            internal static int CurrentWard() => Ward;
            internal static int CurrentDivision() => Division;
            internal HousingMenuState Result = HousingMenuState.Waiting;
            internal HousingMenuState Poll(long now, long error) => Result;
            internal bool Submitted => Result == HousingMenuState.Submitted;
            internal string Status => "模拟住宅菜单";
            internal void Reset() => Result = HousingMenuState.Waiting;
        }
        private sealed class HousingNetwork
        {
            internal static Vector3? Approach(IDataManager data, uint zone, int division, Vector3 from) =>
                LocalToolkit.HousingNetwork.Approach(data, zone, division, from);
            internal static Vector3? Shortcut(IDataManager data, HousingAddress a, int division, Vector3 here, Vector3 door) =>
                LocalToolkit.HousingNetwork.Shortcut(data, a, division, here, door);
            internal int Count;
            internal bool Begin(HousingAddress address, Vector3 door, Vector3 approach, long now) => ++Count == 1;
            internal HousingMenuState Result = HousingMenuState.Waiting;
            internal HousingMenuState Poll(long now, long error) => Result;
            internal bool Submitted => Result == HousingMenuState.Submitted;
            internal string Status => "模拟住宅小水晶";
            internal void Reset() => Result = HousingMenuState.Waiting;
        }
        private sealed class CityMenu
        {
            internal int Calls;
            internal bool? Door = true;
            internal bool? AtDoor(HousingAddress address) => Door;
            internal bool AtWardHub(HousingAddress address) => false;
            internal bool AtWardShard(HousingAddress address, int division, Vector3 point) => false;
            internal bool StartWard(HousingMenu ward, HousingAddress address, long now) => ++Calls == 1;
            internal void Reset() { }
        }
        private enum Trip { None, House }
        private Trip journey;
        private VisitWorld target;
        private readonly VisitWorld server;
        private uint source;
        private long next, requested = 0;
        private bool disposed => false;
        private bool started, atHub, submitted;
        private string lastTrace = "";
        private readonly CityMenu menu = new();
        private bool Active => target.Id != 0 || journey != Trip.None;
        private string outcome = "";
        private int legs, requests, backups;
        private readonly List<(ulong, HousingAddress)> history = [];
        private void RememberAddress(ulong owner, HousingAddress address) => history.Add((owner, address));
        private bool declineSparrow, declineBackup;
        private bool TryAlternateWaypoint(long now, uint area, Vector3 point, float range, string label, uint crystal)
        {
            backups++;
            return !declineBackup;
        }
        private QuickWorldVisit(IDataManager data, VisitWorld world)
        {
            this.data = data;
            server = world;
            wardMenu = new();
            housingNetwork = new();
            HousingMenu.Ward = HousingMenu.Division = 0;
        }
        private void Request(string name)
        {
            if (name != server.Name) throw new InvalidOperationException("错误的目标服");
            target = server;
            requests++;
            started = submitted = atHub = true;
        }
        private void BeginTravel(Trip t)
        {
            if (Active || submitted || started || atHub || lastTrace != "") throw new InvalidOperationException("上次行程未清理");
            source = player.RowId;
            journey = t;
        }
        private void Stage(string message) { }
        private void Finish(string message) => End(message);
        private void End(string message)
        {
            outcome = message;
            residence = null;
            journey = Trip.None;
        }
        private bool TrySparrow(uint zone, Vector3 point, float tolerance, string label, uint crystal)
        {
            legs++;
            if (declineSparrow) return false;
            if (crystal != 0 && residence!.Address.District.Hub != crystal) throw new InvalidOperationException("目的主城错误");
            client.TerritoryType = zone;
            client.Position = point;
            return true;
        }

        internal static void Replay(IDataManager api, VisitWorld[] worlds, Action<bool, string> check)
        {
            var server = worlds[0];
            var refused = new QuickWorldVisit(api, server);
            refused.RequestHouse(new HousingAddress(server, HousingDistrict.All[0], 31, 1));
            check(refused.history.Count == 0, "无效地址不写入历史");
            var route = new QuickWorldVisit(api, server);
            bool Go(Vector3 point) => route.TryWaypoint(100, 128, point, 2, "目的地", 0);
            check(Go(Vector3.Zero) && route.legs == 1 && route.backups == 0, "双方可用时仅请求 SPARROW");
            route.declineSparrow = true;
            check(Go(Vector3.Zero) && route.legs == 2 && route.backups == 1, "SPARROW 未受理时请求备用");
            route.declineSparrow = false;
            route.failedSparrowLeg = (128, Vector3.Zero);
            check(Go(Vector3.Zero) && route.legs == 2 && route.backups == 2, "失败后同一目的地改用备用");
            check(Go(Vector3.Zero) && route.legs == 3 && route.backups == 2, "备用只优先一次");
            route.failedSparrowLeg = (128, Vector3.Zero);
            check(Go(new(5, 0, 0)) && route.legs == 4 && route.backups == 2, "新路段不沿用失败记录");
            route.failedSparrowLeg = (128, Vector3.Zero);
            route.declineBackup = true;
            check(Go(Vector3.Zero) && route.legs == 5 && route.backups == 3, "备用不可用时仍能恢复 SPARROW");
            foreach (var city in HousingDistrict.All)
            foreach (var plot in new[] { 1, 30, 31, 60 })
            {
                var address = new HousingAddress(server, city, plot % 2 == 1 ? 1 : 30, plot);
                var run = new QuickWorldVisit(api, server);
                run.RequestHouse(address);
                check(run.requests == 1 && run.target.Id == server.Id && run.legs == 0, "跨服未确认前不出发");
                run.client.RowId = server.Id;
                run.ResumeHouse(100);
                run.ContinueHouse(run.next);
                run.ContinueHouse(1500);
                run.wardMenu.Result = HousingMenuState.Submitted;
                for (int i = 0; i < 120; ++i) run.ContinueHouse(1700 + i * 150);
                check(run.legs == 1 && run.menu.Calls == 1 && run.HousingSubmitted, "等待原生回执时不再选区或付款");
                run.client.TerritoryType = city.Zone;
                run.client.Position = Vector3.Zero;
                HousingMenu.Ward = address.Ward;
                HousingMenu.Division = 1;
                run.wardMenu.Result = HousingMenuState.Complete;
                run.ContinueHouse(20_000);
                run.ContinueHouse(run.next);
                check(run.HouseLegValid(), "落地后仅向同区的目标移动");
                if (address.Division == 2)
                {
                    run.ContinueHouse(22_000);
                    run.housingNetwork.Result = HousingMenuState.Submitted;
                    for (int i = 0; i < 20; ++i) run.ContinueHouse(22_500 + i * 150);
                    check(run.HousingSubmitted && run.housingNetwork.Count == 1, "多帧等待中只发起一次分区中转");
                    HousingMenu.Division = 2;
                    run.housingNetwork.Result = HousingMenuState.Complete;
                    run.ContinueHouse(26_000);
                    run.ContinueHouse(run.next);
                }
                if (run.residence?.Step == HouseStep.Street)
                {
                    check(run.client.Position == HousingPlots.Street(api, city.Zone, plot), "先到本地块的街道入口");
                    run.ContinueHouse(27_500);
                }
                check(run.HouseLegValid() && run.client.Position == HousingPlots.Entrance(api, city.Zone, plot),
                    "真实地块位置和分区匹配");
                run.ContinueHouse(28_000);
                check(run.history.Count == 1 && run.history[0] == (run.player.ContentId, address),
                    "跨服与后续中转只记录一次受理地址");
                check(!run.Active && run.outcome.Contains(address.Label) && run.outcome.EndsWith("门外。") &&
                      run.legs == address.Division + 2 && run.requests == 1, "从异服到门外完成且无重复提交");

                run = new QuickWorldVisit(api, server);
                run.client.RowId = server.Id;
                run.client.TerritoryType = city.Zone;
                HousingMenu.Ward = address.Ward;
                HousingMenu.Division = address.Division;
                run.RequestHouse(address);
                run.ContinueHouse(100);
                check(run.requests == 0 && run.menu.Calls == 0 && run.legs == 1, "同服同区直接走向门外");
                check(run.history.Count == 1 && run.history[0] == (run.player.ContentId, address),
                    "同服同区也记录完整地址");
                HousingMenu.Ward = (address.Ward % 30) + 1;
                check(!run.HouseLegValid(), "区号发生改变时不能继续原路");
                run.ContinueHouse(300);
                check(!run.Active && !run.outcome.Contains("已抵达"), "到错小区不算成功");

                var door = HousingPlots.Entrance(api, city.Zone, plot)!.Value;
                check(HousingPlots.MatchesDoor(api, address, door) &&
                    !HousingPlots.MatchesDoor(api, address, door + Vector3.UnitY * 2) &&
                    !HousingPlots.MatchesDoor(api, address, new Vector3(float.NaN)) &&
                    !HousingPlots.MatchesDoor(api, address, HousingPlots.Entrance(api, city.Zone, plot <= 30 ? plot + 30 : plot - 30)!.Value),
                    "入口实体须在指定住宅地块同层，拒绝扩建区错位");
                foreach (bool? canReach in new bool?[] { null, false, true })
                {
                    var test = new QuickWorldVisit(api, server);
                    test.client.RowId = server.Id;
                    test.client.TerritoryType = city.Zone;
                    HousingMenu.Ward = address.Ward;
                    HousingMenu.Division = address.Division;
                    test.RequestHouse(address);
                    test.menu.Door = canReach;
                    var goal = test.residence!;
                    check(!test.AcceptDoor(goal, door + Vector3.UnitY * 2), "门外验证排除上下层重合");
                    check(test.AcceptDoor(goal, door + Vector3.UnitX * 2) == (canReach == true), "两米外需核实房门交互");
                    if (canReach != true)
                        check(test.AcceptDoor(goal, door) && test.outcome.Contains("未确认房门可交互"), "没有实体回执时仅报告室外定位点");
                }
                var street = HousingPlots.Street(api, city.Zone, plot)!.Value;
                var nodes = LocalToolkit.HousingNetwork.Nodes(api, city.Zone).Where(n => n.Division == address.Division);
                var far = nodes.OrderByDescending(n => Vector3.DistanceSquared(street, n.Position)).First();
                var near = nodes.OrderBy(n => Vector3.DistanceSquared(street, n.Arrival)).First();
                foreach (bool blocked in new[] { true, false })
                {
                    run = new QuickWorldVisit(api, server);
                    run.client.RowId = server.Id;
                    run.client.TerritoryType = city.Zone;
                    run.client.Position = far.Position;
                    HousingMenu.Ward = address.Ward;
                    HousingMenu.Division = address.Division;
                    run.RequestHouse(address);
                    run.ContinueHouse(100);
                    check(run.housingNetwork.Count == 1 && run.legs == 0, "同分区远距离选择一次免费短路");
                    if (blocked) run.housingNetwork.Result = HousingMenuState.Blocked;
                    else
                    {
                        run.housingNetwork.Result = HousingMenuState.Submitted;
                        for (var t = 0; t < 20; t++) run.ContinueHouse(300 + 150 * t);
                        check(run.HousingSubmitted && run.legs == 0, "小水晶等待中不提前步行");
                        run.client.Position = near.Arrival;
                        run.housingNetwork.Result = HousingMenuState.Complete;
                    }
                    run.ContinueHouse(4000);
                    for (var t = 0; run.Active && t < 4; t++) run.ContinueHouse(5000 + t * 1000);
                    check(!run.Active && run.client.Position == door && run.housingNetwork.Count == 1 &&
                        run.outcome.EndsWith("门外。"), "小水晶不可用时退回步行，成功时落地续行");
                }
            }
        }
    }
}

namespace Wayfinder
{
    internal enum TravelState { Waiting, Arrived }
    internal sealed class RideController
    {
        internal RideController(object flags, object objects, object client, object data) { }
        internal bool Flying => false;
        internal bool Diving => false;
        internal bool InWater => false;
        internal bool Restricted => false;
        internal bool Transition => false;
        internal bool Mounted => false;
        internal bool Stable => false;
        internal uint CurrentMount => 0;
        internal string Status => "";
        internal TravelState Dismount(long now) => throw new InvalidOperationException();
    }
}
