using Dalamud.Game.Gui;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using LocalToolkit.Licensing;

namespace LocalToolkit;

// Keep Dalamud service injection explicit. Construct the runtime only after local consent.
public sealed class PluginEntry : IDalamudPlugin
{
    private readonly LicenseGate gate;

    public PluginEntry(IDalamudPluginInterface pi, IGameInteropProvider interop,
        IObjectTable objects, ITargetManager targets, IDataManager data,
        ICommandManager commands, IChatGui chat, IPluginLog log, IFramework framework,
        IAddonLifecycle lifecycle, IGameGui gameGui, IClientState clientState, ICondition condition, ISigScanner scanner,
        IGameConfig gameConfig, IDutyState dutyState, IPartyList party, IJobGauges gauges,
        ITextureProvider textures, IGamepadState gamepad, IPlayerState playerState, IReliableFileStorage files, IToastGui toasts, ISeStringEvaluator evaluator)
    {
        log.Information("[卫月环境] {Runtime}", DalamudRuntime.Current);
        gate = new LicenseGate(pi, framework, commands, log, condition, ["/windowfix"],
            () => new Plugin(pi, interop, objects, targets, data, commands, chat,
                log, framework, lifecycle, gameGui, clientState, condition, scanner,
                gameConfig, dutyState, party, gauges, textures, gamepad, playerState,
                files, toasts, evaluator));
    }

    public void Dispose() => gate.Dispose();
}
