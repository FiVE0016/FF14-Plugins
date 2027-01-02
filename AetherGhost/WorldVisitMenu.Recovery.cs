namespace LocalToolkit;

// Retry a leg, never the original command. One owner retains the destination.
// Waiting, including waiting for an accepted transfer, has no attempt limit.
internal sealed class TravelRecovery
{
    private long due, quiet;
    private int failures;
    internal bool Waiting { get; private set; }
    internal uint Landing { get; private set; }
    internal int Attempts => failures;

    internal void Defer(long now, uint landing = 0)
    {
        if (landing != 0) Landing = landing;
        if (Waiting) return;
        Waiting = true;
        quiet = 0;
        if (failures < int.MaxValue) ++failures;
        due = now + Math.Min(8000, 450 << Math.Min(5, failures - 1));
    }

    internal bool Resume(long now, ulong expected, ulong current, uint zone, bool available, bool manual)
    {
        if (!Waiting) return false;
        if (expected == 0 || current != expected || zone == 0 || !available || manual ||
            Landing != 0 && zone != Landing)
        {
            quiet = 0;
            return false;
        }
        if (quiet == 0) quiet = now + 450;
        if (now < quiet || now < due) return false;
        Waiting = false;
        Landing = 0;
        return true;
    }

    internal void Clear()
    {
        due = quiet = 0;
        Waiting = false;
        failures = 0;
        Landing = 0;
    }
}
