using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

internal static class PvpBlessingTests
{
    // Exercise the packaged BMR classifier and generated hazards in this offline
    // process. No plugin instances, native services, hooks or live config writes.
    internal static void Run(Assembly boss, Assembly dredgen, Action<bool, string> check)
    {
        const BindingFlags instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        const BindingFlags statics = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        const uint blessing = 46744;
        var type = dredgen.GetType("LocalToolkit.PvpBlessingGuard", true)!;
        var field = (FieldInfo?)type.GetMethod("Bind", statics)!.Invoke(null, [boss]);
        var supported = boss.GetName() is { Name: "BossModReborn", Version: { Major: 7, Minor: 5, Build: 8, Revision: 39 or 40 } };
        check((field != null) == supported, "snow blessing requires verified BMR NPC classifier");
        if (field == null) return;
        Type B(string name) => boss.GetType("BossMod." + name, true)!;
        object Blank(string name) => RuntimeHelpers.GetUninitializedObject(B(name));
        static FieldInfo F(object obj, string name) => obj.GetType().GetField(name, instance)!;
        static object Read(object obj, string name) => F(obj, name).GetValue(obj)!;
        static void Set(object obj, string name, object value) => F(obj, name).SetValue(obj, value);
        static object Empty(object obj, string name)
        {
            var storage = Activator.CreateInstance(F(obj, name).FieldType)!;
            Set(obj, name, storage);
            return storage;
        }

        var nodes = (IDictionary)Read(B("Service").GetField("Config", statics)!.GetValue(null)!, "_nodes");
        foreach (var name in new[] { "PartyRolesConfig", "ActionTweaksConfig", "SmartRotationConfig", "BossModuleConfig", "AI.AIConfig" })
            if (!nodes.Contains(B(name))) nodes.Add(B(name), Blank(name));
        var ignored = (HashSet<uint>)field.GetValue(null)!;
        var original = ignored.ToHashSet();
        var builder = Blank("AIHintsBuilder");
        var world = Blank("WorldState");
        var actors = Blank("ActorState");
        Empty(actors, "Actors");
        Set(world, "Actors", actors);
        Set(world, "Client", Blank("ClientState"));
        Set(builder, "_ws", world);
        Set(builder, "_bmm", Blank("BossModuleManager"));
        var obstacles = Blank("Pathfinding.ObstacleMapManager");
        Empty(obstacles, "_entries");
        Set(builder, "Obstacles", obstacles);
        var aoes = (IDictionary)Empty(builder, "_activeAOEs");
        Empty(builder, "_activeGazes");
        Empty(builder, "_invincible");
        var cache = (IDictionary)B("AIHintsBuilder").GetField("_spellCache", statics)!.GetValue(null)!;
        uint[] ids = [46740, 46741, 46742, 46743, blessing];
        var old = ids.Where(id => cache.Contains(id)).ToDictionary(id => id, id => cache[id]);
        var start = B("AIHintsBuilder").GetMethod("OnCastStarted", instance)!;
        var calculate = B("AIHintsBuilder").GetMethod("CalculateAutoHints", instance)!;
        float[] Classify()
        {
            aoes.Clear();
            foreach (var id in ids)
            {
                var action = Activator.CreateInstance(B("ActionID"), [0x01000000u | id])!;
                var cast = Blank("ActorCastInfo");
                Set(cast, "Action", action);
                Set(cast, "TotalTime", 5.3f);
                var caster = Blank("Actor");
                Set(caster, "InstanceID", 0x40000000ul + id);
                Set(caster, "Type", Enum.Parse(B("ActorType"), "Enemy"));
                Set(caster, "CastInfo", cast);
                start.Invoke(builder, [caster]);
            }
            var hints = Activator.CreateInstance(B("AIHints"))!;
            calculate.Invoke(builder, [hints, Blank("Actor"), false]);
            var zones = (IList)Read(hints, "ForbiddenZones");
            return zones.Cast<object>().Select(entry => (float)Read(Read(entry, "Item1"), "radius")).Order().ToArray();
        }

        Assembly? loaded = boss;
        var reads = 0;
        Func<Assembly?> find = () => { reads++; return loaded; };
        Action<string> report = _ => { };
        using var guard = (IDisposable)Activator.CreateInstance(type, instance, null, [find, report], null)!;
        var update = type.GetMethod("Update", instance)!.CreateDelegate<Action<bool, bool, uint>>(guard);
        void Tick(bool enabled = true, bool pvp = true, uint territory = 1313)
        {
            Set(guard, "nextProbe", 0L);
            update(enabled, pvp, territory);
        }
        try
        {
            // CN Action rows. The visual spell has no area, the remaining four are circles.
            byte[] radii = [0, 8, 6, 3, 10];
            for (var i = 0; i < ids.Length; i++)
                cache[ids[i]] = ((byte)(i == 0 ? 1 : 2), radii[i], (byte)0, ids[i], "", "", "", -1, false, 0u);
            check(!original.Contains(blessing) && Classify().SequenceEqual([3f, 6f, 8f, 10f]),
                "real BMR classifies the 10m shield as forbidden before mitigation");
            Tick(enabled: false);
            Tick(pvp: false);
            Tick(territory: 1357);
            check(reads == 0 && ignored.SetEquals(original), "no probe outside enabled PvP territory 1313");
            Tick();
            Tick();
            check(ignored.SetEquals(original.Append(blessing)) && Classify().SequenceEqual([3f, 6f, 8f]),
                "exclude only the shield and retain all three snowman circles across repeated polls");
            Tick(territory: 1116);
            check(ignored.SetEquals(original), "leaving territory restores original filter");
            ignored.Add(blessing);
            Tick();
            Tick(enabled: false);
            check(ignored.SetEquals(original.Append(blessing)), "preserve an existing third-party exclusion");
            ignored.Remove(blessing);
            Tick();
            ignored.Add(1234567);
            loaded = null;
            Tick();
            check(ignored.SetEquals(original.Append(1234567u)), "BMR unload preserves unrelated changes");
            loaded = boss;
            Tick();
            check(ignored.Contains(blessing), "BMR reload reacquires exclusion");
            Tick(pvp: false);
            check(!ignored.Contains(blessing), "PvP exit releases exclusion even if territory is stale");
            Tick();
            Tick(enabled: false);
            check(!ignored.Contains(blessing), "turning the switch off releases our own entry");
            Tick();
            guard.Dispose();
            guard.Dispose();
            Tick();
            check(ignored.SetEquals(original.Append(1234567u)) && Classify().SequenceEqual([3f, 6f, 8f, 10f]),
                "Dredgen unload is idempotent, restores the original classifier and prevents late reactivation");
        }
        finally
        {
            guard.Dispose();
            ignored.Remove(1234567);
            if (original.Contains(1234567)) ignored.Add(1234567);
            if (!original.Contains(blessing)) ignored.Remove(blessing);
            foreach (var id in ids)
                if (old.TryGetValue(id, out var entry)) cache[id] = entry;
                else cache.Remove(id);
        }
    }
}
