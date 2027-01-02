using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

internal sealed partial class DredgenWindow(ToolboxPreferences preferences, PvpCombatModule combat,
    WrathPvpMonkFix? monk, IPluginLog log, Func<string?>? bossStatus = null, ITextureProvider? textures = null)
{
    private const string Title = "DREDGEN  /  THE WOLVES' DEN###Dredgen.Settings";
    // Keep the original ImGui ID so the quick panel retains its size and position.
    private const string QuickTitle = "PvP 战斗小窗###LocalToolkit.Pvp.Quick";
    private static readonly string Version = typeof(DredgenWindow).Assembly.GetName().Version?.ToString() ?? "";
    private static readonly string BuildLabel = "v" + Version;

    private static readonly HelpTopic[] Topics = ToolboxHelp.Sections.SelectMany(s => s.Topics).ToArray();
    private enum View { Battle, Favorites, Manual }
    private const string GuideTitle = "新手教程";
    private int manualPage;
    internal StarterGuide? Guide { get; init; }
    private readonly PvpWorldMap worldMap = new()
    {
        ReportCrystalArea = (zone, action) => log?.Information("[水晶大地图] 区域 {Zone}，{Action}。", zone, action),
    };

    internal void ToggleCrystalArea()
    {
        if (combat.CanToggleCrystalArea()) worldMap.ToggleCrystalArea(combat.PvPMapZone, "命令");
    }

    internal PvpCrystalWheel? CrystalWheel { set => worldMap.Wheel = value; }
    internal bool TacticalMode => worldMap.TacticalVisible && !combat.OriginalMapsRequested && combat.PvPMapZone != 0;

    private bool open, focus, focusQuick, focusSearch, showAppearance;
    private View view;
    private HelpTopic? destination;
    private string search = "";
    private string? lastQuery, saveError;
    private HashSet<string>? lastFavorites;
    private HelpTopic[] results = [];
    private long nextTacticalDraw, nextIconLoad;
    private long nextNativeDraw;
    private UiColorEditor? colorEditor;
    private int? transparencyPreview;
    private int previewFrame;

    internal void Open()
    {
        open = focus = true;
    }

    internal void OpenGuide() => OpenManual(1);

    private void OpenManual(int page)
    {
        Navigate(View.Manual);
        manualPage = page;
        if (page == 1) Guide?.Restart();
        scrollToStart = true;
        Open();
    }

    internal void ToggleQuick() => focusQuick = combat.QuickOpen = !combat.QuickOpen;

    internal void OpenTopic(string key)
    {
        var command = key.Trim().ToLowerInvariant();
        if (command is "guide" or GuideTitle)
        {
            OpenGuide();
            return;
        }
        if (command == "search" || command.StartsWith("search ", StringComparison.Ordinal))
        {
            Navigate(View.Battle);
            search = key.Trim()[6..].Trim();
            focusSearch = true;
            Open();
            return;
        }
        if (command == "export")
        {
            SelectPage(MaintenancePanel.PvpPage.Stats);
            scrollToStart = true;
            Open();
            return;
        }
        if (command is "appearance" or "theme" or "主题")
        {
            Visit(ToolboxHelp.Appearance);
            Open();
            return;
        }
        if (command == "mouse")
        {
            if (preferences.Current.MouseClickThrough) Save(c => c.MouseClickThrough = false);
            Open();
            return;
        }
        if (command is "help" or "manual" or "使用说明" or "功能介绍" or "更新历史" or "致谢" or "插件推荐")
        {
            OpenManual(command switch { "更新历史" => 2, "致谢" => 3, "插件推荐" => 4, _ => 0 });
            return;
        }
        var topic = command switch
        {
            "rotation" => ToolboxHelp.PvpRotation,
            "hotbar" => InputSettingsPage.Hotbar,
            "keys" => InputSettingsPage.Keys,
            "radar" => ToolboxHelp.PvpRadar,
            "sound" => ToolboxHelp.PvpRadarSound,
            "pvptarget" => ToolboxHelp.PvpPreferSelected,
            "stats" => ToolboxHelp.PvpStats,
            "memory" => MemoryHelpTopics.Diagnostics,
            "map" => ToolboxHelp.PvpMap,
            "mapbutton" => ToolboxHelp.PvpMapControls,
            "dash" => ToolboxHelp.PvpDashConditions,
            "boss" => ToolboxHelp.BossPvpTarget,
            _ => Topics.FirstOrDefault(x => string.Equals(x.Title, key, StringComparison.OrdinalIgnoreCase)),
        };
        if (topic != null) Visit(topic);
        else Navigate(View.Battle);
        Open();
    }

    private void Visit(HelpTopic topic)
    {
        if (topic == ToolboxHelp.FavoritesGuide) Navigate(View.Favorites);
        else if (topic == ToolboxHelp.SearchGuide) { Navigate(View.Battle); focusSearch = true; }
        else if (topic == ToolboxHelp.Appearance || topic == ToolboxHelp.MouseClickThrough)
        {
            Navigate(View.Battle);
            showAppearance = true;
        }
        else if (topic == ToolboxHelp.QuickPanel) { Navigate(View.Battle); focusQuick = combat.QuickOpen = true; }
        else Navigate(View.Battle, topic);
    }

    private bool alternateSearch;
    private void Navigate(View next, HelpTopic? topic = null)
    {
        // Discard the editing buffer of the previous search when navigating
        // by keyboard. ImGui may still own it on the next frame.
        alternateSearch = !alternateSearch;
        focusSearch = false;
        view = next;
        if (next == View.Manual) manualPage = 0;
        resetSearchScroll = false;
        returnQuery = null;
        search = "";
        destination = topic;
        if (topic != null) MaintenancePanel.SelectPvpTopic(topic);
    }

    internal void Draw()
    {
        if (Guide?.TryAutoOpen() == true) OpenGuide();
        combat.CaptureElixirTyping(ImGui.GetIO().WantTextInput);
        combat.DrawRadarFilePicker();
        var cfg = preferences.Current;
        if (cfg.WantsTacticalMinimap && cfg.PvpMap.CrystalIndependent)
            combat.SampleCrystalAnchor();
        var native = (cfg.PvpMap.ReplaceMap || cfg.WantsTacticalMinimap) && combat.PvPMapZone != 0;
        worldMap.CrystalAreaZone(native && cfg.WantsTacticalMinimap && !combat.OriginalMapsRequested
            ? combat.PvPMapZone : 0);
        var replacing = false;
        if (native && Environment.TickCount64 >= nextNativeDraw)
        {
            try { replacing = worldMap.DrawNative(combat, cfg); }
            catch (Exception ex)
            {
                worldMap.ResetNativeVisibility();
                nextNativeDraw = Environment.TickCount64 + 10000;
                log?.Warning("战术地图暂时回退到原版。{Error}", DiagnosticPrivacy.Error(ex));
            }
        }
        else worldMap.ResetNativeVisibility();
        // DrawNative normally handles the original-map override. Respect it
        // during renderer recovery too, when the fallback HUD would otherwise appear.
        if (native && !replacing && (combat.OriginalMapsRequested || ShortcutKeys.Held(cfg.OriginalMapKey)))
            replacing = true;
        worldMap.FinishCrystalWheel();
        // Native rendering usually supplied this frame's sample. Continue tracking
        // the zoom when the player switches back to the original map.
        combat.SampleDistanceLens(cfg, open);
        var hud = !replacing && cfg.PvpTacticalHud && (combat.RotationEnabled || MaintenancePanel.RadarPreviewRequested)
            && Environment.TickCount64 >= nextTacticalDraw;
        if (!open && !combat.QuickOpen && !hud) return;
        if (transparencyPreview != null && ImGui.GetFrameCount() - previewFrame > 1) transparencyPreview = null;
        using var appearance = new UiPaint.Scope(cfg.UiColors, cfg.InterfaceTheme, colorEditor);
        using var colors = new DredgenTheme.Scope(cfg.InterfaceTheme);
        using var theme = new ToolboxUi.Theme(Transparency);
        if (hud)
        {
            try { MaintenancePanel.DrawTacticalHud(combat, textures); }
            catch (Exception ex)
            {
                nextTacticalDraw = Environment.TickCount64 + 10000;
                log?.Warning("PvP 战术浮层稍后重试，{Error}", DiagnosticPrivacy.Error(ex));
            }
        }
        if (!open && !combat.QuickOpen) return;
        try
        {
            ToolboxUi.Favorite = DrawFavorite;
            MaintenancePanel.BossStatus = bossStatus;
            if (open) DrawSettings();
            if (!open && view == View.Manual && manualPage == 1) Navigate(View.Battle);
            if (combat.QuickOpen) DrawQuick();
        }
        finally
        {
            ToolboxUi.Favorite = null;
            ToolboxUi.Jump = null;
            MaintenancePanel.BossStatus = null;
        }
    }

    private readonly LocalToolkit.Styling.RecommendedPreset<Configuration> recommended = new(
        new("界面透明度", c => c.UiTransparency, (c, v) => c.UiTransparency = v, 5, "%"),
        new("快速检查", c => c.PvpFastCadence ? 1 : 0, (c, v) => c.PvpFastCadence = v != 0, 1),
        new("预测命中时间", c => c.PvpImpactPrediction ? 1 : 0, (c, v) => c.PvpImpactPrediction = v != 0, 1),
        new("手选优先", c => c.PvpPreferSelected ? 1 : 0, (c, v) => c.PvpPreferSelected = v != 0, 1),
        new("优先攻击喝药者", c => c.PvpPrioritizeElixir ? 1 : 0, (c, v) => c.PvpPrioritizeElixir = v != 0, 1),
        new("追击喝药者", c => c.PvpPursueElixir ? 1 : 0, (c, v) => c.PvpPursueElixir = v != 0, 1),
        new("跟随集火", c => c.PvpFocusFire ? 1 : 0, (c, v) => c.PvpFocusFire = v != 0, 1),
        new("收刀时也自动循环", c => c.PvpWhileSheathed ? 1 : 0, (c, v) => c.PvpWhileSheathed = v != 0, 1),
        new("斩杀判断", c => c.PvpExecute ? 1 : 0, (c, v) => c.PvpExecute = v != 0, 1),
        new("智能集火", c => c.PvpSmartFocus ? 1 : 0, (c, v) => c.PvpSmartFocus = v != 0, 1),
        new("爆发时机", c => c.PvpSmartBurst ? 1 : 0, (c, v) => c.PvpSmartBurst = v != 0, 1),
        new("极限技时机", c => c.PvpSmartLimit ? 1 : 0, (c, v) => c.PvpSmartLimit = v != 0, 1),
        new("血量骤降时提前防御", c => c.PvpBurstGuard ? 1 : 0, (c, v) => c.PvpBurstGuard = v != 0, 1),
        new("预测防御", c => c.PvpPredictGuard ? 1 : 0, (c, v) => c.PvpPredictGuard = v != 0, 1),
        new("机工士全部攻击", c => c.PvpMachinistAllAttacks ? 1 : 0, (c, v) => c.PvpMachinistAllAttacks = v != 0, 1),
        new("智能斩杀", c => c.PvpSmartFinisher ? 1 : 0, (c, v) => c.PvpSmartFinisher = v != 0, 1),
        new("地天保护", c => c.PvpChitenProtection ? 1 : 0, (c, v) => c.PvpChitenProtection = v != 0, 1),
        new("保持目标点", c => c.PvpHoldObjective ? 1 : 0, (c, v) => c.PvpHoldObjective = v != 0, 1),
        new("攻击中立资源", c => c.PvpNeutralResources ? 1 : 0, (c, v) => c.PvpNeutralResources = v != 0, 1),
        new("自动全技能", c => c.PvpAllSkills ? 1 : 0, (c, v) => c.PvpAllSkills = v != 0, 1),
        new("自动能力技", c => c.PvpAutoAbilities ? 1 : 0, (c, v) => c.PvpAutoAbilities = v != 0, 1),
        new("循环中自动位移", c => c.PvpAutoDash ? 1 : 0, (c, v) => c.PvpAutoDash = v != 0, 1),
        new("智能位移", c => c.PvpSmartDash ? 1 : 0, (c, v) => c.PvpSmartDash = v != 0, 1),
        new("自动冲刺", c => c.PvpAutoSprint ? 1 : 0, (c, v) => c.PvpAutoSprint = v != 0, 1),
        new("自动防御", c => c.PvpAutoGuard ? 1 : 0, (c, v) => c.PvpAutoGuard = v != 0, 1),
        new("自动净化", c => c.PvpAutoPurify ? 1 : 0, (c, v) => c.PvpAutoPurify = v != 0, 1),
        new("自动自愈", c => c.PvpAutoRecuperate ? 1 : 0, (c, v) => c.PvpAutoRecuperate = v != 0, 1),
        new("自动使用圣灵药", c => c.PvpAutoElixir ? 1 : 0, (c, v) => c.PvpAutoElixir = v != 0, 1),
        new("骑乘保护", c => c.PvpMountProtection ? 1 : 0, (c, v) => c.PvpMountProtection = v != 0, 1));

    private void DrawAppearance()
    {
        if (!ImGui.BeginPopup("##appearance")) return;
        try
        {
            recommended.Draw(preferences.Current, change =>
            {
                Save(change);
                return saveError == null;
            }, "包含收刀输出、自动位移和追击。保留自动极限技总开关、启动开关、按键、地图位置及音效。");
            DrawThemePicker();
            var cfg = preferences.Current;
            (colorEditor ??= new()).Draw(cfg.UiColors, cfg.InterfaceTheme, colors => Save(c => c.UiColors = colors));
            ImGui.Spacing();
            ToolboxUi.Section("界面透明度");
            var percent = Transparency;
            var commit = PvpNumber.Int("##transparency", ref percent, 5, 85, "%d%%", 12 * ImGui.GetFontSize(), out var active);
            if (active)
            {
                transparencyPreview = percent;
                previewFrame = ImGui.GetFrameCount();
            }
            else transparencyPreview = null;
            if (commit && percent != preferences.Current.UiTransparency)
            {
                Save(c => c.UiTransparency = percent);
            }
            ToolboxHelp.Inline(ToolboxHelp.Appearance);
            ImGui.SameLine();
            if (ImGui.Button("恢复默认"))
            {
                transparencyPreview = null;
                Save(c => c.UiTransparency = Configuration.DefaultTransparency);
            }
            ImGui.PushID("resetAlpha");
            try { ToolboxHelp.Inline(ToolboxHelp.Appearance); }
            finally { ImGui.PopID(); }
            ImGui.TextDisabled("数值越大背景越透明，松开或回车保存。\n单独设过配色的区域使用自己的透明度。");
            ImGui.Separator();
            var through = preferences.Current.MouseClickThrough;
            if (ToolboxUi.Toggle("允许鼠标穿透到游戏", ref through))
            {
                Save(c => c.MouseClickThrough = through);
                if (through && preferences.Current.MouseClickThrough) ImGui.CloseCurrentPopup();
            }
            ToolboxHelp.Inline(ToolboxHelp.MouseClickThrough);
            ImGui.TextWrapped($"穿透时按住 {preferences.Current.InteractKey.Label} 操作窗口，/dredgen mouse 关闭穿透");
            if (!WindowMouse.Supported) ImGui.TextWrapped("当前卫月无法拦截下层游戏控件。");
        }
        finally { ImGui.EndPopup(); }
    }

    private void Save(Action<Configuration> change)
    {
        try { preferences.Update(change); saveError = null; }
        catch (Exception ex)
        {
            saveError = "界面偏好保存失败，原设置已保留。";
            log?.Warning("DREDGEN 界面偏好保存失败，{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    // Favorites are stored by title. Keep older profiles usable without rewriting them on load.
    private static string? PreviousTitle(HelpTopic topic) =>
        topic == ToolboxHelp.PvpNeutralResources ? "无人干扰时攻击中立资源" :
        topic == ToolboxHelp.DistanceRowHelp["自动坐骑"] ? "自动坐骑 · 敌人检查范围" :
        topic == ToolboxHelp.DashHelp(0, "突进") ? "自动位移 · 攻击" :
        topic == ToolboxHelp.DashHelp(0, "突进与追击") ? "普通带伤位移" :
        topic == ToolboxHelp.DashHelp(0, "贴身距离") ? "攻击位移 · 贴身距离" :
        topic == ToolboxHelp.DashHelp(4, "突进间隔") ? "带伤位移间隔" : null;

    private static bool IsFavorite(HashSet<string>? favorites, HelpTopic topic) =>
        favorites != null && (favorites.Contains(topic.Title) ||
            PreviousTitle(topic) is { } old && favorites.Contains(old));

    private void DrawFavorite(HelpTopic topic)
    {
        var exists = IsFavorite(preferences.Current.FavoriteTools, topic);
        if (!ImGui.SmallButton(exists ? "取消收藏" : "收藏")) return;
        Save(c =>
        {
            if (exists)
            {
                c.FavoriteTools.Remove(topic.Title);
                if (PreviousTitle(topic) is { } old) c.FavoriteTools.Remove(old);
            }
            else c.FavoriteTools.Add(topic.Title);
        });
    }

    private void DrawQuick()
    {
        var unit = ImGui.GetFontSize();
        ImGui.SetNextWindowSize(new Vector2(17.8f, 25) * unit, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(14, 10) * unit, new Vector2(float.MaxValue));
        if (focusQuick)
        {
            ImGui.SetNextWindowCollapsed(false, ImGuiCond.Always);
            ImGui.SetNextWindowFocus();
            focusQuick = false;
        }
        var show = combat.QuickOpen;
        var visible = ImGui.Begin(QuickTitle, ref show, WindowMouse.Flags(preferences.Current.MouseClickThrough));
        combat.QuickOpen = show;
        try
        {
            if (!visible) return;
            MaintenancePanel.DrawPvpQuick(combat);
            if (ImGui.Button("导出单场匿名记录", new Vector2(-1, 0))) OpenTopic("export");
            if (ImGui.Button("打开详细设置", new Vector2(-ToolboxHelp.InlineWidth - 1, 0))) { Navigate(View.Battle); Open(); }
            ToolboxHelp.Inline(ToolboxHelp.QuickPanel);
        }
        finally { WindowMouse.Finish(); ImGui.End(); }
    }
}
