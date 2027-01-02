using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    internal const string SettingsWindowName = "AETHER GHOST###LocalToolkit.WinMan.Settings";
    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly bool windowCommandRegistered;
    private readonly IPluginLog log;
    private readonly IFramework framework;
    private readonly ICondition condition;
    private readonly WindowConfigurationStore configStore;
    private readonly Configuration config;
    private readonly DockManager? manager;
    private WindowDiagnosticIds? fallbackIds;
    private WindowDiagnosticIds DiagnosticIds => manager?.DiagnosticIds ?? (fallbackIds ??= new());
    private readonly InstallerIconRepair installerIcons;
    private readonly ToolSections maintenance;
    private readonly Action? drawCombat;
    private readonly DredgenBridge? dredgen;
    private readonly Action? drawItems;
    private readonly Action? drawTranslations;
    private bool open = true;
    private bool focusRequested;
    private bool layoutEditDirty;
    private bool layoutEditActive;
    private string filter = string.Empty;
    private string? error;
    private string? commandNotice;
    private bool disposed;
    private readonly ListDragController orderDrag = new();
    private string? orderDragGroupId;

    public WindowManagerModule(IDalamudPluginInterface pluginInterface, ICommandManager commandManager,
        IPluginLog pluginLog, IFramework pluginFramework, IClientState pluginClientState, ICondition condition, IGameInteropProvider interop,
        Func<InstallerIconRepair, ToolSections>? createMaintenance = null, Action? drawCombat = null, Action? drawItems = null,
        Action? drawTranslations = null, ToolboxPreferences? preferences = null,
        DredgenBridge? dredgen = null, ITextureProvider? textures = null, NavigationManager? navigation = null,
        OverviewStatus? overviewStatus = null, OverviewActions? overviewActions = null,
        IGamepadState? gamepad = null, IGameGui? gameGui = null)
    {
        pi = pluginInterface;
        commands = commandManager;
        log = pluginLog;
        framework = pluginFramework;
        this.condition = condition;
        this.drawCombat = drawCombat;
        this.dredgen = dredgen;
        this.preferences = preferences;
        this.navigation = navigation;
        this.overviewStatus = overviewStatus;
        this.overviewActions = overviewActions;
        if (textures != null)
        {
            art = new OverviewArt(textures, pluginLog);
            launcherIcons = new LauncherIcons(textures, log);
        }
        this.drawItems = drawItems;
        this.drawTranslations = drawTranslations;
        var directory = pi.GetPluginConfigDirectory();
        if (preferences != null) overlap = new OverlapMonitor(pi, preferences, log, directory);
        configStore = new WindowConfigurationStore(Path.Combine(directory, "window-manager.json"), log);
        config = configStore.Load();
        var migrated = WindowConfigurationStore.Normalize(config, out var duplicates);
        if (duplicates > 0) log.Information("多屏窗口管理已合并 {Count} 条重复窗口记录。", duplicates);
        if (migrated || configStore.WasRecovered) Save();
        open = PrepareStartup(config, pi.Reason);
        welcomePending = open && preferences?.Current.ShowWelcome == true;
        installerIcons = new InstallerIconRepair(pi, log);
        maintenance = createMaintenance?.Invoke(installerIcons) ?? new();
        RegisterDiagnostics();
        try { manager = new DockManager(pi, config, Save, log, interop)
            {
                IsUnloading = () => framework.IsFrameworkUnloading, Transparency = () => CurrentTransparency, Appearance = BeginUiAppearance,
                MouseClickThrough = () => preferences?.Current.MouseClickThrough == true,
                GameGui = gameGui,
            }; }
        catch (Exception ex) { error = DiagnosticPrivacy.Error(ex); log.Error("多屏窗口管理未启用，{Error}", error); }
        // 启动闸门：只有「插件加载时游戏还没登录」（正常启动游戏）才启用「等齐再一起显示」。
        // 游戏中用插件管理器重新启用插件时不启用，保持原来的即时显示，避免无故空白几秒。
        manager?.SetStartupHold(pluginClientState is null || !pluginClientState.IsLoggedIn);
        windowCommandRegistered = commands.AddHandler("/windowfix", new CommandInfo(OnCommand)
        {
            AllowedInMacros = true,
            HelpMessage = "打开 AETHER GHOST。guide 新手教程，search 关键词 搜索并定位功能。hotbar 打开热键栏，keys 设置快捷键。travel 打开轨道转移，保留 world 跨服入口。mouse 关闭鼠标穿透。plugins 打开插件中心，settings 打开卫月设置。quick 切换 PvP 战斗小窗。hideall、showall、toggleall 控制全部卫月窗口。restore 还原组合尺寸，reset 解除全部组合。memory 打开内存诊断，diagnose 记录缩放诊断，icons 重读开发插件图标。",
        });
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenMainUi += Show;
        pi.UiBuilder.OpenConfigUi += Show;
        pi.UiBuilder.HideUi += HideGroups;
        pi.UiBuilder.ShowUi += ShowGroups;
        restoreAt = DateTime.UtcNow;
        framework.Update += OnFrameworkUpdate;
        pi.ActivePluginsChanged += OnWindowOwnerChanged;
        menuRoute = HostMenuRoute.TryCreate(interop, gamepad, log, OpenManagement);
    }

    private void Save()
    {
        // 退出时即使还在跑渲染回调，也不要覆盖已保存的配置和上一份备份。
        if (framework.IsFrameworkUnloading) return;
        configStore.Save(config);
        layoutEditDirty = false;
    }
    private void Show()
    {
        // Reuse Dalamud's own display gate and ShowUi notification, including unowned plugin windows.
        commands.ProcessCommand("/xlui show");
        welcomePending = false;
        open = true;
        focusRequested = true;
        manager?.RevealWindow(SettingsWindowName);
    }
    private void HideGroups() => manager?.SetHidden(true);
    private void ShowGroups() => manager?.SetHidden(false);
    private void OpenDredgen(string topic)
    {
        if (dredgen?.Open(topic) != true)
        {
            commandNotice = PluginNotice.Missing(pi, PluginNeed.Dredgen) ??
                "DREDGEN 联动接口暂不可用，请检查加载状态或输入 /dredgen 打开。";
            Show();
            return;
        }
        commandNotice = null;
        if (topic == "quick")
        {
            if (dredgen.Read("quick") == true)
                manager?.RevealWindow("PvP 战斗小窗###LocalToolkit.Pvp.Quick");
        }
        else manager?.RevealWindow("DREDGEN  /  THE WOLVES' DEN###Dredgen.Settings");
    }

    internal Action? StopPending { get; init; }

    private void OnCommand(string command, string arguments)
    {
        var argument = arguments.Trim().ToLowerInvariant();
        if (argument is "guide" or "新手教程")
        {
            OpenGuide();
            Show();
            return;
        }
        if (argument is "help" or "manual" or "使用说明")
        {
            Navigate(ToolPage.Manual);
            Show();
            return;
        }
        if (argument == "stop")
        {
            if (navigation?.WorldVisit is { } world) world.StopTravel();
            else navigation?.Flag?.Stop();
            StopPending?.Invoke();
            return;
        }
        if (argument == "search" || argument.StartsWith("search ", StringComparison.Ordinal))
        {
            alternateSearch = !alternateSearch;
            search = arguments.Trim()[6..].Trim();
            destination = null;
            focusSearch = true;
            Show();
            return;
        }
        if (argument == "mouse")
        {
            if (preferences?.Current.MouseClickThrough == true) StoreAppearance(c => c.MouseClickThrough = false);
            Show();
            return;
        }
        if (argument == "memory")
        {
            Navigate(ToolPage.Maintenance, ToolLink.All.First(t => t.Topic == MemoryHelpTopics.Diagnostics));
            Show();
            return;
        }
        if (argument is "world" or "travel" or "house")
        {
            navigation?.WorldVisit?.OpenTravelPage(argument == "world", argument == "house");
            GoToTopic(ToolboxHelp.WorldVisit);
            Show();
            return;
        }
        if (argument is "hotbar" or "keys")
        {
            var topic = argument == "keys" ? InputSettingsPage.Keys : InputSettingsPage.Hotbar;
            Navigate(ToolPage.Input, ToolLink.All.First(t => t.Topic == topic));
            Show();
            return;
        }
        if (argument is "plugins" or "settings")
        {
            Navigate(argument == "plugins" ? ToolPage.Plugins : ToolPage.HostSettings);
            Show();
            return;
        }
        if (argument == "quick")
        {
            OpenDredgen("quick");
            return;
        }
        if (TryGetVisibilityCommand(argument, out var visibilityCommand))
        {
            if (!commands.ProcessCommand(visibilityCommand))
            {
                commandNotice = "卫月全局显示命令不可用，请检查当前卫月版本。";
                log.Warning("全局窗口命令未执行：{Command}", visibilityCommand);
            }
            return;
        }
        if (argument == "diagnose") manager?.StartResizeTrace();
        else if (argument == "reset")
        {
            manager?.RestoreAll();
            if (config.ConfirmGroupClose && manager is { Ready: true } && config.Groups.Count > 0)
            {
                // Show the prompt without reopening the settings tab or expanding its host on cancel.
                commands.ProcessCommand("/xlui show");
                return;
            }
        }
        else if (argument == "icons") installerIcons.Request();
        else if (argument == "restore")
            foreach (var group in config.Groups) manager?.SetWindowMode(group, GroupWindowMode.Normal);
        Show();
    }

    internal static bool TryGetVisibilityCommand(string argument, out string command)
    {
        command = argument.Trim().ToLowerInvariant() switch
        {
            "toggleall" => "/xlui",
            "hideall" => "/xlui hide",
            "showall" => "/xlui show",
            _ => string.Empty,
        };
        return command.Length != 0;
    }

    internal static bool BeginSettingsWindow(ref bool isOpen, bool focus, bool through)
    {
        var area = ImGui.GetMainViewport().WorkSize;
        var unit = ImGui.GetFontSize();
        ImGui.SetNextWindowSize(Vector2.Min(new Vector2(unit * 75, unit * 50), area * .88f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(23, 15) * unit, new Vector2(float.MaxValue));
        if (focus)
        {
            ImGui.SetNextWindowCollapsed(false, ImGuiCond.Always);
            ImGui.SetNextWindowFocus();
        }
        return ImGui.Begin(SettingsWindowName, ref isOpen, FixedPane | ImGuiWindowFlags.NoTitleBar | WindowMouse.Flags(through));
    }

    private void Draw()
    {
        if (disposed || framework.IsFrameworkUnloading) return;
        // Text entry (including Ctrl+click on a slider) can stay active without a held mouse button.
        layoutEditActive = false;
        try { manager?.Initialize(); }
        catch (Exception ex) { error = DiagnosticPrivacy.Error(ex); log.Error("窗口管理初始化失败，{Error}", error); manager?.Dispose(); }
        if (manager?.MouseFrame == ImGui.GetFrameCount()) WindowMouse.Inhibit();
        UpdateTutorial();
        if (!open)
        {
            FinishLayoutEdits();
            LeaveTutorial();
            return;
        }
        using var appearance = BeginUiAppearance();
        using var theme = new ToolboxUi.Theme(CurrentTransparency);
        try
        {
            ToolboxUi.Favorite = DrawFavorite;
            ToolboxUi.OpenTopic = GoToTopic;
            if (open) DrawSettings();
            if (!open) LeaveTutorial();
        }
        finally
        {
            ToolboxUi.Favorite = null;
            ToolboxUi.OpenTopic = null;
            ToolboxUi.Jump = null;
            FinishLayoutEdits();
        }
    }

    // Preview from the live layout. A page switch can skip the editor's deactivation frame.
    private void FinishLayoutEdits()
    {
        if (layoutEditDirty && (!layoutEditActive || !open)) Save();
    }

    private void DrawGroups()
    {
        ImGui.TextUnformatted($"已管理的组合：{config.Groups.Count}");
        ToolboxHelp.Inline(WindowHelpTopics.Grouping);
        if (config.Groups.Count == 0) ImGui.TextDisabled("尚未托管窗口。下方列表只显示适合管理的普通插件窗口。");
        foreach (var group in config.Groups.ToArray())
        {
            ImGui.PushID(group.Id);
            try
            {
                ImGui.Separator();
                var title = group.Title;
                ImGui.SetNextItemWidth(220);
                if (ImGui.InputText("组合名称", ref title, 80)) { group.Title = title; layoutEditDirty = true; }
                layoutEditActive |= ImGui.IsItemActive();
                ToolboxHelp.Inline(WindowHelpTopics.GroupName);
                ImGui.TextUnformatted($"{group.Members.Count} 个窗口 · {(group.Collapsed ? "已折叠" : "已展开")}");
                var corner = config.HideToCorner && group.WindowMode != GroupWindowMode.Normal;
                if (ImGui.SmallButton(group.Collapsed ? "展开" : corner ? "隐藏" : "折叠")) group.PendingCollapse = !group.Collapsed;
                ToolboxHelp.Inline(WindowHelpTopics.FoldGroup);
                var actionPadding = 2 * ImGui.GetStyle().FramePadding.X + ToolboxHelp.InlineWidth;
                ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize("收回可见屏幕").X + actionPadding);
                if (ImGui.SmallButton("收回可见屏幕")) group.PendingRecover = true;
                ToolboxHelp.Inline(WindowHelpTopics.RecoverGroup);
                ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize("还原并移除组合").X + actionPadding);
                if (ImGui.SmallButton("还原并移除组合")) manager!.Release(group);
                ToolboxHelp.Inline(WindowHelpTopics.ReleaseGroups);
                if (!corner)
                {
                    if (ImGui.SmallButton("最小化")) manager!.Minimize(group);
                    ImGui.SameLine();
                }
                if (ImGui.SmallButton("最大化")) manager!.SetWindowMode(group, GroupWindowMode.Maximized);
                ImGui.SameLine();
                if (ImGui.SmallButton("无边框全屏")) manager!.SetWindowMode(group, GroupWindowMode.Fullscreen);
                ImGui.SameLine();
                if (ImGui.SmallButton("还原尺寸")) manager!.SetWindowMode(group, GroupWindowMode.Normal);
                ToolboxHelp.Inline(WindowHelpTopics.GroupControls);
                if (ToolboxUi.Jump?.Topic is { } topic && (topic == WindowHelpTopics.Favorites ||
                    topic == WindowHelpTopics.MemberOwner || topic == WindowHelpTopics.RemoveMember))
                    ImGui.SetNextItemOpen(true, ImGuiCond.Always);
                if (ImGui.TreeNode("组合中的窗口"))
                {
                    try { DrawMembers(group); }
                    finally { ImGui.TreePop(); }
                }
            }
            finally { ImGui.PopID(); }
        }
        if (config.Groups.Count > 0)
        {
            ImGui.Separator();
            if (ImGui.Button("还原全部组合")) manager!.RestoreAll();
            ToolboxHelp.Inline(WindowHelpTopics.ReleaseGroups);
            ImGui.TextWrapped("要移出单个窗口，请在「组合中的窗口」点「移出组合」。点击组合的关闭按钮会解除整个组合。");
        }
    }

    private void DrawMembers(ManagedGroup group)
    {
        ImGui.TextWrapped("「常用」窗口即使手动关闭，下次启动游戏也会尝试打开。其他窗口按上次开关状态恢复。");
        if (!ImGui.BeginTable("##members", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
        ManagedMember? pendingRemove = null;
        try
        {
            // 每列共用表头的说明，给每行的窗口名和归属下拉框保留空间。
            var helpWidth = ToolboxHelp.InlineWidth;
            var removeWidth = ImGui.CalcTextSize("移出组合").X + 2 * ImGui.GetStyle().FramePadding.X;
            ImGui.TableSetupColumn("常用", ImGuiTableColumnFlags.WidthFixed, Math.Max(ImGui.CalcTextSize("常用").X + helpWidth, ImGui.GetFrameHeight()));
            ImGui.TableSetupColumn("窗口", ImGuiTableColumnFlags.WidthStretch, 0.55f);
            ImGui.TableSetupColumn("归属", ImGuiTableColumnFlags.WidthStretch, 0.45f);
            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, Math.Max(ImGui.CalcTextSize("操作").X + helpWidth, removeWidth));
            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted("常用");
            ToolboxHelp.Inline(WindowHelpTopics.Favorites);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted("窗口");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted("归属");
            ToolboxHelp.Inline(WindowHelpTopics.MemberOwner);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted("操作");
            ToolboxHelp.Inline(WindowHelpTopics.RemoveMember);
            for (var i = 0; i < group.Members.Count; i++)
            {
                var member = group.Members[i];
                ImGui.TableNextRow();
                ImGui.PushID(i);
                try
                {
                    ImGui.TableNextColumn();
                    var favorite = member.Favorite;
                    if (ImGui.Checkbox("##favorite", ref favorite))
                    {
                        member.Favorite = favorite;
                        if (!favorite) member.FavoritePending = false;
                        Save();
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("下次启动游戏时自动打开，本次开关状态保持不变。");
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted($"{i + 1}. {MemberTitle(member)}");
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(member.LiveName);
                    }
                    ImGui.TableNextColumn();
                    DrawOwnerPicker(member);
                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton("移出组合")) pendingRemove = member;
                }
                finally { ImGui.PopID(); }
            }
        }
        finally { ImGui.EndTable(); }
        if (pendingRemove != null) manager!.RemoveMember(group, pendingRemove);
        ImGui.TextWrapped("无法恢复时，可在「归属」手动指定插件。插件需要提供对应的主界面或设置入口，部分子窗口仍需手动打开。");
    }

    private void DrawOwnerPicker(ManagedMember member)
    {
        var preview = string.IsNullOrEmpty(member.LiveOwner) ? "自动识别" : OwnerLabel(member.LiveOwner);
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##owner", preview)) return;
        try
        {
            if (ImGui.Selectable("自动识别", string.IsNullOrEmpty(member.OwnerInternalName)))
            {
                member.OwnerInternalName = string.Empty;
                Save();
            }
            foreach (var plugin in pi.InstalledPlugins)
            {
                if (plugin == null) continue;
                var selected = string.Equals(member.OwnerInternalName, plugin.InternalName, StringComparison.OrdinalIgnoreCase);
                if (!ImGui.Selectable($"{plugin.Name}（{plugin.InternalName}）##{plugin.InternalName}", selected)) continue;
                member.OwnerInternalName = plugin.InternalName;
                Save();
            }
        }
        finally { ImGui.EndCombo(); }
    }

    private void DrawCandidates()
    {
        ImGui.Separator();
        ImGui.InputText("筛选窗口", ref filter, 120);
        ToolboxHelp.Inline(WindowHelpTopics.CandidateControls);
        var candidates = manager!.Candidates().Where(x => x.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        ImGui.TextUnformatted($"可托管窗口：{candidates.Count}");
        ToolboxHelp.Inline(WindowHelpTopics.AddToGroup);
        ToolboxHelp.SameLineIfFits(ImGui.GetFontSize() * 11);
        if (ImGui.SmallButton("查找未列出的窗口"))
        {
            Remember();
            windowTab = 4;
            ResetWindowInspection();
        }
        ImGui.BeginChild("AvailableWindows", new Vector2(0, Math.Max(ImGui.GetFrameHeightWithSpacing() * 5,
            ImGui.GetContentRegionAvail().Y)), true);
        try
        {
            foreach (var candidate in candidates)
            {
                ImGui.PushID((int)candidate.Id);
                ImGui.PushTextWrapPos(0);
                try { ImGui.TextUnformatted(candidate.Title); }
                finally { ImGui.PopTextWrapPos(); }
                if (candidate.Tabs > 1) { ImGui.SameLine(); ImGui.TextDisabled($"同组 {candidate.Tabs} 个选项卡"); }
                if (ImGui.SmallButton("托管此窗口／选项卡组")) manager.Import(candidate.Id);
                if (config.Groups.Count > 0)
                {
                    var comboWidth = ImGui.GetFontSize() * 9;
                    ToolboxHelp.SameLineIfFits(comboWidth + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize("加入已有组合").X);
                    ImGui.SetNextItemWidth(comboWidth);
                    if (ImGui.BeginCombo("加入已有组合", "选择组合……"))
                    {
                        foreach (var group in config.Groups)
                            if (ImGui.Selectable($"{group.Title}##{group.Id}")) manager.Import(candidate.Id, group);
                        ImGui.EndCombo();
                    }
                }
                ImGui.Separator(); ImGui.PopID();
            }
            if (candidates.Count == 0) ImGui.TextWrapped("请先打开目标插件的设置或功能窗口。置顶提示条、弹出菜单、钉住窗口、分割布局和专用窗口不会列入。");
        }
        finally { ImGui.EndChild(); }
    }

    private void DrawBehaviorColumn()
    {
        DrawMousePreference(false);
        if (preferences != null)
        {
            ImGui.Separator();
            var enabled = preferences.Current.OptimizeDutyFinder;
            if (ToolboxUi.Toggle("任务界面优化", ref enabled))
                StoreAppearance(c => c.OptimizeDutyFinder = enabled);
            ToolboxHelp.Inline(WindowHelpTopics.DutyFinder);
            ImGui.TextWrapped("任务搜索器黄条常驻设置图标，灰色为关闭。点击任务名称直接报名该项。需要多选时请关闭此项。");
            ImGui.Separator();
        }
        var changed = false;
        var shift = config.ShiftToDock;
        if (ToolboxUi.Toggle("按住指定键才触发停靠", ref shift)) { config.ShiftToDock = shift; changed = true; }
        ToolboxHelp.Inline(WindowHelpTopics.ShiftDock);
        if (shift) ImGui.TextWrapped($"停靠键　{preferences?.Current.DockKey.Label ?? "Shift"}　可在「快捷键与热键栏」修改。");
        var optimize = config.MultiMonitorPerformance;
        if (ToolboxUi.Toggle("多屏性能优化模式", ref optimize)) { config.MultiMonitorPerformance = optimize; changed = true; }
        ToolboxHelp.Inline(WindowHelpTopics.MultiMonitorPerformance);
        if (optimize)
            ImGui.TextWrapped("游戏内的普通窗口优先合并，拖出游戏后可独立显示。关闭优化后恢复原来的独立窗口偏好。");
        else
        {
            var separate = config.SeparateViewports;
            if (ToolboxUi.Toggle("强制普通窗口独立显示", ref separate)) { config.SeparateViewports = separate; changed = true; }
            ToolboxHelp.Inline(WindowHelpTopics.SeparateViewports);
        }
        ImGui.Separator();
        var edges = config.ResizeFromEdges;
        if (ToolboxUi.Toggle("允许从窗口四边调整大小", ref edges)) { config.ResizeFromEdges = edges; changed = true; }
        ToolboxHelp.Inline(WindowHelpTopics.ResizeEdges);
        var refresh = config.RefreshMonitors;
        if (ToolboxUi.Toggle("自动同步显示器排列与工作区", ref refresh)) { config.RefreshMonitors = refresh; changed = true; }
        ToolboxHelp.Inline(WindowHelpTopics.MonitorSync);
        var absorb = config.AbsorbMemberResize;
        if (ToolboxUi.Toggle("拖动成员窗口右下角时同步调整组合大小", ref absorb)) { config.AbsorbMemberResize = absorb; changed = true; }
        ToolboxHelp.Inline(WindowHelpTopics.ResizeGroup);
        var confirmClose = config.ConfirmGroupClose;
        if (ToolboxUi.Toggle("关闭组合前确认", ref confirmClose)) { config.ConfirmGroupClose = confirmClose; changed = true; }
        ToolboxHelp.Inline(WindowHelpTopics.ConfirmGroupClose);
        var hideToCorner = config.HideToCorner;
        if (ToolboxUi.Toggle("最大化或全屏时隐藏到屏幕角落", ref hideToCorner))
        {
            config.HideToCorner = hideToCorner;
            changed = true;
        }
        ToolboxHelp.Inline(WindowHelpTopics.HideToCorner);
        if (hideToCorner)
        {
            static string CornerName(ExpandButtonCorner corner) => corner switch
            {
                ExpandButtonCorner.TopLeft => "左上",
                ExpandButtonCorner.BottomLeft => "左下",
                ExpandButtonCorner.BottomRight => "右下",
                _ => "右上",
            };
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 7);
            if (ImGui.BeginCombo("展开按钮位置", CornerName(config.ExpandCorner)))
            {
                foreach (var corner in Enum.GetValues<ExpandButtonCorner>())
                {
                    if (!ImGui.Selectable(CornerName(corner), corner == config.ExpandCorner)) continue;
                    config.ExpandCorner = corner;
                    changed = true;
                }
                ImGui.EndCombo();
            }
            ToolboxHelp.Inline(WindowHelpTopics.ExpandCorner);
        }
        var hoverOnly = config.CornerButtonHoverOnly;
        ImGui.BeginDisabled(!hideToCorner);
        if (ToolboxUi.Toggle("仅在鼠标悬停时显示三角形", ref hoverOnly))
        {
            config.CornerButtonHoverOnly = hoverOnly;
            changed = true;
        }
        ImGui.EndDisabled();
        ToolboxHelp.Inline(WindowHelpTopics.CornerButtonHoverOnly);
        if (hideToCorner)
        {
            DrawCornerAppearance();
            ImGui.TextWrapped("点击角落的三角形收起组合，再点原处展开。关闭组合请点标题栏右侧的「关闭组合」。无边框全屏时按钮在页签行右侧。");
        }
        var snap = config.SnapOnRelease;
        if (ToolboxUi.Toggle("组合拖动结束后贴近屏幕边缘", ref snap)) { config.SnapOnRelease = snap; changed = true; }
        ToolboxHelp.Inline(WindowHelpTopics.SnapEdges);
        if (snap)
        {
            DrawSnapDistance();
            ToolboxHelp.Inline(WindowHelpTopics.SnapRange);
        }
        if (changed) Save();
    }

    private void DrawSnapDistance()
    {
        var distance = config.SnapDistance;
        if (ImGui.SliderFloat("贴边范围", ref distance, 0, 40, "%.0f 像素", ImGuiSliderFlags.AlwaysClamp) &&
            float.IsFinite(distance))
        {
            config.SnapDistance = distance;
            layoutEditDirty = true;
        }
        layoutEditActive |= ImGui.IsItemActive();
    }

    private void DrawCornerAppearance()
    {
        var color = ImGui.ColorConvertU32ToFloat4(config.CornerButtonColor);
        var rgb = new Vector3(color.X, color.Y, color.Z);
        if (ImGui.ColorEdit3("三角形颜色", ref rgb, ImGuiColorEditFlags.NoInputs))
        {
            config.CornerButtonColor = ImGui.ColorConvertFloat4ToU32(new(rgb, 1));
            layoutEditDirty = true;
        }
        layoutEditActive |= ImGui.IsItemActive();
        var transparency = config.CornerButtonTransparency;
        ImGui.TextUnformatted("三角形透明度");
        ToolboxHelp.SameLineIfFits(ImGui.GetFontSize() * 8);
        ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X, ImGui.GetFontSize() * 15));
        if (ImGui.SliderInt("##cornerTransparency", ref transparency, 0, 100, "%d%%", ImGuiSliderFlags.AlwaysClamp))
        {
            config.CornerButtonTransparency = transparency;
            layoutEditDirty = true;
        }
        layoutEditActive |= ImGui.IsItemActive();
        ImGui.TextWrapped("0% 为实色，100% 时移入角落才会显示。");
        if (ImGui.Button("恢复三角形默认外观"))
        {
            config.CornerButtonColor = Configuration.DefaultCornerButtonColor;
            config.CornerButtonTransparency = Configuration.DefaultCornerButtonTransparency;
            layoutEditDirty = true;
        }
        ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize("预览").X + ImGui.GetStyle().ItemSpacing.X + 40);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("预览");
        ImGui.SameLine();
        DockManager.DrawCornerPreview(config);
    }

    private static void DrawPerformanceStats(DockManager dockManager)
    {
        ImGui.TextUnformatted("实时窗口与帧耗时");
        ToolboxHelp.Inline(WindowHelpTopics.LiveStats);
        var timing = dockManager.LatestTiming;
        ImGui.TextWrapped($"独立窗口 {dockManager.IndependentWindowCount} 个，其中游戏区域内 {dockManager.IndependentInsideGame} 个，合计 {dockManager.IndependentPixels:N0} 像素");
        ImGui.TextWrapped(timing.Count == 0 ? "正在采集帧耗时，约 1 秒后显示。" : timing.Summary);
    }

    private void DrawWindowDiagnostics()
    {
        if (manager is not { } dockManager) return;
        DrawPerformanceStats(dockManager);
        var changed = false;
        var guard = config.GuardResizeFeedback;
        if (ToolboxUi.Toggle("防止拖动缩放时旧平台尺寸回写", ref guard)) { config.GuardResizeFeedback = guard; changed = true; }
        ToolboxHelp.Inline(WindowHelpTopics.ResizeFeedback);
        var frameStats = config.LogFrameStats;
        if (ToolboxUi.Toggle("记录窗口管理帧统计", ref frameStats)) { config.LogFrameStats = frameStats; changed = true; }
        ToolboxHelp.Inline(WindowHelpTopics.FrameStats);
        if (changed) Save();

        ImGui.TextUnformatted($"检测到 {dockManager.MonitorCount} 个显示器，已应用 {dockManager.MonitorRefreshes} 次布局变化。");
        if (ImGui.Button("重新检查显示器布局")) dockManager.RefreshMonitors();
        ToolboxHelp.Inline(WindowHelpTopics.MonitorRefresh);
        ImGui.TextUnformatted($"本次已过滤 {dockManager.SuppressedResizeRequests} 次缩放反馈请求。");
        if (ImGui.Button("记录 15 秒缩放诊断")) dockManager.StartResizeTrace();
        ToolboxHelp.Inline(WindowHelpTopics.ResizeTrace);
        ImGui.TextWrapped(dockManager.ResizeTraceStatus);
    }

    private string MemberTitle(ManagedMember member) => manager?.MemberTitle(member) ?? DockManager.DefaultTitle(member);

    /// <summary>把记录下来的插件 InternalName 显示成人能看懂的插件名。</summary>
    private string OwnerLabel(string internalName)
    {
        foreach (var plugin in pi.InstalledPlugins)
            if (plugin != null && string.Equals(plugin.InternalName, internalName, StringComparison.OrdinalIgnoreCase))
                return plugin.Name;
        return internalName + "（当前未安装）";
    }

    /// <summary>
    /// 选项卡排序设置：列表从上到下，对应组合里选项卡从左到右。
    /// 按住某一行上下拖动可以一次拖到任意位置：拖动中只画落点框，松手才移动。
    /// 上移/下移按钮保留，用于精细调整。
    /// </summary>
    private void DrawOrderColumn()
    {
        ImGui.TextUnformatted("选项卡顺序");
        ToolboxHelp.Inline(WindowHelpTopics.Ordering);
        ImGui.TextDisabled("列表从上到下对应选项卡从左到右。按住条目上下拖动即可换位。");
        if (config.Groups.Count == 0)
        {
            ImGui.TextWrapped("还没有托管的窗口组合。先在「窗口与组合」里托管窗口。");
            return;
        }
        var style = ImGui.GetStyle();
        var buttonWidth = Math.Max(48f, ImGui.CalcTextSize("上移").X + style.FramePadding.X * 2 + 4f);
        foreach (var group in config.Groups.ToArray())
        {
            ImGui.PushID(group.Id);
            try
            {
                ImGui.Separator();
                ImGui.TextUnformatted(group.Title);
                var members = group.Members;
                if (members.Count == 0) { ImGui.TextDisabled("（空）"); continue; }

                // 切换组合时清掉上一组的拖动状态，避免序号套到新列表上。
                if (orderDragGroupId != group.Id) { orderDrag.Reset(); orderDragGroupId = group.Id; }

                var rowWidth = Math.Max(160f, ImGui.GetContentRegionAvail().X - buttonWidth * 2 - style.ItemSpacing.X * 2 - 4f);
                var rowRects = new List<TabRect>(members.Count);
                for (var i = 0; i < members.Count; i++)
                {
                    var member = members[i];
                    ImGui.PushID(i);
                    try
                    {
                        ImGui.Selectable($"{i + 1}. {MemberTitle(member)}", false, ImGuiSelectableFlags.None, new Vector2(rowWidth, 0));
                        var rectMin = ImGui.GetItemRectMin();
                        var rectMax = ImGui.GetItemRectMax();
                        rowRects.Add(new TabRect(rectMin.X, rectMin.Y, rectMax.X, rectMax.Y));
                        ImGui.SameLine();
                        if (i > 0 && ImGui.SmallButton("上移"))
                        {
                            (members[i - 1], members[i]) = (members[i], members[i - 1]);
                            group.ManualOrder = true;
                            Save();
                        }
                        if (i == 0) ImGui.TextDisabled("    ");
                        ImGui.SameLine();
                        if (i < members.Count - 1 && ImGui.SmallButton("下移"))
                        {
                            (members[i], members[i + 1]) = (members[i + 1], members[i]);
                            group.ManualOrder = true;
                            Save();
                        }
                    }
                    finally { ImGui.PopID(); }
                }

                // 拖动排序：按住时只记录落点，松手才移动一次，所以可以一次拖过任意多行。
                if (rowRects.Count > 0)
                {
                    var mouse = ImGui.GetIO().MousePos;
                    if (!orderDrag.Active)
                    {
                        if (ImGui.IsWindowHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                        {
                            var hit = ListDragController.HitTest(mouse.X, mouse.Y, rowRects);
                            if (hit >= 0) orderDrag.Begin(hit);
                        }
                    }
                    else if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    {
                        orderDrag.Track(mouse.X, mouse.Y, rowRects);
                    }
                    else
                    {
                        var (from, to) = orderDrag.End();
                        if (from >= 0 && to >= 0 && from < members.Count && to < members.Count)
                        {
                            ListDragController.MoveItem(members, from, to);
                            group.ManualOrder = true;
                            Save();
                            log.Information("选项卡顺序拖动：{From} → {To}，已保存：{Group}", from, to, DiagnosticIds.LabelFor(group));
                        }
                    }

                    // 落点提示：框出松手后会落到的位置。
                    if (orderDrag.Active && orderDrag.TargetIndex >= 0 && orderDrag.TargetIndex < rowRects.Count)
                    {
                        var target = rowRects[orderDrag.TargetIndex];
                        ImGui.GetWindowDrawList().AddRect(new Vector2(target.MinX, target.MinY), new Vector2(target.MaxX, target.MaxY), GhostUi.Gold, 0f, ImDrawFlags.None, 2f);
                    }
                }
            }
            finally { ImGui.PopID(); }
        }
        ImGui.Separator();
        ImGui.TextWrapped("可在组合顶部左右拖动标签。如果拖动没有生效，请使用这里的「上移」和「下移」。");
    }

    public void Dispose()
    {
        if (disposed) return;
        if (layoutEditDirty) Save();
        disposed = true;
        overlap?.Dispose();
        menuRoute?.Dispose();
        if (windowCommandRegistered) commands.RemoveHandler("/windowfix");
        pi.UiBuilder.Draw -= Draw;
        pi.UiBuilder.OpenMainUi -= Show;
        pi.UiBuilder.OpenConfigUi -= Show;
        pi.UiBuilder.HideUi -= HideGroups;
        pi.UiBuilder.ShowUi -= ShowGroups;
        framework.Update -= OnFrameworkUpdate;
        pi.ActivePluginsChanged -= OnWindowOwnerChanged;
        launcherIcons?.Dispose();
        installerIcons.Dispose();
        manager?.Dispose();
    }
}
