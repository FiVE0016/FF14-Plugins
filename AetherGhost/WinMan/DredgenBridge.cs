using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace LocalToolkit.WinMan;

// IPC carries only primitive types, so either plugin can be unloaded and upgraded independently.
internal sealed class DredgenBridge
{
    private readonly ICallGateSubscriber<int> state;
    private readonly ICallGateSubscriber<string, bool, bool> control;
    private readonly IPluginLog log;

    internal DredgenBridge(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        state = pi.GetIpcSubscriber<int>("Dredgen.State.v1");
        control = pi.GetIpcSubscriber<string, bool, bool>("Dredgen.Control.v1");
    }

    internal static bool? Value(int state, string key)
    {
        var mask = key switch
        {
            "rotation" => 1, "radar" => 2, "hud" => 4, "pvpTarget" => 8,
            "boss" => 16, "quick" => 32, _ => 0,
        };
        return state < 0 || mask == 0 ? null : (state & mask) != 0;
    }

    internal static int Snapshot(ICallGateSubscriber<int> channel)
    {
        try { return channel.HasFunction ? channel.InvokeFunc() : -1; }
        catch { return -1; } // May unload between the two calls.
    }

    internal bool? Read(string key) => Value(Snapshot(state), key);
    internal bool Open(string topic) => Set("open:" + topic, true);
    internal bool Set(string key, bool value)
    {
        try { return control.HasFunction && control.InvokeFunc(key, value); }
        catch (Exception e)
        {
            log.Warning("DREDGEN 暂不可用。{Error}", DiagnosticPrivacy.Error(e));
            return false;
        }
    }
}
