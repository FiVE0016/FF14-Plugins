using Dalamud.Plugin.Services;

namespace LocalToolkit;

// The sampler is driven by the existing framework, not a timer/thread that
// might keep an old plugin alive. No code runs from the shared history.
internal sealed class MemoryMonitor : IDisposable
{
    private readonly ToolboxPreferences preferences;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly MemoryDiagnostics diagnostics;
    private bool disposed;

    private MemoryMonitor(object owner, ToolboxPreferences preferences, IFramework framework,
        IPluginLog log, Action<MemoryCounters> read)
    {
        this.preferences = preferences;
        this.framework = framework;
        this.log = log;
        diagnostics = new(owner, read, message => log.Information("{MemoryReport}", message));
        framework.Update += Update;
        preferences.Memory = diagnostics;
    }

    internal static MemoryMonitor? Attach(object owner, ToolboxPreferences preferences, IFramework framework,
        IPluginLog log, Action<MemoryCounters> read)
    {
        try { return new(owner, preferences, framework, log, read); }
        catch (Exception ex)
        {
            log.Warning("[内存诊断] 启动失败，其他功能继续运行。{Error}", DiagnosticPrivacy.Error(ex));
            return null;
        }
    }

    private void Update(IFramework _)
    {
        if (disposed) return;
        try { diagnostics.Tick(preferences.Current.MemoryDiagnosticsEnabled, Environment.TickCount64); }
        catch (Exception ex) { log.Warning("[内存诊断] 本次采样失败。{Error}", DiagnosticPrivacy.Error(ex)); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        preferences.Memory = null;
        try { framework.Update -= Update; }
        catch (Exception ex) { log.Warning("[内存诊断] 解除订阅失败。{Error}", DiagnosticPrivacy.Error(ex)); }
        try { diagnostics.Close(preferences.Current.MemoryDiagnosticsEnabled, Environment.TickCount64, framework.IsInFrameworkUpdateThread); }
        catch (Exception ex) { log.Warning("[内存诊断] 卸载前采样失败。{Error}", DiagnosticPrivacy.Error(ex)); }
    }
}
