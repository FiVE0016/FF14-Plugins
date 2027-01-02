using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Dalamud.Plugin;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private PvpGround? pvpGround;
    private PvpGround GroundNavigation => pvpGround ??= new(pi, () => client.TerritoryType, DuelRouteAllowed);
    private bool DuelRouteAllowed(Vector3 from, Vector3 to)
    {
        // Duty PvP needs a checked mesh path. Only a live outdoor duel with
        // a verified direct approach can use the destination-only travel API.
        if (!InDuel || condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] ||
            condition[ConditionFlag.BoundByDuty95] || !GroundLineClear(from, to)) return false;
        var count = (int)MathF.Ceiling(Vector3.Distance(from, to) / 3);
        for (var i = 1; i < count; ++i)
        {
            var sample = Vector3.Lerp(from, to, (float)i / count);
            if (!TryPvpGround(sample, sample, 2, out var floor) || MathF.Abs(floor.Y - sample.Y) > 1) return false;
        }
        return true;
    }
    private long elixirTypingUntil;

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    // ImGui is only safe to sample from Draw. Expire the sample if drawing stops.
    internal void CaptureElixirTyping(bool typing) =>
        Volatile.Write(ref elixirTypingUntil, typing ? Environment.TickCount64 + 350 : 0);

    private PvpPursuitInput ReadPursuitInput(ActionManager* manager)
    {
        if (manager == null) return PvpPursuitInput.Unavailable;
        var occupied = Environment.TickCount64 < holdUntil || manager->ActionQueued || manager->AreaTargetingActionId != 0;
        var game = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        var input = UIInputData.Instance();
        var ui = RaptureAtkModule.Instance();
        var unavailable = game == null || game->WindowInactive || game->GameWindow == null ||
            game->GameWindow->WindowHandle == 0 || game->GameWindow->WindowHandle != GetForegroundWindow() ||
            input == null || ui == null || ui->IsTextInputActive() ||
            Environment.TickCount64 < Volatile.Read(ref elixirTypingUntil);
        if (unavailable || occupied) return PvpPursuitControl.Input(!unavailable, occupied, 0, 0);
        // Neither retained game bits after alt-tab nor injected navigation alone count.
        var keys = (input->IsKeyDown(SeVirtualKey.W) ? 1 : 0) | (input->IsKeyDown(SeVirtualKey.A) ? 2 : 0) |
            (input->IsKeyDown(SeVirtualKey.S) ? 4 : 0) | (input->IsKeyDown(SeVirtualKey.D) ? 8 : 0);
        if (keys == 0) return PvpPursuitInput.Free;
        var physical = (GetAsyncKeyState('W') < 0 ? 1 : 0) | (GetAsyncKeyState('A') < 0 ? 2 : 0) |
            (GetAsyncKeyState('S') < 0 ? 4 : 0) | (GetAsyncKeyState('D') < 0 ? 8 : 0);
        return PvpPursuitControl.Input(true, false, keys, physical);
    }

    private bool YieldPursuitMovement(ActionManager* manager)
    {
        var input = ReadPursuitInput(manager);
        if (input == PvpPursuitInput.Free && framework.IsInFrameworkUpdateThread && GroundNavigation.OtherTravel)
            input = PvpPursuitInput.RouteInterrupted;
        var released = pursuitControl.ReleaseFor(input, Environment.TickCount64);
#if JOURNAL
        JournalYield(pursuitControl.ReleasedFor);
#endif
        if (!released) return false;
        if (pvpGround?.Active == true) StopElixirRoute();
        return true;
    }

    // True while our query or movement is active. Never wait on a worker or
    // submit from a continuation: the caller revalidates the cast on every scan.
    private bool RunElixirRoute(ActionManager* manager, Vector3 destination, long now)
    {
        if (!pursuitControl.CanCheckGround(now)) return false;
        var step = PvpPursuitStep.Interrupted;
        try
        {
            if (!disposed && !previewing && framework.IsInFrameworkUpdateThread && InPvpFight &&
                objects.LocalPlayer is { IsDead: false } player && !YieldPursuitMovement(manager))
                step = GroundNavigation.Tick(player.Position, destination, now);
        }
        catch (Exception ex)
        {
            if (Preferences.Current.PvpOffenseDiagnostics)
                log.Debug("[圣灵药] 放弃短途寻路，{Kind}。", ex.GetType().Name);
        }
#if JOURNAL
        JournalRoute(step);
#endif
        if (pursuitControl.Observe(step, now)) return true;
        StopElixirRoute();
        return false;
    }

    private void StopElixirRoute()
    {
#if JOURNAL
        if (!string.IsNullOrEmpty(journalDrive))
            JournalMotion(Feed.RouteEnd, "解除地面追击", journalDrive + "，请求释放原路线");
        journalDrive = "";
#endif
        if (pvpGround == null) return;
        if (framework.IsInFrameworkUpdateThread || framework.IsFrameworkUnloading)
            End(pvpGround);
        else if (Interlocked.Exchange(ref pvpGround, null) is { } old)
            // Only cancel the detached instance, never a later chase on the next frame.
            _ = framework.RunOnFrameworkThread(() => End(old));

        void End(PvpGround current)
        {
            try { current.Release(); }
            catch (Exception ex)
            {
                log.Warning("[圣灵药] 无法确认原路线，未尝试全局停止。{Kind}", ex.GetType().Name);
            }
        }
    }

    private sealed partial class PvpGround(IDalamudPluginInterface api, Func<uint> territory,
        Func<Vector3, Vector3, bool> duelRoute)
    {
        private readonly PathfinderMonitor monitor = new(api);
        private PathfinderTravel? trip;
        private long retryPathfinder;
        private float distanceWalked;
        private Vector3 previousPosition;
        internal bool Active => driver != null || trip?.Active == true;
        internal bool OtherTravel => trip?.Active != true && monitor.Busy;
#if JOURNAL
        // Drained once by JournalRoute, including on a failed call. A query
        // alone never sets this marker or establishes a movement source.
        internal string JournalRequest = "";
        internal string JournalDriver => trip?.Active == true ? "TanLuZhe" : route == null ? "" : selected switch
        {
            NavigationEngine.Sparrow => "Sparrow", NavigationEngine.Navex => "Navex",
            NavigationEngine.Vnav => "vnavmesh", NavigationEngine.Realm => "MTR", _ => ""
        };
#endif
        private readonly SparrowNavigation sparrow = new(api, pvp: true);
        private readonly NavexNavigation navex = new(api);
        private readonly VnavNavigation vnav = new(api);
        private readonly RealmNavigation realm = new(api) { Territory = territory };
        private readonly NavigationChannel sp = new(api.GetIpcSubscriber<bool>("Sparrow.Busy"));
        private readonly NavigationChannel nx = new(api.GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID"));
        private readonly NavigationChannel vn = new(api.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning"));
        private readonly NavigationChannel mt = new(api.GetIpcSubscriber<bool>("MappingTheRealm.IsPathing"));
        private NavigationEngine selected;
        private Assembly? provider;
        private INavigationDriver? driver;
        private Task<IReadOnlyList<Vector3>>? query;
        private CancellationTokenSource? cancel;
        private List<Vector3>? route;
        private Task? movement;
        private Vector3 start, goal;
        private uint zone;
        private long began, retrySparrow, retryNavex, retryVnav;

        private readonly record struct Providers(Assembly? Sparrow, Assembly? Navex, Assembly? Vnav, Assembly? Realm)
        {
            internal Assembly? Get(NavigationEngine engine) => engine switch
            {
                NavigationEngine.Sparrow => Sparrow,
                NavigationEngine.Navex => Navex,
                NavigationEngine.Vnav => Vnav,
                NavigationEngine.Realm => Realm,
                _ => null,
            };
        }

        // Resolve live endpoints each time. A stale or partially loaded provider
        // cannot be treated as an idle one when choosing a fallback.
        private Assembly? Live(NavigationChannel channel, string name)
        {
            var assembly = channel.Handler?.Method.Module.Assembly;
            return assembly != null && assembly.GetName().Name == name && api.GetPlugin(assembly) is { IsLoaded: true } plugin &&
                plugin.InternalName == name ? assembly : null;
        }

        private bool TryRead(out NavigationSnapshot state, out Providers providers)
        {
            state = default;
            providers = default;
            var s = Live(sp, "Sparrow");
            var n = Live(nx, "Navex");
            var v = Live(vn, "vnavmesh");
            var m = Live(mt, "MappingTheRealm");
            var seenS = false;
            var seenN = false;
            var seenV = false;
            var seenM = false;
            foreach (var plugin in api.InstalledPlugins)
            {
                if (!plugin.IsLoaded) continue;
                switch (plugin.InternalName)
                {
                    case "Sparrow": if (seenS || s == null) return false; seenS = true; break;
                    case "Navex": if (seenN || n == null) return false; seenN = true; break;
                    case "vnavmesh": if (seenV || v == null) return false; seenV = true; break;
                    case "MappingTheRealm": if (seenM || m == null) return false; seenM = true; break;
                }
            }
            if (seenS != (s != null) || seenN != (n != null) || seenV != (v != null) || seenM != (m != null)) return false;
            providers = new(s, n, v, m);
            state = new(realm.Read(m), vnav.Read(v), navex.Read(n), sparrow.Read(s), monitor.Read());
            return true;
        }

        // Watch the submitted plan even while the rotation waits on animation lock.
        // A lost/cancelled ticket is not a failed path calculation.
        internal PvpPursuitStep Watch(Vector3 player)
        {
            if (trip?.Active == true)
            {
                var now = Environment.TickCount64;
                if (zone != territory()) return PvpPursuitStep.Interrupted;
                distanceWalked += Vector3.Distance(player, previousPosition);
                previousPosition = player;
                if (!PvpPursuitRoute.WithinBudget(start, goal, player, distanceWalked) || now - began > 5000)
                    return RetryGround(now);
                var receipt = trip.Poll();
                if (receipt == PathfinderResult.Running) return PvpPursuitStep.Active;
                if (receipt == PathfinderResult.Interrupted) return PvpPursuitStep.Interrupted;
                return Vector3.DistanceSquared(player, goal) <= 4 ? PvpPursuitStep.Finished : RetryGround(now);
            }
            if (driver == null || provider == null || zone != territory() || query is { IsCanceled: true } || monitor.Busy)
                return PvpPursuitStep.Interrupted;
            if (route == null) return PvpPursuitStep.Active;
            if (movement is not { IsFaulted: false, IsCanceled: false }) return PvpPursuitStep.Interrupted;
            if (driver.Owns(provider, route)) return PvpPursuitStep.Active;
            if (selected == NavigationEngine.Sparrow && sparrow.Arrived(provider, route) ||
                selected == NavigationEngine.Navex && navex.Arrived(provider, route)) return PvpPursuitStep.Finished;
            // Only MTR clips a validated path. Require actual arrival on that prefix.
            if (selected == NavigationEngine.Realm && movement.IsCompletedSuccessfully &&
                Vector3.DistanceSquared(player, route[^1]) <= 1 && Vector3.DistanceSquared(player, goal) > 4)
                return PvpPursuitStep.NextSegment;
            return PvpPursuitStep.Interrupted;
        }

        internal PvpPursuitStep Tick(Vector3 player, Vector3 destination, long now)
        {
            if (trip?.Active == true)
                return Vector3.DistanceSquared(destination, goal) > 1 ? PvpPursuitStep.Interrupted : Watch(player);
            if (!PvpPursuitRoute.WithinReach(player, destination) || territory() == 0 ||
                !TryRead(out var state, out var providers))
                return driver == null ? PvpPursuitStep.Waiting : PvpPursuitStep.Interrupted;
            if (driver == null)
            {
                if (!state.Yield && state.Pathfinder.CanRoute && now >= retryPathfinder &&
                    duelRoute(player, destination))
                {
                    trip = new(api);
#if JOURNAL
                    JournalRequest = "TanLuZhe";
#endif
                    var submission = trip.GoTo(territory(), destination);
                    if (submission == PathfinderResult.Running)
                    {
                        zone = territory();
                        start = previousPosition = player;
                        goal = destination;
                        distanceWalked = 0;
                        began = now;
                        return PvpPursuitStep.Active;
                    }
                    if (submission is PathfinderResult.Busy or PathfinderResult.Interrupted) return PvpPursuitStep.Waiting;
                    return RetryGround(now);
                }
                selected = state.SelectFor(NavigationScene.Combat, excludeNavex: now < retryNavex,
                    excludeVnav: now < retryVnav, excludeSparrow: now < retrySparrow);
                provider = providers.Get(selected);
                if (provider == null) return PvpPursuitStep.Waiting;
                driver = selected switch
                {
                    NavigationEngine.Sparrow => sparrow,
                    NavigationEngine.Navex => navex,
                    NavigationEngine.Vnav => vnav,
                    NavigationEngine.Realm => realm,
                    _ => null,
                };
                if (driver == null) return PvpPursuitStep.Waiting;
                zone = territory();
                start = player;
                goal = destination;
                began = now;
                cancel = new();
                try { query = driver.Calculate(provider, start, goal, cancel.Token); }
                catch (NavigationDeclined) { return Decline(now); }
                Observe(query);
                return PvpPursuitStep.Active;
            }

            if (provider == null || provider != providers.Get(selected) || zone != territory() ||
                Vector3.DistanceSquared(goal, destination) > 1 || now - began > 5000) return PvpPursuitStep.Interrupted;
            if (route != null)
                return state.CanContinue(selected, false, driver.Owns(provider, route)) ?
                    PvpPursuitStep.Active : PvpPursuitStep.Interrupted;

            if (query == null || Vector3.DistanceSquared(start, player) > 1 ||
                !state.CanContinue(selected, true, false) || query.IsCanceled) return PvpPursuitStep.Interrupted;
            var result = PvpPursuitControl.Query(query, now - began);
            if (result != PvpPursuitStep.Active)
                return result == PvpPursuitStep.Declined ? Decline(now) : result;
            // The provider may clear its own pending flag a frame after completing.
            if (!query.IsCompletedSuccessfully || !state.CanSubmit(selected)) return PvpPursuitStep.Active;
            var points = query.Result;
            if (!PvpPursuitRoute.Valid(start, goal, points)) return Decline(now);
            route = [.. points];
            // MTR verifies continuous ground on at most ten metres at a time.
            if (selected == NavigationEngine.Realm) FirstSegment(route);
#if JOURNAL
            JournalRequest = JournalDriver;
#endif
            movement = driver.Move(provider, route);
            Observe(movement);
            return Watch(player);
        }

        // Only a failed calculation permits a short fallback. The next scan must
        // still prove every provider idle before a new query can start.
        private PvpPursuitStep RetryGround(long now)
        {
            retryPathfinder = now + 5500;
            // Revalidate this cast on the next scan. Never send a second
            // mover on the same frame as a failure or Stop.
            return PvpPursuitStep.NextSegment;
        }

        private PvpPursuitStep Decline(long now)
        {
            if (selected == NavigationEngine.Sparrow) retrySparrow = now + 1800;
            if (selected == NavigationEngine.Navex) retryNavex = now + 1800;
            if (selected == NavigationEngine.Vnav) retryVnav = now + 1800;
            return PvpPursuitStep.Declined;
        }

        // This fallback only supports short, continuous stretches of ground.
        private void FirstSegment(List<Vector3> points)
        {
            var previous = start;
            var left = 10f;
            for (var i = 0; i < points.Count; i++)
            {
                var distance = Vector3.Distance(previous, points[i]);
                if (distance >= left)
                {
                    points[i] = Vector3.Lerp(previous, points[i], left / distance);
                    points.RemoveRange(i + 1, points.Count - i - 1);
                    return;
                }
                left -= distance;
                previous = points[i];
            }
        }

        private static void Observe(Task task) =>
            _ = task.ContinueWith(static done => _ = done.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        internal void Release()
        {
            trip?.Dispose();
            trip = null;
            if (driver == null) return;
            try
            {
                // Release can cancel Navex's pending query as well as stop the
                // exact submitted plan. Never call a provider-wide stop command.
                if (selected == NavigationEngine.Navex) navex.Abandon(provider);
                else if (route != null && provider != null && api.GetPlugin(provider) is { IsLoaded: true })
                    driver.Stop(provider, route); // Rechecks active plan or caller identity.
                else if (query is { IsCompleted: false }) cancel?.Cancel();
            }
            finally
            {
                cancel?.Dispose();
                cancel = null;
                query = null;
                movement = null;
                route = null;
                driver = null;
                provider = null;
                selected = NavigationEngine.None;
            }
        }
    }
}

// Shared vnavmesh driver additionally checks that remaining waypoints are an
// exact suffix of the original route, alongside the executor's plan identity.
internal static class CombatApproach
{
    internal static bool MatchesSuffix(IReadOnlyList<Vector3> submitted, IReadOnlyList<Vector3> remaining)
    {
        if (remaining.Count == 0 || remaining.Count > submitted.Count) return false;
        var offset = submitted.Count - remaining.Count;
        for (var i = 0; i < remaining.Count; i++)
            if (submitted[offset + i] != remaining[i]) return false;
        return true;
    }
}
