using System.Reflection;

// Only packaged CLR event objects. No plugin, game services or native calls.
internal static class MapDirectorTests
{
    internal static void Run(Assembly boss, Assembly dredgen, Action<bool, string> check)
    {
        const uint worqor = 0x8003A02F;
        Type B(string name) => boss.GetType("BossMod." + name, true)!;
        var op = B("WorldState+OpDirectorUpdate");
        var eventType = B("WorldState").GetField("DirectorUpdate")!.FieldType;
        check(eventType == B("Event`1").MakeGenericType(op), "map director event payload on " + boss.GetName().Name);
        var source = Activator.CreateInstance(eventType)!;
        var observer = dredgen.GetType("LocalToolkit.PvpMapDirector", true)!;
        var subscribe = observer.GetMethod("Subscribe", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<object, Action<uint, uint, uint, uint, uint, uint>, IDisposable?>>();
        var received = new List<(uint Director, uint Update, uint P1, uint P2, uint P3, uint P4)>();
        void Record(uint d, uint u, uint p1, uint p2, uint p3, uint p4) => received.Add((d, u, p1, p2, p3, p4));
        bool Attached() => eventType.GetMethod("HaveSubscribers")!.Invoke(source, null) is true;
        void Fire(uint d, uint u, uint p1, uint p2, uint p3, uint p4)
        {
            var update = Activator.CreateInstance(op, [d, u, p1, p2, p3, p4]);
            eventType.GetMethod("Fire")!.Invoke(source, [update]);
        }

        check(subscribe(new object(), Record) == null &&
              subscribe(Activator.CreateInstance(B("Event`1").MakeGenericType(typeof(int)))!, Record) == null,
            "map director rejects unrelated event sources and payloads");
        using (var handle = subscribe(source, Record))
        {
            var supported = boss.GetName() is { Name: "BossModReborn", Version: { Major: 7, Minor: 5, Build: 8, Revision: 39 or 40 } };
            check((handle != null) == supported && Attached() == supported, "map director binds only verified BMR");
            if (!supported) return;
            Fire(0x8003A029, 0x1B, 0x250A9D00, 30000, 0x249249, 0);
            check(received.Count == 0, "unrecognized Frontline director cannot publish sites");
            // A real preview plus a nonzero fourth parameter to detect lost or reordered fields.
            Fire(worqor, 0x1B, 0x250A9D00, 30000, 0x249249, 0xFFEEDDCC);
            check(received.Count == 1 && received[0] == (worqor, 0x1Bu, 0x250A9D00u, 30000u, 0x249249u, 0xFFEEDDCCu),
                "BMR forwards all six unsigned map director fields in order");
            Fire(worqor, 0x40000002, 0x12, 0, 0, 0);
            check(received.Count == 2 && received[1] == (worqor, 0x40000002u, 0x12u, 0u, 0u, 0u),
                "round end reaches the map reset handler");
        }
        Fire(worqor, 0x1B, 0x918AA080, 3, 0x1041, 0);
        check(!Attached() && received.Count == 2, "map director disposal detaches from BMR and stops callbacks");
        using (var rebound = subscribe(source, Record))
        {
            Fire(worqor, 0x1B, 0x918AA080, 3, 0x1041, 0);
            check(rebound != null && received.Count == 3 && received[2].P1 == 0x918AA080u,
                "map director reattach receives one update without duplicate subscriptions");
            Fire(0x8003A02E, 0x1A, 0x01010200, 0x7BB45D, 30000, 3412u << 16);
            check(received.Count == 4 && received[3].Director == 0x8003A02E, "Onsal director events are forwarded");
        }
        check(!Attached(), "map director reattach also releases its subscription");
    }
}
