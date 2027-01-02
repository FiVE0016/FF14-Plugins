using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using LocalToolkit.Licensing;

namespace LocalToolkit;

// Keep Dalamud service injection explicit. Construct the runtime only after local consent.
public sealed class PluginEntry : IDalamudPlugin
{
    private readonly LicenseGate gate;

    public PluginEntry(IDalamudPluginInterface pi, IGameInteropProvider interop, IObjectTable objects,
        ITargetManager targets, IDataManager data, ICommandManager commands, IChatGui chat,
        IPluginLog log, IFramework framework, IClientState clientState, ICondition condition,
        IDutyState dutyState, IPartyList party, IGameGui gameGui, ITextureProvider textures, ISigScanner scanner,
        IReliableFileStorage files, IPlayerState identity)
    {
        log.Information("[卫月环境] {Runtime}", DalamudRuntime.Current);
        gate = new LicenseGate(pi, framework, commands, log, condition, ["/dredgen"],
            () => new Plugin(pi, interop, objects, targets, data, commands, chat,
                log, framework, clientState, condition, dutyState, party, gameGui,
                textures, scanner, files, identity));
    }

    public void Dispose() => gate.Dispose();
}
