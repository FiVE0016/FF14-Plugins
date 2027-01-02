using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Plugin;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private HostSettings? hostSettings;
    private int hostGroup;
    private string hostFilter = "";
    private string? hostNotice;
    private bool hostUnavailable;

    private void DrawHostSettings()
    {
        var groups = HostSettings.Groups;
        var em = ImGui.GetFontSize();
        var resetScroll = ToolboxUi.Jump?.Shortcut != null;
        for (var i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            var label = hostSettings?.Count > 0 && group.Options.Any(o => hostSettings.Pending(o.Key))
                ? group.Name + " *" : group.Name;
            if (i > 0) ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(label).X + 2 * ImGui.GetStyle().FramePadding.X);
            if (ToolboxUi.Tab(label, i == hostGroup && string.IsNullOrWhiteSpace(hostFilter)))
            {
                hostGroup = i;
                hostFilter = "";
                resetScroll = true;
            }
        }
        ToolboxHelp.SameLineIfFits(em * 6);
        if (ImGui.Button("原版设置")) OpenHostTab(groups[hostGroup].Tab);
        ToolboxHelp.Inline(MaintenanceHelpTopics.HostSettings);

        var width = ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemWidth(width > 19 * em ? width - 7 * em : -1);
        resetScroll |= ImGui.InputTextWithHint("##hostFilter", "搜索全部卫月设置", ref hostFilter, 100);
        var query = hostFilter.Trim();
        if (query.Length > 0)
        {
            ToolboxHelp.SameLineIfFits(6 * em);
            // The repository and DTR pages have no searchable SettingsEntry rows.
            var direct = groups.FirstOrDefault(g => (g.Tab == HostSettings.Repositories || g.Tab == HostSettings.InfoBar) &&
                (g.Name.Contains(query) || g.Native.Contains(query) || g.Options.Any(o => o.Matches(query))));
            if (direct != null)
            {
                if (ImGui.Button("原版" + direct.Name)) OpenHostTab(direct.Tab);
            }
            else if (ImGui.Button("原版搜索")) OpenHostTab(groups[0].Tab, query);
        }

        if (!hostUnavailable)
        {
            try
            {
                hostSettings ??= HostSettings.Bind(typeof(IDalamudPluginInterface).Assembly)();
                DrawHostOptions(hostSettings, query, resetScroll);
                return;
            }
            catch (Exception ex)
            {
                hostUnavailable = true;
                log?.Warning("[卫月设置] {Error}", DiagnosticPrivacy.Error(ex.GetBaseException()));
            }
        }

        ImGui.TextWrapped("当前卫月设置接口不可用。请切换分类，点击「原版设置」，或使用 /xlsettings。");
        if (ImGui.Button("重新检查接口")) hostUnavailable = false;
        if (hostNotice != null) ImGui.TextWrapped(hostNotice);
    }

    private void OpenHostTab(SettingsOpenKind tab, string? query = null)
    {
        hostNotice = OpenNativeSettings(tab, query) ? null : "原版窗口尚未就绪，请使用 /xlsettings。";
    }

    private void DrawHostOptions(HostSettings settings, string query, bool resetScroll)
    {
        var nativeOpen = settings.NativeOpen;
        var em = ImGui.GetFontSize();
        ImGui.BeginDisabled(nativeOpen || settings.Count == 0);
        try
        {
            if (ImGui.Button("保存更改") && !nativeOpen) hostNotice = settings.Save();
        }
        finally { ImGui.EndDisabled(); }
        if (settings.Count > 0)
        {
            ToolboxHelp.SameLineIfFits(6 * em);
            if (ImGui.Button("放弃草稿"))
            {
                settings.Discard();
                hostNotice = null;
            }
            ToolboxHelp.SameLineIfFits(9 * em);
            ImGui.TextColored(ToolboxUi.Accent, $"待保存 {settings.Count} 项");
        }
        else if (!nativeOpen && hostNotice == null)
        {
            ToolboxHelp.SameLineIfFits(15 * em);
            ImGui.TextDisabled("保存后应用到所有角色");
        }
        if (hostNotice != null) ImGui.TextWrapped(hostNotice);
        if (nativeOpen) ImGui.TextWrapped("原版卫月设置已打开。请先在原版保存或放弃更改并关闭窗口，再从这里编辑。");
        ImGui.Separator();

        var scroll = ImGui.GetContentRegionAvail().Y > 8 * em;
        var visible = !scroll || ImGui.BeginChild("##hostOptions", Vector2.Zero, false);
        try
        {
            if (!visible) return;
            if (resetScroll) ImGui.SetScrollY(0);
            var found = false;
            foreach (var group in HostSettings.Groups)
            {
                if (query.Length == 0 && group != HostSettings.Groups[hostGroup]) continue;
                var all = group.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
                var advanced = all || group.Native.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!advanced && !group.Options.Any(o => o.Matches(query))) continue;

                found = true;
                ImGui.PushID((int)group.Tab);
                try
                {
                    if (query.Length > 0) ToolboxUi.Section(group.Name);
                    foreach (var option in group.Options)
                    {
                        if (!all && !option.Matches(query)) continue;
                        var value = settings.Read(option.Key);
                        if (value == null)
                        {
                            ImGui.TextWrapped($"{option.Title}暂不可用，请到原版查看。");
                            advanced = true;
                            continue;
                        }

                        ImGui.PushID(option.Key);
                        ImGui.BeginDisabled(nativeOpen);
                        try
                        {
                            var change = DrawHostControl(option, value, settings.Pending(option.Key));
                            if (!nativeOpen && change != null)
                            {
                                settings.Stage(option.Key, change);
                                hostNotice = null;
                            }
                        }
                        finally { ImGui.EndDisabled(); ImGui.PopID(); }
                    }
                    if (advanced)
                    {
                        ImGui.Separator();
                        if (ImGui.Button($"原版 · {group.Name}")) OpenHostTab(group.Tab);
                        ToolboxHelp.SameLineIfFits(12 * em);
                        ImGui.TextWrapped(group.Native);
                    }
                }
                finally { ImGui.PopID(); }
            }
            if (!found) ImGui.TextWrapped("未找到匹配项。可尝试原版搜索，或从「插件」「信息栏」打开对应的原版页面。");
        }
        finally { if (scroll) ImGui.EndChild(); }
    }

    private static object? DrawHostControl(HostSettings.Option option, object value, bool pending)
    {
        var title = pending ? option.Title + " *" : option.Title;
        object? changed = null;
        switch (option.Control)
        {
            case HostSettings.Editor.Startup:
                ImGui.TextWrapped(title);
                var current = value.ToString();
                var modes = HostSettings.StartupModes;
                for (var i = 0; i < modes.Length; ++i)
                {
                    var mode = modes[i];
                    if (i > 0) ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(mode.Label).X + 2 * ImGui.GetStyle().FramePadding.X);
                    if (ToolboxUi.Tab(mode.Label, current == mode.Value))
                        changed = Enum.Parse(value.GetType(), mode.Value);
                }
                break;
            case HostSettings.Editor.Spacing:
                ImGui.TextWrapped(title);
                ImGui.SetNextItemWidth(-1);
                var spacing = (int)value;
                if (ImGui.SliderInt("##spacing", ref spacing, 0, 40, "%d", ImGuiSliderFlags.AlwaysClamp))
                    changed = Math.Clamp(spacing, 0, 40);
                break;
            case HostSettings.Editor.Opacity:
            case HostSettings.Editor.Blur:
                ImGui.TextWrapped(title);
                ImGui.SetNextItemWidth(-1);
                var opacity = option.Control == HostSettings.Editor.Opacity;
                var scale = opacity ? 100f : 1f;
                var amount = (float)value * scale;
                var max = opacity ? 100f : 10f;
                if (ImGui.SliderFloat("##intensity", ref amount, 0, max, "%.1f%%", ImGuiSliderFlags.AlwaysClamp) &&
                    float.IsFinite(amount)) changed = Math.Clamp(amount, 0, max) / scale;
                break;
            default:
                var enabled = value is true or PluginInstallerOpenKind.InstalledPlugins;
                if (ToolboxUi.Toggle(title, ref enabled, "##state"))
                    changed = option.Control == HostSettings.Editor.Installer
                        ? enabled ? PluginInstallerOpenKind.InstalledPlugins : PluginInstallerOpenKind.AllPlugins
                        : enabled;
                break;
        }
        if (option.Hint.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
            try { ImGui.TextWrapped(option.Hint); }
            finally { ImGui.PopStyleColor(); }
        }
        return changed;
    }
}
