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
    private PvpGround GroundNavigation => pvpGround ??= new(pi, () => client.TerritoryType,
        () => condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] ||
            condition[ConditionFlag.BoundByDuty95]);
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
        {
            // Do not turn our own release into a second 700 ms interruption.
            // Still defer all movement until the dispatch slot is actually free.
            if (GroundNavigation.Releasing) return true;
            input = PvpPursuitInput.RouteInterrupted;
        }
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

    private sealed partial class PvpGround(IDalamudPluginInterface api, Func<uint> territory, Func<bool> inDuty)
    {
        private readonly PathfinderMonitor monitor = new(api);
        private PathfinderTravel? trip;
        private PathfinderTravel? released;
        internal bool Releasing => released?.Releasing == true;
        private bool pathfinderFailed;
        private long nextRetarget;
        private float distanceWalked;
        private Vector3 previousPosition;
        internal bool Active => provider != null || trip?.Active == true;
        internal bool OtherTravel => trip?.Active != true && monitor.Busy;

        internal void BeginPursuit()
        {
            pathfinderFailed = false;
            retrySparrow = 0;
        }

#if JOURNAL
        // Drained once by JournalRoute, including on a failed call. A query
        // alone never sets this marker or establishes a movement source.
        internal string JournalRequest = "";
        internal PathfinderResult JournalRetarget;
        internal string JournalDriver => trip?.Active == true ? "TanLuZhe" : route == null ? "" : "Sparrow";
#endif
        private readonly SparrowNavigation sparrow = new(api, pvp: true);
        // Other installed engines still contribute occupancy and terrain samples.
        private readonly NavexNavigation navex = new(api);
        private readonly VnavNavigation vnav = new(api);
        private readonly RealmNavigation realm = new(api) { Territory = territory };
        private readonly NavigationChannel sp = new(api.GetIpcSubscriber<bool>("Sparrow.Busy"));
        private readonly NavigationChannel nx = new(api.GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID"));
        private readonly NavigationChannel vn = new(api.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning"));
        private readonly NavigationChannel mt = new(api.GetIpcSubscriber<bool>("MappingTheRealm.IsPathing"));
        private Assembly? provider;
        private Task<IReadOnlyList<Vector3>>? query;
        private CancellationTokenSource? cancel;
        private List<Vector3>? route;
        private Task? movement;
        private Vector3 start, goal;
        private uint zone;
        private long began, retrySparrow;

        private readonly record struct Providers(Assembly? Sparrow, Assembly? Navex, Assembly? Vnav, Assembly? Realm);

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
        // Only a failure reported for our own ticket permits fallback.
        internal PvpPursuitStep Watch(Vector3 player, Vector3 destination, long now)
        {
            if (zone != territory() || !float.IsFinite(Vector3.DistanceSquared(player, destination)))
                return PvpPursuitStep.Interrupted;
            if (trip?.Active == true)
            {
                var receipt = trip.Poll();
                if (receipt == PathfinderResult.Interrupted) return PvpPursuitStep.Interrupted;
                distanceWalked += Vector3.Distance(player, previousPosition);
                previousPosition = player;
                if (Vector3.DistanceSquared(player, destination) <= .8f * .8f) return PvpPursuitStep.Finished;
                if (inDuty() || now - began > 5000 ||
                    !PvpPursuitRoute.WithinBudget(start, destination, player, distanceWalked))
                    return RetryGround();
                if (receipt == PathfinderResult.Running && PvpPursuitRoute.RetargetDue(goal, destination, now, nextRetarget))
                {
                    if (!TryRead(out var state, out _) || state.Sparrow.Yield || state.Realm.Yield ||
                        state.Vnav.Yield || state.Navex.Yield) return PvpPursuitStep.Interrupted;
                    nextRetarget = now + 200;
                    receipt = trip.TryRetarget(zone, destination);
#if JOURNAL
                    JournalRetarget = receipt;
#endif
                    // Keep the original timer and distance budget for this cast.
                    if (receipt == PathfinderResult.Running) goal = destination;
                }
                if (receipt is PathfinderResult.Running or PathfinderResult.Busy) return PvpPursuitStep.Active;
                if (receipt is PathfinderResult.Interrupted or PathfinderResult.None) return PvpPursuitStep.Interrupted;
                if (Vector3.DistanceSquared(player, destination) <= 4) return PvpPursuitStep.Finished;
                // Arrival at an obsolete point is not a route failure.
                if (receipt == PathfinderResult.Arrived && Vector3.DistanceSquared(destination, goal) > 1)
                    return PvpPursuitStep.NextSegment;
                return RetryGround();
            }
            if (provider == null || query is { IsCanceled: true } || monitor.Busy)
                return PvpPursuitStep.Interrupted;
            var shifted = Vector3.DistanceSquared(destination, goal) > 1;
            if (route == null) return shifted ? PvpPursuitStep.NextSegment : PvpPursuitStep.Active;
            if (movement is not { IsFaulted: false, IsCanceled: false }) return PvpPursuitStep.Interrupted;
            if (sparrow.Owns(provider, route)) return shifted ? PvpPursuitStep.NextSegment : PvpPursuitStep.Active;
            if (sparrow.Arrived(provider, route)) return shifted ? PvpPursuitStep.NextSegment : PvpPursuitStep.Finished;
            if (sparrow.Failed(provider, route)) return shifted ? PvpPursuitStep.NextSegment : Decline(now);
            return PvpPursuitStep.Interrupted;
        }

        internal PvpPursuitStep Tick(Vector3 player, Vector3 destination, long now)
        {
            if (trip?.Active == true) return Watch(player, destination, now);
            if (!PvpPursuitRoute.WithinReach(player, destination) || territory() == 0 ||
                !TryRead(out var state, out var providers))
                return provider == null ? PvpPursuitStep.Waiting : PvpPursuitStep.Interrupted;
            if (provider == null)
            {
                var choice = PvpPursuitRoute.Select(state, inDuty(), pathfinderFailed, now < retrySparrow);
                if (choice == PvpPursuitProvider.Pathfinder)
                {
                    trip ??= new(api);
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
                        nextRetarget = now + 200;
                        return PvpPursuitStep.Active;
                    }
                    if (submission is PathfinderResult.Busy or PathfinderResult.Interrupted) return PvpPursuitStep.Waiting;
                    return RetryGround();
                }
                if (choice != PvpPursuitProvider.Sparrow || providers.Sparrow == null) return PvpPursuitStep.Waiting;
                provider = providers.Sparrow;
                zone = territory();
                start = player;
                goal = destination;
                began = now;
                cancel = new();
                try { query = sparrow.Calculate(provider, start, goal, cancel.Token); }
                catch (NavigationDeclined) { return Decline(now); }
                Observe(query);
                return PvpPursuitStep.Active;
            }

            if (provider != providers.Sparrow || zone != territory() || now - began > 5000) return PvpPursuitStep.Interrupted;
            const NavigationEngine selected = NavigationEngine.Sparrow;
            if (route != null)
            {
                // An idle provider may have completed the ticket between scans.
                // Read its result before classifying the loss of control.
                if (state.Yield && !state.CanContinue(selected, false, sparrow.Owns(provider, route)))
                    return PvpPursuitStep.Interrupted;
                return Watch(player, destination, now);
            }

            if (query == null || Vector3.DistanceSquared(start, player) > 1 ||
                !state.CanContinue(selected, true, false) || query.IsCanceled) return PvpPursuitStep.Interrupted;
            if (Vector3.DistanceSquared(goal, destination) > 1) return PvpPursuitStep.NextSegment;
            var result = PvpPursuitControl.Query(query, now - began);
            if (result != PvpPursuitStep.Active)
                return result == PvpPursuitStep.Declined ? Decline(now) : result;
            // The provider may clear its own pending flag a frame after completing.
            if (!query.IsCompletedSuccessfully || !state.CanSubmit(selected)) return PvpPursuitStep.Active;
            var points = query.Result;
            if (!PvpPursuitRoute.Valid(start, goal, points)) return Decline(now);
            route = [.. points];
#if JOURNAL
            JournalRequest = JournalDriver;
#endif
            try { movement = sparrow.Move(provider, route); }
            catch (NavigationDeclined) { return Decline(now); }
            Observe(movement);
            return Watch(player, destination, now);
        }

        // Recheck all providers before starting another query after a failed trip.
        private PvpPursuitStep RetryGround()
        {
            pathfinderFailed = true;
            // Revalidate this cast on the next scan. Never send a second
            // mover on the same frame as a failure or Stop.
            return PvpPursuitStep.NextSegment;
        }

        private PvpPursuitStep Decline(long now)
        {
            retrySparrow = now + 1800;
            return PvpPursuitStep.Declined;
        }

        private static void Observe(Task task) =>
            _ = task.ContinueWith(static done => _ = done.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        internal void Release()
        {
            if (trip != null)
            {
                trip.Dispose();
                released = trip;
                trip = null;
            }
            if (provider == null) return;
            try
            {
                if (route != null && api.GetPlugin(provider) is { IsLoaded: true })
                    sparrow.Stop(provider, route); // Rechecks the submitted ticket.
                else if (query is { IsCompleted: false }) cancel?.Cancel();
            }
            finally
            {
                cancel?.Dispose();
                cancel = null;
                query = null;
                movement = null;
                route = null;
                provider = null;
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
