using System.Reflection;
using System.Numerics;
using Dalamud.Game.Chat;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// Per-duty observations remain active when the player hides the tactical map.
// Only copied numeric fields and validated game notices enter the site stores.
internal sealed class PvpMapDirector(IDalamudPluginInterface pi, IPluginLog log, uint zone) : IDisposable
{
    internal uint Zone { get; } = zone;
    private readonly PvpWorqorSites? sites = zone == 1313 ? new() : null;
    private readonly PvpOnsalSites? onsal = zone == 888 ? new() : null;
    private readonly PvpBorderSites? border = zone == 1273 ? new() : null;
    private readonly PvpSealSites? seal = zone == 431 ? new() : null;
    private readonly PvpIceSites? ice = zone == 554 ? new() : null;
    private readonly PvpCrystalCourse? course = PvpCrystalCourse.Find(zone);
    private int crystalSignal = -1;
    internal int CrystalSignal => Volatile.Read(ref crystalSignal);
    private Assembly? bound;
    private IDisposable? subscription;
    private long nextProbe;
    private int generation;
    private bool disposed, waiting;
    private readonly Lock gate = new();
    // All observed 1313 rounds used the default order. If a different pairing
    // is ever published, don't guess the direction of the permutation.
    internal volatile bool AlternateBases;
    private PvpWorqorSites.Site[]? snapshot;
    internal PvpWorqorSites.Site[] Snapshot
    {
        get
        {
            if (Volatile.Read(ref snapshot) is { } current) return current;
            lock (gate) return snapshot ??= Current();
        }
    }

    private PvpWorqorSites.Site[] Current() => sites?.Snapshot() ?? onsal?.Snapshot() ??
        border?.Snapshot() ?? seal?.Snapshot() ?? ice?.Snapshot() ?? [];

    internal static int Parameters(uint territory, uint id) => (territory, id) switch
    {
        (1273, 4420) => 2, (1273, 4421) => 1,
        (431, 4429 or 4432 or 4434) => 2, (431, 4433) => 3,
        (554, 2652 or 2653) => 1,
        (888, 7591 or 7593) or (1313, 11301 or 11303) => 3,
        (888, 7592) or (1313, 11302) => 2,
        (888, 7594) or (1313, 11304) => 1,
        _ => 0
    };

    internal void Message(ILogMessage message)
    {
        var id = message.LogMessageId;
        var count = Parameters(Zone, id);
        if (count == 0 || bound != null || message.ParameterCount < count) return;
        var parameters = message.Parameters;
        Span<uint> args = stackalloc uint[3];
        args.Clear();
        for (var i = 0; i < count; ++i)
        {
            var p = parameters[i];
            if (p.IsString) return;
            args[i] = p.UIntValue;
        }
        lock (gate)
        {
            if (disposed || bound != null) return;
            var changed = sites?.Message(id, args[0], args[1], args[2]) ??
                onsal?.Message(id, args[0], args[1], args[2]) ??
                border?.Message(id, args[0], args[1], args[2]) ??
                seal?.Message(id, args[0], args[1], args[2]) ??
                ice?.Message(id, args[0], args[1], args[2]) ?? false;
            if (changed) Publish("系统消息");
        }
    }

    internal void Notice(string text)
    {
        lock (gate)
            if (!disposed && border?.Notice(text) == true) Publish("阵地公告");
    }

    internal void ObserveIce(uint baseId, uint nameId, Vector2 at, bool targetable, bool dead, uint hp, uint maximum)
    {
        lock (gate)
            if (!disposed && ice?.Observe(baseId, nameId, at, targetable, dead, hp, maximum) == true) Publish("冰封石文");
    }

    private void Publish(string source)
    {
        var next = Current();
        if (snapshot != null && snapshot.AsSpan().SequenceEqual(next)) return;
        // Ice HP refreshes every map tick. Do not log every damage event.
        var sameIceCount = Zone == 554 && snapshot?.Length == next.Length;
        Volatile.Write(ref snapshot, next);
        if (sameIceCount) return;
        log.Information("[战场据点] 区域 {Zone} 来源 {Source} 共 {Count} 点，预告 {Pending}，开放 {Neutral}，已占领 {Owned}，未知 {Unknown}。",
            Zone, source, next.Length, next.Count(s => s.Pending), next.Count(s => !s.Pending && s.Team == -1),
            next.Count(s => s.Owned), next.Count(s => s.Team < -1));
    }

