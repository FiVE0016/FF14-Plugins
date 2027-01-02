namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long nextPluginHintCheck;
    private PvpPluginHints pluginHints;

    // Only the relevant settings pages read this property. Keep no live plugin
    // objects after enumeration, including across plugin unloads and upgrades.
    internal PvpPluginHints PluginHints
    {
        get
        {
            if (pi == null) return default;
            var now = Environment.TickCount64;
            if (now < nextPluginHintCheck) return pluginHints;
            nextPluginHintCheck = now + 3000;
            try
            {
                pluginHints = PvpPluginHints.Inspect(pi.InstalledPlugins
                    .Where(p => p.InternalName is "WrathCombo" or "BossMod" or "BossModReborn")
                    .Select(p => new PvpPluginHints.Provider(p.InternalName, p.Version, p.IsLoaded, p.IsOutdated, p.IsBanned)),
                    PvpRejectObserver.Supports);
            }
            catch (Exception) { pluginHints = PvpPluginHints.Unknown; }
            return pluginHints;
        }
    }

    internal string? ReportPluginHint => rejectObserver is { Bound: true } or { EffectBound: true } ? null : PluginHints.Report;
}
