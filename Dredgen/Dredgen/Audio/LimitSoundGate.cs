namespace LocalToolkit;

// A time window around a full gauge cannot distinguish the other uses of SE 67.
// Only the native "update one bar" call can open this synchronous scope.
internal sealed class LimitSoundGate
{
    internal const int SoundId = 67;
    private int owner, depth;
    private bool candidate, consumed;

    internal void Begin(int bar, int fill, byte silent, bool correctAddon)
    {
        if (depth++ != 0) return;
        owner = Environment.CurrentManagedThreadId;
        consumed = false;
        candidate = correctAddon && bar == 0 && fill == 10000 && silent == 0;
    }

    internal void End()
    {
        if (depth <= 0 || --depth != 0) return;
        owner = 0;
        candidate = consumed = false;
    }

    internal bool Take(uint id, bool ordinary)
    {
        if (depth != 1 || !candidate || consumed || id != SoundId || !ordinary ||
            owner != Environment.CurrentManagedThreadId) return false;
        consumed = true;
        return true;
    }

    internal static bool Full(bool pvp, int count, int units, int capacity) =>
        pvp && count == 1 && capacity > 0 && units == capacity;

    internal static bool CanReplace(bool inFight, bool sameScene, bool enabled, bool full,
        bool fileReady, RadarTone selected, RadarTone? loaded) =>
        inFight && sameScene && enabled && full && fileReady && selected.UseFile &&
        selected.ClipId.Length == 64 && loaded == selected;
}
