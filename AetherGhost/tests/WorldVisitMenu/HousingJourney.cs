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
        private int legs, requests;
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
            if (crystal != 0 && residence!.Address.District.Hub != crystal) throw new InvalidOperationException("目的主城错误");
            client.TerritoryType = zone;
            client.Position = point;
            return true;
        }

        internal static void Replay(IDataManager api, VisitWorld[] worlds, Action<bool, string> check)
        {
            var server = worlds[0];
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
                HousingMenu.Ward = (address.Ward % 30) + 1;
                check(!run.HouseLegValid(), "区号发生改变时不能继续原路");
                run.ContinueHouse(300);
                check(!run.Active && !run.outcome.Contains("已抵达"), "到错小区不算成功");

                var door = HousingPlots.Entrance(api, city.Zone, plot)!.Value;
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
