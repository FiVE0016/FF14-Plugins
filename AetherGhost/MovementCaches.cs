namespace LocalToolkit;

internal static partial class ReloadBridge
{
    static partial void ClearPluginCaches()
    {
        BossRotationTargetAdapter.ClearCache();
        EvadeNavigation.ClearCache();
        VnavNavigation.ClearCache();
        NavexNavigation.ClearCache();
    }
}
