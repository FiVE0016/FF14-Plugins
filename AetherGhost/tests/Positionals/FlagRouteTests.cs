using System.Numerics;
using System.Reflection;

internal sealed class FlagRouteTests
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private object? received;

    internal static void Run(Assembly realm, Assembly toolkit, Dictionary<string, Type[]> contracts, Action<bool, string> check)
    {
        var route = toolkit.GetType("LocalToolkit.FlagRoute", true)!;
        var quote = toolkit.GetType("Wayfinder.AetheryteQuote", true)!;
        var pick = route.GetMethod("Direct", Static)!;
        var offers = Array.CreateInstance(quote, 3);
        object Offer(uint id, ushort zone, float x, uint price) =>
            Activator.CreateInstance(quote, [id, (byte)0, zone, new Vector3(x, 0, 0), price, "测试", (ushort)128, 44u])!;
        offers.SetValue(Offer(2, 132, 100, 0), 0);
        offers.SetValue(Offer(3, 132, 10, 90), 1);
        offers.SetValue(Offer(4, 130, 0, 0), 2);
        object? Select(int fare, uint id = 0) => pick.Invoke(null, [offers, 132u, Vector2.Zero, fare, id]);
        check(Select(0) == offers.GetValue(1) && Select(1) == offers.GetValue(0) &&
            Select(2) == offers.GetValue(0), "无 MTR 按目的区、距离或费用选直达");
        check(Select(2, 3) == null && Select(0, 3) == offers.GetValue(1) && Select(0, 4) == null &&
            Select(3) == null, "不许付款、指定主城水晶和无效费用模式");
        var options = realm.GetType("MappingTheRealm.Ipc.MovementOptions", true)!;
        var config = realm.GetType("MappingTheRealm.MappingConfiguration", true)!;
        var signature = contracts["MappingTheRealm.PathToArea"];
        check(signature.SequenceEqual([typeof(uint), typeof(Vector3), typeof(float), typeof(bool), options, typeof(Task)]),
            "旗标 PathToArea 参数和返回值");
        var compatible = route.GetMethod("Compatible", Static)!.CreateDelegate<Func<Assembly, Type, bool>>();
        var build = route.GetMethod("Options", Static)!.CreateDelegate<Func<int, int, bool, Dictionary<string, object>>>();
        var configure = route.GetMethod("ConfigureTeleport", Static)!
            .CreateDelegate<Func<Dictionary<string, object>, bool, bool>>();
        var world = new Dictionary<string, object> { ["LandAndDismount"] = true, ["QueueIfBusy"] = false };
        check(configure(world, false) && !world.ContainsKey("UseAetherytes") &&
            !configure(world, true) && world["UseAetherytes"] is false && world["LandAndDismount"] is true,
            "首次请求继承传送设置，原生传送受理后只关闭大水晶权限");
        check(compatible(realm, options) && !compatible(toolkit, options) && !compatible(realm, config), "旗标费用接口校验");
        var center = route.GetMethod("Center", Static)!.CreateDelegate<Func<Vector2, Vector3>>()(new(24, 62));
        var radius = (float)route.GetField("Radius", Static)!.GetRawConstantValue()!;
        var ward = route.GetMethod("NeedsWard", Static)!.CreateDelegate<Func<bool, uint, bool>>();
        var resolve = route.GetMethod("ResolveMount", Static)!.CreateDelegate<Func<int, bool, int>>();
        check(ward(false, 13) && !ward(true, 13) && !ward(false, 1), "仅跨住宅区需指定小区");
        check(resolve(236, false) == -1 && resolve(236, true) == 236 && resolve(0, false) == 0, "未解锁指定坐骑回退随机");

        // Only the receiver is a double. Use Dalamud's actual dictionary conversion and MTR's config merge.
        var channel = Assembly.Load("Dalamud").GetType("Dalamud.Plugin.Ipc.Internal.CallGateChannel", true)!;
        var gate = Activator.CreateInstance(channel, "LocalToolkit.OfflineFlagTest")!;
        var probe = new FlagRouteTests();
        var handler = typeof(FlagRouteTests).GetMethod(nameof(Receive), Instance)!.MakeGenericMethod(options);
        channel.GetProperty("Func")!.SetValue(gate, handler.CreateDelegate(typeof(Func<,,,,,>).MakeGenericType(signature), probe));
        var invoke = channel.GetMethod("InvokeFunc", Instance)!.MakeGenericMethod(typeof(Task));
        var apply = config.GetMethod("WithMovementOptions", Instance)!;
        string[] paid = ["UseAetherytes", "UseWarps", "UseChocoboPorter"];
        object? Read(object obj, string key) => obj.GetType().GetProperty(key, Instance)!.GetValue(obj);
        foreach (var enabled in new[] { false, true })
        {
            var before = Activator.CreateInstance(config)!;
            foreach (var key in paid.Append("UseAethernet").Append("UseMountRoulette").Append("UseMount"))
                config.GetProperty(key)!.SetValue(before, enabled);
            config.GetProperty("MinimumGilReserve")!.SetValue(before, 12345);
            config.GetProperty("MountId")!.SetValue(before, 42u);
            var original = config.GetProperties().ToDictionary(p => p.Name, p => p.GetValue(before));
            foreach (var fare in new[] { 0, 1, 2 })
            foreach (var mount in new[] { 0, -1, 236 })
            foreach (var local in new[] { false, true })
            foreach (var teleportIssued in new[] { false, true })
            {
                var request = build(fare, mount, local);
                check(configure(request, teleportIssued) == (!teleportIssued && fare != 2),
                    "已受理原生传送或禁止付款时，MTR 不得再发起大水晶传送");
                object[] args = [132u, center, radius, false, request];
                probe.received = null;
                check(invoke.Invoke(gate, [args]) is Task { IsCompletedSuccessfully: true } &&
                    probe.received?.GetType() == options, "旗标 IPC 转换");
                var trip = probe.received!;
                check(request.All(p => p.Value.Equals(Read(trip, p.Key))), "旗标 IPC 保留参数和类型");
                check(Read(trip, "QueueIfBusy") is false && Read(trip, "ReplaceOwnRoute") is false &&
                    Read(trip, "LandAndDismount") is false, "旗标不排队、不抢占、不强制下骑");
                var result = apply.Invoke(before, [trip])!;
                bool On(string key) => Read(result, key) is true;
                check(On("StayInZone") == local && On("UseAethernet") == enabled, "旗标区域与城内水晶");
                check(On("PreferFastest") == (fare != 1) && On("PreferCheapest") == (fare == 1), "旗标时间与费用优先级");
                check(paid.All(k => On(k) == (enabled && fare != 2 && (!teleportIssued || k != "UseAetherytes"))) &&
                    (int)Read(result, "MinimumGilReserve")! == (fare == 2 ? 999_999_999 : 12345), "旗标交通权限和保留金");
                check(On("UseMount") == (enabled || mount != 0) && On("UseMountRoulette") == (mount == 0 ? enabled : mount == -1) &&
                    (uint)Read(result, "MountId")! == (mount switch { 0 => 42u, -1 => 0u, _ => 236u }), "旗标继承、随机与指定坐骑");
                check(!ReferenceEquals(result, before) && original.All(p => Equals(Read(before, p.Key), p.Value)),
                    "旗标行程不改 MTR 原设置");
            }
        }
    }

    private Task Receive<T>(uint territory, Vector3 center, float radius, bool includeHeight, T options)
    {
        if (territory != 132 || center.X != 24 || center.Z != 62 || !float.IsFinite(center.Y) ||
            radius is not (> 0 and < 5) || includeHeight)
            throw new ArgumentException("旗标平面坐标或半径不符。");
        received = options;
        return Task.CompletedTask;
    }
}