    internal static IDisposable? Subscribe(object source, Action<uint, uint, uint, uint, uint, uint> receive)
    {
        var type = source.GetType();
        var a = type.Assembly;
        if (a.GetName() is not { Name: BossProvider.Reborn, Version: { Major: 7, Minor: 5, Build: 8, Revision: 39 } } ||
            !type.IsGenericType || type.GetGenericTypeDefinition() != a.GetType("BossMod.Event`1") ||
            type.GetGenericArguments() is not [var op] || op != a.GetType("BossMod.WorldState+OpDirectorUpdate")) return null;
        var fields = new[] { "DirectorID", "UpdateID", "Param1", "Param2", "Param3", "Param4" }
            .Select(k => op.GetField(k, BindingFlags.Instance | BindingFlags.Public)!).ToArray();
        if (fields.Any(f => f == null || !f.IsInitOnly || f.FieldType != typeof(uint))) return null;
        var handlerType = typeof(Action<>).MakeGenericType(op);
        var subscribe = type.GetMethod("Subscribe", [handlerType]);
        if (subscribe == null || !typeof(IDisposable).IsAssignableFrom(subscribe.ReturnType)) return null;
        Action<object> handler = e =>
        {
            try
            {
                uint U(int i) => (uint)fields[i].GetValue(e)!;
                var director = U(0);
                if (director is PvpWorqorSites.DirectorId or PvpOnsalSites.DirectorId)
                    receive(director, U(1), U(2), U(3), U(4), U(5));
                else if (PvpCrystalCourse.KnownDirector(director) && U(1) == 0x19)
                    receive(director, 0x19, U(2), U(3), 0, 0);
            }
            catch (Exception) { /* Never interrupt the provider's event dispatch. */ }
        };
        return subscribe.Invoke(source, [handler.Method.CreateDelegate(handlerType, handler.Target)]) as IDisposable;
    }

    private void Receive(int token, uint director, uint update, uint p1, uint p2, uint p3, uint p4)
    {
        lock (gate)
        {
            if (disposed || token != generation) return;
            if (course != null)
            {
                if (director == course.Director && update == 0x19 && p1 <= 5 && p2 <= 5)
                    Volatile.Write(ref crystalSignal, (p1 > 0 ? 1 : 0) | (p2 > 0 ? 2 : 0));
                return;
            }
            if (director != (Zone == 888 ? PvpOnsalSites.DirectorId : PvpWorqorSites.DirectorId)) return;
            if (update == 0x07 && p1 <= 2 && p2 <= 2 && p1 != p2) AlternateBases = true;
            if (sites?.Apply(director, update, p1, p2, p3, p4) == true ||
                onsal?.Apply(director, update, p1, p2, p3, p4) == true) Publish("战场事件");
        }
    }

    internal void Refresh(long now)
    {
        if (disposed || course == null && Zone is not (1313 or 888) || now < nextProbe) return;
        nextProbe = now + 2000;
        try
        {
            if (bound != null && BossProvider.IsLoaded(pi, bound)) return;
            if (bound != null) Detach();
            const BindingFlags priv = BindingFlags.Instance | BindingFlags.NonPublic;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.IsDynamic || a.GetName().Name != BossProvider.Reborn || !BossProvider.IsLoaded(pi, a) ||
                    a.GetType("BossMod.Service")?.GetField("WindowSystem")?.GetValue(null) is not IWindowSystem windows) continue;
                var radar = windows.Windows.FirstOrDefault(w => w.GetType() == a.GetType("BossMod.BossModuleMainWindow"));
                var manager = radar?.GetType().GetField("_mgr", priv)?.GetValue(radar);
                var world = manager?.GetType().GetField("WorldState")?.GetValue(manager);
                var source = world?.GetType().GetField("DirectorUpdate")?.GetValue(world);
                var token = generation;
                if (source == null || source.GetType().Assembly != a ||
                    Subscribe(source, (d, u, p, q, r, s) => Receive(token, d, u, p, q, r, s)) is not { } handle) continue;
                subscription = handle;
                bound = a;
                waiting = false;
                log.Information("[战场据点] 区域 {Zone} 已接入战场事件，切回原图期间继续同步。", Zone);
                return;
            }
            if (!waiting) log.Information("[战场据点] 等待可用的 BMR 目标更新，继续接收游戏公告。");
            waiting = true;
        }
        catch (Exception ex)
        {
            nextProbe = now + 15000;
            log.Warning("[战场据点] 目标更新暂时不可用。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    private void Detach()
    {
        lock (gate)
        {
            generation++;
            Volatile.Write(ref crystalSignal, -1);
            if (disposed)
            {
                AlternateBases = false;
                sites?.Clear();
                onsal?.Clear();
                border?.Clear();
                seal?.Clear();
                ice?.Clear();
                Volatile.Write(ref snapshot, []);
            }
        }
        var old = subscription;
        subscription = null;
        bound = null;
        try { old?.Dispose(); }
        catch (Exception e) { log.Debug("[战场据点] 已停止处理更新。{Error}", DiagnosticPrivacy.Error(e)); }
    }

    public void Dispose()
    {
        disposed = true;
        Detach();
    }
}
