namespace LocalToolkit;

// One match, on the framework thread. Action effects can precede the visible
// status. Never promote a prediction to a real status or extend an ended Guard.
internal sealed class PvpGuardWatch
{
    internal const int BridgeMs = 600;
    internal const int RecastMs = 30000;
    private const int DurationMs = 4000;
    private sealed class Window
    {
        internal long Used, Began, Ended, Seen, LastClear, ClearBefore, LastGuard;
        internal uint Job;
        internal ulong Sequence;
        internal bool Active;
    }
    private readonly Dictionary<uint, Window> windows = new(80);
    internal int WindowCount => windows.Count;

    internal static bool IsGuard(uint id) => id is 29054 or 29735;

    internal void Used(uint id, long at, ulong sequence)
    {
        if (id is 0 or 0xE0000000 || at <= 0) return;
        if (!windows.TryGetValue(id, out var w)) windows[id] = w = new();
        // Duplicate effects and the cancel button must not reset the cooldown.
        if (w.Used > 0 && (at - w.Used < 5000 || sequence != 0 && sequence == w.Sequence)) return;
        if (w.Began > 0 && at >= w.Began && at - w.Began < 5000)
        {
            if (!w.Active || at - w.Began > BridgeMs) return;
        }
        w.Used = at;
        w.Sequence = sequence;
    }

    internal void Observe(uint id, uint job, long at, bool guarded)
    {
        if (id is 0 or 0xE0000000 || job == 0 || at <= 0) return;
        if (!windows.TryGetValue(id, out var w) || w.Job != 0 && w.Job != job)
            windows[id] = w = new();
        if (w.Seen > at) return;
        w.Job = job;
        w.Seen = at;
        if (guarded)
        {
            if (!w.Active)
            {
                w.ClearBefore = w.LastClear;
                w.Began = w.Used > 0 && at - w.Used is >= 0 and <= BridgeMs ? w.Used : at;
                w.Ended = 0;
            }
            w.LastGuard = at;
        }
        else
        {
            if (w.Active) w.Ended = at;
            w.LastClear = at;
        }
        w.Active = guarded;
    }

    // A short, independent veto while the client is still applying the effect.
    internal bool Pending(uint id, long now) => windows.TryGetValue(id, out var w) &&
        w.Used > 0 && w.Ended < w.Used && now - w.Used is >= 0 and <= BridgeMs;

    // A real transition can invalidate an earlier "unavailable" result.
    // Neither a first clear observation nor a pending Guard is a transition.
    internal long LastEnd(uint id) => windows.TryGetValue(id, out var w) && !w.Active &&
        w.Used <= w.Ended && w.LastGuard > 0 && w.Ended - w.LastGuard is >= 0 and <= 450 ? w.Ended : 0;

    internal void Prune(long now)
    {
        foreach (var (id, w) in windows)
            if (now - w.Seen > 450 && !Pending(id, now)) windows.Remove(id);
    }

    // Only an observed end grants preference. A first sighting mid-Guard
    // supplies a conservative lower bound, never a full fresh 30 seconds.
    internal int Priority(uint id, long now, int impactMs)
    {
        if (!windows.TryGetValue(id, out var w) || w.Active || w.Ended <= 0 ||
            now < w.Ended || now - w.Seen > 450 || w.Used > w.Ended) return 0;
        var start = w.Used > 0 && w.Began - w.Used is >= 0 and <= BridgeMs
            ? w.Used : w.ClearBefore > 0 && w.Began - w.ClearBefore is >= 0 and <= 350
                ? w.ClearBefore : w.Began - DurationMs;
        var left = start + RecastMs - now - 500;
        if (left <= 0) return 0;
        if (impactMs >= left) return -1;
        return now - w.Ended <= 8000 ? 2 : 1;
    }

    internal enum Overlap { None, Before, After, Uncertain }

    // For diagnostics only. Priority == 0 also covers missing observations.
    internal string Describe(uint id, long now)
    {
        if (Pending(id, now)) return "近期见防御动作";
        if (!windows.TryGetValue(id, out var w) || now - w.Seen is < 0 or > 450) return "防御冷却未知";
        if (w.Active) return "防御生效中";
        if (w.Ended <= 0 || w.Used > w.Ended) return "防御冷却未知";
        if (Priority(id, now, 1) > 0) return "防御预计冷却中";
        return now - w.Began >= RecastMs ? "防御可能可用" : "已见交防，恢复时间不确定";
    }

    // This check only owns immunity and the cooldown window. The separate
    // active-Guard filter still evaluates lethality for this exact skill.
    internal bool CanSpend(uint id, long now, int impactMs, uint action,
        ReadOnlySpan<uint> effects, ReadOnlySpan<uint> own) =>
        CheckWindow(id, now, impactMs, action, effects, own, false, 0, 0, out _);

    internal bool CheckWindow(uint id, long now, int impactMs, uint action,
        ReadOnlySpan<uint> effects, ReadOnlySpan<uint> own, bool automatic, uint job, int hp,
        out PvpGuardRelief.Reason applied, bool comboRelief = true, bool dancerFollow = false)
    {
        applied = PvpGuardRelief.Reason.None;
        if (effects.Contains(3180u) || !(PvpMitigation.DamageTaken(action, effects, own) > 0)) return false;
        if (PvpMitigation.PiercesGuard(action)) return true;
        if (impactMs <= 0) return false;
        if (Pending(id, now) || PvpGuardPolicy.Guarded(effects)) return PvpGuardPolicy.RemovesGuard(action);
        // A genuine Guard window must not authorize a stale replacement. Test
        // the live statuses for both the first probe and the final recheck.
        var star = automatic && PvpGuardRelief.IsStar(action);
        if (star && (!PvpGuardRelief.MatchesStar(action, job, own) || effects.Contains(1420u) ||
            effects.Contains(895u) || effects.Contains(394u))) return false;
        if (PvpGuardImpact.RoutineSpell(action) || Priority(id, now, impactMs) > 0) return true;
        // Only the historical cooldown requirement can be relaxed. Never
        // create a Guard record, or grant the target a better ranking.
        if (star)
        {
            applied = PvpGuardRelief.Reason.ElementalStar;
            return true;
        }
        if (!automatic || !comboRelief || effects.Contains(1420u)) return false;
        applied = dancerFollow && job == PvpDancerPolicy.Job && action is PvpDancerPolicy.Blade or PvpDancerPolicy.Star &&
            effects.Contains(PvpDancerPolicy.Charm) ? PvpGuardRelief.Reason.Combo : PvpGuardRelief.Classify(action, job, hp, own);
        return applied != PvpGuardRelief.Reason.None;
    }

    // Use the packet timestamp, never the later frame that drained the queue.
    // A new status seen only after impact cannot prove the target was guarding.
    internal Overlap AtHit(uint id, long sent, long hit)
    {
        if (!windows.TryGetValue(id, out var w) || w.Began == 0 || hit < sent ||
            w.Ended > 0 && w.Ended <= hit || hit - w.LastGuard > 350) return Overlap.None;
        if (w.Began > hit) return Overlap.None;
        if (w.Ended > hit && w.LastGuard < hit) return Overlap.Uncertain;
        if (w.Began < sent) return Overlap.Before;
        if (w.Began > sent && (w.Used == w.Began || w.ClearBefore >= sent)) return Overlap.After;
        return Overlap.Uncertain;
    }
}
