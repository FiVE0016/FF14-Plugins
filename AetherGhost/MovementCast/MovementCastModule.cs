using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit.MovementCast;

internal sealed class MovementCastModule : IDisposable
{
    private readonly IDalamudPluginInterface pi;
    private readonly ToolboxPreferences preferences;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly Func<CastCoordinator> createCoordinator;
    private readonly object sync = new();
    private CastCoordinator? coordinator;
    private long nextCheck;
    private string? problem;
    private volatile bool disposed;

    internal MovementCastModule(IDalamudPluginInterface pi, ToolboxPreferences preferences, IGameInteropProvider interop,
        IFramework framework, IClientState client, ICondition condition, IObjectTable objects, ICommandManager commands,
        IChatGui chat, IPluginLog log, ITargetManager targets, IDataManager data, CliffGuardModule? cliffGuard = null,
        PartySupport? partySupport = null)
    {
        this.pi = pi;
        this.preferences = preferences;
        this.framework = framework;
        this.log = log;
        createCoordinator = () => new(pi, interop, framework, client, condition, objects, commands, chat, log, targets, data,
            () => Enabled, () => EvadeEnabled, SetEnabled, cliffGuard, partySupport, preferences.Countdown, preferences.ManualActions);
        framework.Update += Update;
    }

    internal ToolboxPreferences Preferences => preferences;
    internal bool EvadeEnabled => preferences.Current.EvadeBeforeCast;
    internal string EvadeStatus => !EvadeEnabled ? "已关闭，不主动中断当前吟唱。" :
        problem ?? coordinator?.EvadeStatus ?? "等待机制避险就绪。";

    internal bool Enabled => preferences.Current.CoordinateMovementAndCast;
    internal bool EvadeReady => SkillGuardReady && Environment.TickCount64 - coordinator!.LastInput > 180;
    internal bool SkillGuardReady => coordinator != null && !disposed;

    internal string Status => problem ?? (!Enabled ? "推迟自动读条已关闭。" :
        coordinator?.Status ?? "等待自动读条保护就绪。");

    internal void SetEnabled(bool value) => _ = framework.RunOnFrameworkThread(() =>
    {
        try
        {
            if (disposed || value == Enabled) return;
            preferences.Update(config => config.CoordinateMovementAndCast = value);
            log.Information("内置移动与咏唱协调已{State}。", value ? "开启" : "关闭");
            nextCheck = 0;
            Update(framework);
        }
        catch (Exception error)
        {
            problem = "无法保存移动与咏唱协调设置，请查看卫月日志。";
            nextCheck = Environment.TickCount64 + 5_000;
            log.Warning(error, "无法保存移动与咏唱协调设置。");
        }
    });

    internal void Effect(uint caster, uint action, uint sequence) =>
        Volatile.Read(ref coordinator)?.Effect(caster, action, sequence);

    internal bool ShouldDelayWrathAction(uint actionId) => coordinator?.ShouldDelayWrathAction(actionId) == true;

    internal bool ShouldDelayBossAction(uint actionId) => coordinator?.ShouldDelayBossAction(actionId) == true;

    private void Update(IFramework _)
    {
        lock (sync)
        {
            if (!disposed) Refresh();
        }
    }

    private void Refresh()
    {
        var now = Environment.TickCount64;
        if (now < nextCheck) return;
        nextCheck = now + 2_000;
        var config = preferences.Current;
        var standalone = pi.InstalledPlugins.Any(plugin => plugin.InternalName == "MovementCastCoordinator" && plugin.IsLoaded);
        var needed = config.ManualActionPriority || config.CoordinateMovementAndCast || config.EvadeBeforeCast ||
            config.ManualTargetPriority || config.AttackWithoutTarget || config.PauseAutomationWhenSheathed ||
            config.SmartEvade || config.WaitForFirstCountdown || (config.CliffGuard && config.CliffGuardDash);
        if (!needed || standalone)
        {
            Stop();
            problem = needed && standalone ? "独立版正在运行，内置协调已让出控制。" : null;
            return;
        }
        if (coordinator != null)
        {
            problem = null;
            return;
        }
        try
        {
            coordinator = createCoordinator();
            problem = null;
            log.Information("内置移动与咏唱协调的技能接口已就绪。");
            log.Information("[机制避险优先于吟唱] 开启 {Enabled}，施法判定记录 cast-escape.csv。", EvadeEnabled);
        }
        catch (Exception error)
        {
            const string message = "内置协调暂不可用，请查看卫月日志。";
            if (problem != message) log.Warning(error, "内置移动与咏唱协调启动失败。");
            problem = message;
            nextCheck = now + 10_000;
        }
    }

    private void Stop()
    {
        var current = coordinator;
        coordinator = null;
        current?.Dispose();
    }

    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            framework.Update -= Update;
            Stop();
        }
    }
}
