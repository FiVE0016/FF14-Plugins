namespace LocalToolkit;

internal sealed class ToolboxPreferences(Configuration? initial, Action<Configuration> save)
{
    private readonly object sync = new();
    private Configuration current = initial ?? new Configuration();

    internal Configuration Current => Volatile.Read(ref current);
    internal MemoryDiagnostics? Memory { get; set; }

#if DREDGEN
    // A wheel burst changes both the disk and any tactical ranges following it.
    // Publish each step immediately, but persist only after the gesture settles.
    private long crystalSaveAt;
    private Task? crystalWrite;

    internal void SetCrystalRange(int meters, long now)
    {
        lock (sync)
        {
            var map = current.PvpMap with { CrystalRange = meters };
            if (map.CrystalRange == current.PvpMap.CrystalRange) return;
            var next = current.Copy();
            next.Version = Math.Max(next.Version, Configuration.CurrentVersion);
            next.PvpMap = map;
            Volatile.Write(ref current, next);
            crystalSaveAt = now + 400;
        }
    }

    // ConfigStorage keeps the last serialized document. Finish its only writer
    // before a normal update or unload can save a newer snapshot.
    private void FinishCrystalWrite(long now, bool replacing)
    {
        if (crystalWrite is not { } job) return;
        crystalWrite = null;
        try { job.GetAwaiter().GetResult(); }
        catch
        {
            if (crystalSaveAt == 0) crystalSaveAt = now + 5000;
            if (!replacing) throw;
        }
    }

    internal void FlushCrystalRange(long now, bool closing)
    {
        var due = Volatile.Read(ref crystalSaveAt);
        if (!closing && (due == 0 || now < due) && Volatile.Read(ref crystalWrite) is not { IsCompleted: true }) return;
        lock (sync)
        {
            if (!closing && crystalWrite is { IsCompleted: false }) return;
            FinishCrystalWrite(now, closing);
            if (crystalSaveAt == 0 || !closing && now < crystalSaveAt) return;
            var snapshot = current;
            if (closing) save(snapshot);
            else crystalWrite = Task.Run(() => save(snapshot));
            crystalSaveAt = 0;
        }
    }
#endif

#if !DREDGEN
    // Runtime state only. A completed pull never becomes a saved preference.
    internal ManualActionPriority? ManualActions { get; set; }
    internal DutyCountdownMonitor? Countdown { get; set; }
    internal bool WaitingForCountdown => Countdown?.Blocked == true;
    internal bool WaitForPreparation => WaitingForCountdown && Countdown?.Preparing != true;
#endif

    internal void Update(Action<Configuration> change)
    {
        lock (sync)
        {
            var next = current.Copy();
#if !DREDGEN
            if (next.FavoriteTools.Remove("自动复活时保留即刻咏唱"))
                next.FavoriteTools.Add("复活统一管理");
#endif
            next.Version = Math.Max(next.Version, Configuration.CurrentVersion);
            change(next);
#if DREDGEN
            FinishCrystalWrite(Environment.TickCount64, true);
#endif
            save(next);
#if DREDGEN
            crystalSaveAt = 0;
#endif
            Volatile.Write(ref current, next);
        }
    }
}
