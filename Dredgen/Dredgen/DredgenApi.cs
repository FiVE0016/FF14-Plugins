using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace LocalToolkit;

internal sealed class DredgenApi : IDisposable
{
    private readonly ICallGateProvider<int> state;
    private readonly ICallGateProvider<string, bool, bool> control;
    private readonly PvpCombatModule combat;
    private readonly Action<string> open;

    internal DredgenApi(IDalamudPluginInterface pi, PvpCombatModule combat, Action<string> open)
    {
        this.combat = combat;
        this.open = open;
        state = pi.GetIpcProvider<int>("Dredgen.State.v1");
        control = pi.GetIpcProvider<string, bool, bool>("Dredgen.Control.v1");
        state.RegisterFunc(Read);
        try { control.RegisterFunc(Set); }
        catch { state.UnregisterFunc(); throw; }
    }

    internal static int Pack(bool rotation, bool radar, bool hud, bool selected, bool suppressed) =>
        (rotation ? 1 : 0) | (radar ? 2 : 0) | (hud ? 4 : 0) | (selected ? 8 : 0) | (suppressed ? 16 : 0);

    private int Read()
    {
        var c = combat.Preferences.Current;
        return Pack(combat.AutomationHeld, c.PvpRadar, c.PvpTacticalHud, c.PvpPreferSelected, c.PauseBossTargetInPvp)
            | (combat.QuickOpen ? 32 : 0);
    }

    private bool Set(string key, bool value)
    {
        if (key.StartsWith("open:", StringComparison.Ordinal))
        {
            open(key[5..]);
            return true;
        }
        switch (key)
        {
            case "rotation":
                return combat.SetFromIpc(value);
            case "radar":
                combat.Preferences.Update(c => c.PvpRadar = value);
                return true;
            case "pvpTarget":
                combat.Preferences.Update(c => c.PvpPreferSelected = value);
                return true;
            default: return false;
        }
    }

    public void Dispose()
    {
        control.UnregisterFunc();
        state.UnregisterFunc();
    }
}
