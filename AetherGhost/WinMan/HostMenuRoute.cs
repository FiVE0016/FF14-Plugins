using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using Dalamud.Interface;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace LocalToolkit.WinMan;

// Only the four CN SystemMenuIntegration commands. The chat commands, other
// plugins' public API calls and the saved native window tabs remain independent.
internal sealed unsafe class HostMenuRoute : IDisposable
{
    private readonly IPluginLog log;
    private readonly IGamepadState? pad;
    private readonly Func<ToolPage, bool> open;
    private readonly Hook<UIModule.Delegates.ExecuteMainCommand> hook;

    internal static ToolPage? Destination(uint id) => id switch
    {
        69420 or 69422 => ToolPage.Plugins,
        69421 or 69423 => ToolPage.HostSettings,
        _ => null,
    };

    internal static bool Compatible(Assembly assembly)
    {
        var type = assembly.GetType("Dalamud.Game.Internal.SystemMenuIntegration");
        bool Match(string name, int id) => type?.GetField(name, BindingFlags.NonPublic | BindingFlags.Static)
            is { IsLiteral: true } field && field.GetRawConstantValue() is int value && value == id;
        return assembly.GetName().Version?.Major == 15 && Match("SystemMenuPluginsId", 69420)
            && Match("SystemMenuSettingsId", 69421) && Match("MainCrossPluginsId", 69422)
            && Match("MainCrossSettingsId", 69423);
    }

    private HostMenuRoute(IGameInteropProvider interop, IGamepadState? gamepad, IPluginLog logger,
        Func<ToolPage, bool> show)
    {
        log = logger;
        pad = gamepad;
        open = show;
        var table = UIModule.StaticVirtualTablePointer;
        if (table == null || table->ExecuteMainCommand == null) throw new NotSupportedException();
        hook = interop.HookFromAddress<UIModule.Delegates.ExecuteMainCommand>((nint)table->ExecuteMainCommand, Dispatch);
        try { hook.Enable(); }
        catch { hook.Dispose(); throw; }
    }

    internal static HostMenuRoute? TryCreate(IGameInteropProvider interop, IGamepadState? gamepad, IPluginLog log,
        Func<ToolPage, bool> show)
    {
        try
        {
            if (!Compatible(typeof(IDalamudPluginInterface).Assembly)) throw new NotSupportedException();
            var route = new HostMenuRoute(interop, gamepad, log, show);
            log.Information("[插件中心] 已接入卫月系统菜单，原版命令保持可用。");
            return route;
        }
        catch (Exception ex)
        {
            log.Warning("[插件中心] 菜单接入不可用，保留原版入口。{Error}", DiagnosticPrivacy.Error(ex));
            return null;
        }
    }

    private void Dispatch(UIModule* module, uint command)
    {
        if (Destination(command) is { } page && (command < 69422 || pad != null))
        {
            try
            {
                if (open(page))
                {
                    if (command >= 69422) pad!.EnableGamepadNav = true;
                    return;
                }
            }
            catch (Exception ex) { log.Warning("[插件中心] 改用原版入口。{Error}", DiagnosticPrivacy.Error(ex)); }
        }
        hook.Original(module, command);
    }

    public void Dispose() => hook.Dispose();
}

internal sealed partial class WindowManagerModule
{
    private readonly HostMenuRoute? menuRoute;

    private bool OpenManagement(ToolPage target)
    {
        if (disposed || framework.IsFrameworkUnloading || preferences?.Current.ManageSystemMenu != true) return false;
        Navigate(target);
        Show();
        return true;
    }

    private void DrawMenuPreference()
    {
        if (preferences == null) return;
        var enabled = preferences.Current.ManageSystemMenu;
        if (ImGui.Checkbox("接管系统菜单的插件与设置入口", ref enabled))
            StoreAppearance(c => c.ManageSystemMenu = enabled);
        if (enabled && menuRoute == null) ImGui.TextDisabled("此卫月版本暂用原版菜单");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("原版命令仍可使用  /xlplugins  /xlsettings");
    }

    private bool OpenNativeSettings(SettingsOpenKind kind, string? query = null) =>
        OpenNativePage(() => pi.OpenDalamudSettingsTo(kind, query), "/xlsettings");

    private bool OpenNativeInstaller(PluginInstallerOpenKind kind, string? query = null) =>
        OpenNativePage(() => pi.OpenPluginInstallerTo(kind, query), "/xlplugins");

    private bool OpenNativePage(Func<bool> openPage, string command)
    {
        try
        {
            if (!openPage()) return false;
            if (manager is { Ready: true })
            {
                foreach (var group in config.Groups)
                foreach (var member in group.Members)
                    if (RestoreMatch.TryGetDalamudCommand(member.LiveName, out var match) && match == command)
                    {
                        manager.RevealWindow(member.LiveName);
                        return true;
                    }
            }
            return true;
        }
        catch (Exception ex)
        {
            log.Warning("[卫月入口] 原版窗口暂时不可用。{Error}", DiagnosticPrivacy.Error(ex));
            return false;
        }
    }
}
