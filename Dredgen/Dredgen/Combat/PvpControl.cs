namespace LocalToolkit;

// Zero keeps the saved startup and territory policy of existing installations.
public enum PvpControlMode { Automatic, OneKey, Recommend, Off }

// Scene restrictions suspend live actions. Only a stop command releases
// the user's running session, including while the owner is unavailable.
internal struct PvpRunSession(bool stopped)
{
    internal bool Stopped { get; private set; } = stopped;
    internal bool Requested { get; private set; }
    private bool suspended;
    private bool blockAutoStart = stopped;
    private ulong owner;
    internal bool SameOwner(ulong id) => id is not (0 or ulong.MaxValue) && (owner == 0 || id == owner);
    internal bool Active(ulong id) => !Stopped && Requested && !suspended && SameOwner(id) && owner != 0;
    internal bool AcceptIpc(bool enable, ulong id) => enable ? !blockAutoStart && SameOwner(id) : !Requested;

    internal bool Select(bool automatic, ulong id)
    {
        if (Requested) return false;
        Stopped = false;
        if (automatic) blockAutoStart = false;
        suspended = false;
        owner = !automatic || id is 0 or ulong.MaxValue ? 0 : id;
        Requested = automatic;
        return true;
    }

    internal void Stop(PvpControl control)
    {
        Stopped = true;
        blockAutoStart = true;
        Requested = false;
        suspended = false;
        owner = 0;
        control.Clear();
    }

    internal void Observe(ulong id, bool? scene = null)
    {
        if (blockAutoStart || !SameOwner(id)) return;
        if (scene == true) Requested = true;
        if (scene.HasValue) suspended = !scene.Value;
        if (Requested) owner = id;
    }
}

internal sealed class PvpControl
{
    private readonly record struct Request(long Time, uint Zone, uint Owner, uint Job, ulong Visible, uint Duel);
    private Request? pending;
    private long lastPress = -1;

    internal static string Describe(PvpControlMode mode) => mode switch
    {
        PvpControlMode.Automatic => "自动循环",
        PvpControlMode.OneKey => "一键连招",
        PvpControlMode.Recommend => "仅推荐",
        _ => "关闭",
    };

    internal static bool Coordinate(PvpControlMode mode, bool enabled, bool pvp, bool paused, bool allowed) =>
        pvp && allowed && !paused && (mode == PvpControlMode.OneKey || mode == PvpControlMode.Automatic && enabled);

    internal bool Pending => pending.HasValue;
    private bool available;

    // A null result is the explicit pre-call veto returned by guarded
    // helpers. Even a false native result consumes the current decision.
    internal static bool MayScanNext(bool? result, bool automatic, bool unchanged, bool occupied,
        ushort before, ushort after) =>
        !result.HasValue && automatic && unchanged && !occupied && before == after;

    internal void Clear()
    {
        pending = null;
        available = false;
    }

    // Shared by every submission path, including ground actions and heals.
    internal bool Allow(PvpControlMode mode, bool automatic, bool pressed, uint action)
    {
        if (action == 0) return false;
        if (!pressed) return automatic && mode == PvpControlMode.Automatic;
        if (mode != PvpControlMode.OneKey || !available || automatic) return false;
        available = false;
        return true;
    }

    // A physical press is consumed by the next decision, including a failed
    // decision. Do not buffer it through a cast, a target change or a zoning.
    internal bool Press(PvpControlMode mode, long now, uint zone, uint owner, uint job, ulong visible, uint duel)
    {
        if (mode != PvpControlMode.OneKey || zone == 0 || owner is 0 or 0xE0000000 || job == 0 ||
            lastPress >= 0 && now - lastPress < 100 || Pending) return false;
        pending = new(now, zone, owner, job, visible, duel);
        lastPress = now;
        return true;
    }

    internal bool Consume(PvpControlMode mode, long now, uint zone, uint owner, uint job, ulong visible, uint duel)
    {
        var request = pending;
        pending = null;
        return available = mode == PvpControlMode.OneKey && request is { } key && now - key.Time is >= 0 and <= 200 &&
            key == new Request(key.Time, zone, owner, job, visible, duel);
    }
}
