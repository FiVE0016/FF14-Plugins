namespace LocalToolkit;

internal sealed class ToolboxPreferences(Configuration? initial, Action<Configuration> save)
{
    private readonly object sync = new();
    private Configuration current = initial ?? new Configuration();

    internal Configuration Current => Volatile.Read(ref current);
    internal MemoryDiagnostics? Memory { get; set; }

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
            save(next);
            Volatile.Write(ref current, next);
        }
    }
}
