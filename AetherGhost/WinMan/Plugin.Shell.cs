using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;
using static LocalToolkit.WinMan.GhostUi;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private readonly OverviewArt? art;
    private readonly OverviewActions? overviewActions;
    private readonly OverviewStatus? overviewStatus;
    private readonly NavigationManager? navigation;
    private static readonly OverviewStatus.Snapshot Waiting = new();
    private OverviewStatus.Snapshot Player => overviewStatus?.Current ?? Waiting;
    private bool ShowCharacterName => preferences?.Current.ShowCharacterName ?? true;
    private bool welcomePending, manualWelcome;
    private long welcomeStart;
    private string? appearanceError;
    private int? previewTransparency;
    private int previewFrame;
    private int CurrentTransparency => previewTransparency is { } value && ImGui.GetFrameCount() - previewFrame <= 1
        ? value : preferences?.Current.UiTransparency ?? LocalToolkit.Configuration.DefaultTransparency;

    private static readonly (ToolPage? Page, int Icon)[] Menu = BuildMenu();

    private static (ToolPage? Page, int Icon)[] BuildMenu()
    {
        // Stable page and icon IDs are also used by the search index.
        (ToolPage? Page, int Icon)[] menu =
        [
            (null, 1), (ToolPage.Tutorial, 2), (ToolPage.Combat, 3),
            (ToolPage.Support, 4), (ToolPage.Mobility, 5), (ToolPage.Windows, 6),
            (ToolPage.Input, 24), (ToolPage.Items, 7),
            (ToolPage.Plugins, 17), (ToolPage.Languages, 8), (ToolPage.HostSettings, 12),
            (ToolPage.Maintenance, 10), (ToolPage.Manual, 11),
        ];
        Array.Sort(menu, static (a, b) => PinyinOrder.Compare(MenuTitle(a.Page), MenuTitle(b.Page)));
        return menu;
    }

    internal static string MenuTitle(ToolPage? item) => item switch
    {
        null => "我的收藏",
        ToolPage.Tutorial => "新手教程",
        ToolPage.Combat => "PvE 战斗",
        ToolPage.Support => "治疗与支援",
        ToolPage.Mobility => "移动与寻路",
        ToolPage.WorldVisit => QuickWorldVisit.Title,
        ToolPage.Windows => "窗口管理",
        ToolPage.Input => InputSettingsPage.Title,
        ToolPage.Items => "道具与收纳",
        ToolPage.Languages => "插件汉化",
        ToolPage.Plugins => "插件中心",
        ToolPage.HostSettings => "卫月设置",
        ToolPage.Maintenance => "诊断与维护",
        ToolPage.Manual => "使用说明",
        _ => throw new ArgumentOutOfRangeException(nameof(item)),
    };

    // Keep the search registry alphabetical. Both navigation surfaces use the
    // same groups, retaining pinyin order inside each one and all existing IDs.
    private static readonly (ToolPage? Page, int Icon)[] RailPages = Menu.OrderBy(m => SectionIndex(m.Page)).ToArray();
    private static readonly string[] GroupTitles = ["常用", "战斗辅助", "界面与工具", "插件与系统"];
    private static int SectionIndex(ToolPage? item) => item switch
    {
        ToolPage.Combat or ToolPage.Support or ToolPage.Mobility => 1,
        ToolPage.Windows or ToolPage.Input or ToolPage.Items => 2,
        ToolPage.Plugins or ToolPage.Languages or ToolPage.HostSettings or ToolPage.Maintenance or ToolPage.Manual => 3,
        _ => 0,
    };

    private static string? GroupStart(int index)
    {
        var group = SectionIndex(RailPages[index].Page);
        return index == 0 || SectionIndex(RailPages[index - 1].Page) != group ? GroupTitles[group] : null;
    }

    private static void MenuHint(ToolPage? item)
    {
        if (PointerOverItem()) ImGui.SetTooltip($"{GroupTitles[SectionIndex(item)]} · {MenuTitle(item)}");
    }

    private static void DrawWorldIcon(Vector2 center, float f, uint color)
    {
        var draw = ImGui.GetWindowDrawList();
        var r = f * .51f;
        var pen = Math.Max(1, f * .073f);
        draw.AddCircle(center, r, color, 24, pen);
        draw.AddLine(center - new Vector2(r, 0), center + new Vector2(r, 0), color, pen);
        var top = center - new Vector2(0, r);
        var bottom = center + new Vector2(0, r);
        var side = new Vector2(r * .58f, 0);
        draw.AddBezierCubic(top, top - side, bottom - side, bottom, color, pen, 12);
        draw.AddBezierCubic(top, top + side, bottom + side, bottom, color, pen, 12);
    }

    private void SelectMenu(ToolPage? item)
    {
        if (item == null)
        {
            if (ShowingFavorites) return;
            Remember();
        }
        Navigate(item ?? page);
        favorites = !item.HasValue;
    }

    private bool DrawWelcome()
    {
        if (!welcomePending || art == null) return false;
        var now = Environment.TickCount64;
        if (welcomeStart == 0) welcomeStart = now;
        var avatar = Player;
        var elapsed = now - welcomeStart;
        // This transition occupies only our own window. Never delay the framework or other plugins.
        if ((!manualWelcome && (avatar.InCombat || avatar.IsPvp)) || elapsed >= (manualWelcome ? 6000 : 1650))
        {
            welcomePending = false;
            return false;
        }
        var screen = art.Welcome;
        if (screen == null && elapsed > 450) { welcomePending = false; return false; }
        var area = Vector2.Max(Vector2.One, ImGui.GetContentRegionAvail());
        var origin = ImGui.GetCursorScreenPos();
        if (Hit("##skipWelcome", area)) { welcomePending = false; return true; }
        var d = ImGui.GetWindowDrawList();
        if (screen == null)
        {
            Label(origin + new Vector2(area.X * .37f, area.Y * .5f), "AETHER GHOST", Ice, area.X * .63f);
            return true;
        }
        var scale = Math.Min(area.X / 1600, area.Y / 900);
        var size = new Vector2(1600, 900) * scale;
        var p = origin + (area - size) * .5f;
        d.AddImageRounded(screen.Handle, p, p + size, Vector2.Zero, Vector2.One, BannerTint, Em * .55f);
        var progress = Math.Clamp(elapsed / (manualWelcome ? 6000f : 1650f), 0f, 1f);
        var l = p + new Vector2(554, 791) * scale;
        var r = p + new Vector2(1046, 791) * scale;
        d.AddLine(l, r, Line, 2);
        d.AddLine(l, Vector2.Lerp(l, r, progress), Ice, 2);
        d.AddCircleFilled(Vector2.Lerp(l, r, progress), 4 * scale, White);
        var caption = "点击跳过";
        Label(p + new Vector2(800 * scale - ImGui.CalcTextSize(caption).X * .5f, 754 * scale),
            caption, Text, size.X * .4f);
        if (ShowCharacterName)
            Label(p + new Vector2(58, 846) * scale, "守护者   " + avatar.Name, White, size.X * .65f);
        Label(p + new Vector2(1290, 846) * scale, "v" + DisplayVersion, Muted, size.X * .19f);
        return true;
    }

    private bool IsSelected(ToolPage? item) => string.IsNullOrWhiteSpace(search) &&
        (favorites ? !item.HasValue : item == page);

    private static bool HitAt(string id, Vector2 start, Vector2 size)
    {
        ImGui.SetCursorScreenPos(start);
        return Hit(id, size);
    }

    private void DrawRail(float em)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = ImGui.GetContentRegionAvail();
        var draw = ImGui.GetWindowDrawList();
        var pad = em * .64f;
        var left = pos.X + pad;
        var right = pos.X + size.X - pad;
        var compact = size.Y < 32 * em;
        var brand = Math.Clamp(size.Y * .117f, em * 2.6f, em * 5.3f);
        var foot = (compact ? 2.55f : 4.35f) * em;
        var section = compact ? .38f * em : Math.Clamp((size.Y - 25 * em) * .09f, em * 1.24f, em * 2.14f);
        var row = Math.Min(3.42f * em, (size.Y - brand - foot - GroupTitles.Length * section - em * .6f) / RailPages.Length);
        var bottom = pos.Y + size.Y;
        var brandY = pos.Y + brand * .5f;
        var selected = UiPaint.Pack(ToolboxUi.Selected);
        var hover = Light;
        draw.AddRectFilledMultiColor(pos, pos + new Vector2(size.X, brand),
            WithOpacity(selected, .56f), WithOpacity(hover, .26f), 0, 0);
        draw.AddLine(pos + new Vector2(size.X - 1, 0), pos + size - Vector2.UnitX, Line);
        draw.AddLine(new(left, pos.Y + brand), new(right, pos.Y + brand), Line);
        if (art?.Brand is { } logo)
        {
            var scale = Math.Min((right - left) * .94f / logo.Width, brand * .84f / logo.Height);
            var half = new Vector2(logo.Width, logo.Height) * (.5f * scale);
            var center = new Vector2((left + right) * .5f, brandY);
            draw.AddImage(logo.Handle, center - half, center + half, LogoTint);
        }
        else Label(new(left + .68f * em, brandY), "AETHER GHOST", White, right - left);

        var y = pos.Y + brand + .13f * em;
        for (var i = 0; i < RailPages.Length; ++i)
        {
            if (GroupStart(i) is { } group)
            {
                var baseY = y + section * .54f;
                if (!compact)
                {
                    var label = left + .65f * em;
                    Label(new(label, baseY), group, Muted, right - label);
                    var rule = label + ImGui.CalcTextSize(group).X + .68f * em;
                    draw.AddLine(new(rule, baseY), new(right - .56f * em, baseY), Line);
                }
                else if (i > 0)
                    draw.AddLine(new(left + .55f * em, baseY), new(right - .55f * em, baseY), Line);
                y += section;
            }
            var (item, icon) = RailPages[i];
            var start = new Vector2(left, y);
            var end = new Vector2(right, y + row * .91f);
            if (HitAt("##nav" + icon, start, end - start)) SelectMenu(item);
            MenuHint(item);
            var active = IsSelected(item);
            var hovered = ImGui.IsItemHovered() || ImGui.IsItemFocused();
            var mid = (start.Y + end.Y) * .5f;
            if (active)
            {
                draw.AddRectFilled(start, end, selected, .24f * em);
                draw.AddRectFilled(new(start.X, mid - row * .28f), new(start.X + .19f * em, mid + row * .28f), Ice, .1f * em);
            }
            else if (hovered) draw.AddRectFilled(start, end, hover, .24f * em);
            var anchor = new Vector2(left + 1.3f * em, mid);
            var color = active || item == ToolPage.Tutorial ? Ice : hovered ? White : Text;
            if (item == ToolPage.Input) InputSettingsPage.DrawIcon(anchor, em * 1.12f, color);
            else art?.Symbol(icon, anchor, 1.12f * em, color);
            var title = MenuTitle(item);
            var number = (i + 1).ToString("00");
            var labelX = left + 2.49f * em;
            var numberX = right - .38f * em - ImGui.CalcTextSize(number).X;
            Label(new(labelX, mid), title, active || hovered ? White : item == ToolPage.Tutorial ? Ice : Text, right - labelX);
            if (labelX + ImGui.CalcTextSize(title).X + .32f * em <= numberX)
                Label(new(numberX, mid), number, active ? White : Muted, right - numberX);
            y += row;
        }

        var quickSize = new Vector2(right - left - ToolboxHelp.InlineWidth, (compact ? 1.85f : 2.16f) * em);
        var quickPos = new Vector2(left, bottom - foot + .23f * em);
        draw.AddLine(new(left, bottom - foot - .17f * em), new(right, bottom - foot - .17f * em), Line);
        if (HitAt("##travel", quickPos, quickSize)) SelectMenu(ToolPage.WorldVisit);
        var travelActive = IsSelected(ToolPage.WorldVisit);
        var travelHover = ImGui.IsItemHovered() || ImGui.IsItemFocused();
        var tint = travelActive || travelHover ? White : Text;
        var fill = travelActive ? selected : travelHover ? hover : UiPaint.Ink(UiPart.Button, ToolboxUi.Backdrop(0x9B34302C));
        draw.AddRectFilled(quickPos, quickPos + quickSize, fill, .22f * em);
        draw.AddRect(quickPos, quickPos + quickSize, travelActive ? Ice : Line, .22f * em);
        var midY = quickPos.Y + quickSize.Y * .5f;
        var quickCenter = quickPos.X + quickSize.X * .5f;
        var halfWidth = ImGui.CalcTextSize(QuickWorldVisit.Title).X * .5f;
        DrawWorldIcon(new(quickCenter - halfWidth - .26f * em, midY), em, travelActive ? Ice : tint);
        Label(new(quickCenter + .76f * em - halfWidth, midY), QuickWorldVisit.Title, tint, quickSize.X);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(.8f * em));
        try { ToolboxHelp.Inline(ToolboxHelp.WorldVisit); }
        finally { ImGui.PopStyleVar(); }
        if (!compact) Label(new(left + .55f * em, bottom - em * .97f), "v" + DisplayVersion, Muted, right - left);
    }

    private readonly LocalToolkit.Styling.RecommendedPreset<LocalToolkit.Configuration> recommended = new(
        new("界面透明度", c => c.UiTransparency, (c, v) => c.UiTransparency = v, 10, "%"),
        new("自动重试仓库", c => c.AutoRetryRepositories ? 1 : 0, (c, v) => c.AutoRetryRepositories = v != 0, 1),
        new("补齐插件图标", c => c.AutoFillPluginIcons ? 1 : 0, (c, v) => c.AutoFillPluginIcons = v != 0, 1),
        new("手动技能优先", c => c.ManualActionPriority ? 1 : 0, (c, v) => c.ManualActionPriority = v != 0, 1),
        new("手动保留时间", c => c.ManualActionHoldMs, (c, v) => c.ManualActionHoldMs = v, 850, "毫秒"),
        new("手选目标优先", c => c.ManualTargetPriority ? 1 : 0, (c, v) => c.ManualTargetPriority = v != 0, 1),
        new("空目标自动攻击", c => c.AttackWithoutTarget ? 1 : 0, (c, v) => c.AttackWithoutTarget = v != 0, 1),
        new("优先支援队伍", c => c.PartySupportPriority ? 1 : 0, (c, v) => c.PartySupportPriority = v != 0, 1),
        new("目标死亡解除锁定", c => c.UnlockOnTargetDeath ? 1 : 0, (c, v) => c.UnlockOnTargetDeath = v != 0, 1),
        new("协调移动和吟唱", c => c.CoordinateMovementAndCast ? 1 : 0, (c, v) => c.CoordinateMovementAndCast = v != 0, 1),
        new("机制避险优先于吟唱", c => c.EvadeBeforeCast ? 1 : 0, (c, v) => c.EvadeBeforeCast = v != 0, 1),
        new("自动身位", c => c.MeleePositionals ? 1 : 0, (c, v) => c.MeleePositionals = v != 0, 1),
        new("群攻站位", c => c.AutoAoePosition ? 1 : 0, (c, v) => c.AutoAoePosition = v != 0, 1),
        new("智能避险", c => c.SmartEvade ? 1 : 0, (c, v) => c.SmartEvade = v != 0, 1),
        new("避险优先位移", c => c.EvadePreferDash ? 1 : 0, (c, v) => c.EvadePreferDash = v != 0, 1),
        new("避险冲刺", c => c.EvadeSprint ? 1 : 0, (c, v) => c.EvadeSprint = v != 0, 1),
        new("维持战斗距离", c => c.MaintainCombatRange ? 1 : 0, (c, v) => c.MaintainCombatRange = v != 0, 1),
        new("悬崖保护", c => c.CliffGuard ? 1 : 0, (c, v) => c.CliffGuard = v != 0, 1),
        new("跳过无敌目标", c => c.SkipInvincibleTargets ? 1 : 0, (c, v) => c.SkipInvincibleTargets = v != 0, 1),
        new("适配职能技能", c => c.AdaptRoleActions ? 1 : 0, (c, v) => c.AdaptRoleActions = v != 0, 1),
        new("自动冲刺", c => c.AutoSprint ? 1 : 0, (c, v) => c.AutoSprint = v != 0, 1),
        new("仅收刀时自动冲刺", c => c.AutoSprintOnlyWhenSheathed ? 1 : 0, (c, v) => c.AutoSprintOnlyWhenSheathed = v != 0, 1),
        new("交互时自动修理", c => c.AutoRepairAtNpc ? 1 : 0, (c, v) => c.AutoRepairAtNpc = v != 0, 1),
        new("旗标路线", c => c.FlagFare, (c, v) => c.FlagFare = v, 0, "费用"));

    private void DrawAppearance()
    {
        if (openAppearance)
        {
            ImGui.OpenPopup("##appearance");
            openAppearance = false;
        }
        if (ImGui.BeginPopup("##appearance"))
        {
            try
            {
                ImGui.TextColored(ToolboxUi.Accent, "AETHER GHOST   v" + DisplayVersion);
                ImGui.Separator();
                if (preferences != null)
                {
                    DrawTransparency();
                    var showName = ShowCharacterName;
                    if (ToolboxUi.Toggle("显示当前角色名", ref showName))
                        StoreAppearance(c => c.ShowCharacterName = showName);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("同时控制底栏和欢迎页的角色名显示。");
                    recommended.Draw(preferences.Current, StoreAppearance, "包含战斗走位、旗标路线和消耗金币的 NPC 自动修理，保留私人配置。");
                    DrawColorEditor();
                    DrawMousePreference(true);
                    var enabled = preferences.Current.ShowWelcome;
                    if (ImGui.Checkbox("启动时显示欢迎页", ref enabled))
                        StoreAppearance(c => c.ShowWelcome = enabled);
                    ImGui.TextDisabled("战斗中和 PvP 场景自动跳过");
                    DrawMenuPreference();
                }
                if (ImGui.Button("预览欢迎页"))
                {
                    welcomePending = manualWelcome = true;
                    welcomeStart = 0;
                    ImGui.CloseCurrentPopup();
                }
            }
            finally { ImGui.EndPopup(); }
        }
    }

    private void DrawMousePreference(bool popup)
    {
        if (preferences == null) return;
        var through = preferences.Current.MouseClickThrough;
        if (ToolboxUi.Toggle("允许鼠标穿透到游戏", ref through) &&
            StoreAppearance(c => c.MouseClickThrough = through) && through && popup)
            ImGui.CloseCurrentPopup();
        ToolboxHelp.Inline(WindowHelpTopics.MouseClickThrough);
        ImGui.TextWrapped($"穿透时按住 {preferences.Current.InteractKey.Label} 操作窗口，/windowfix mouse 关闭穿透");
        if (!WindowMouse.Supported) ImGui.TextWrapped("当前卫月无法拦截下层游戏控件。");
    }

    private void DrawTransparency()
    {
        var opacity = CurrentTransparency;
        ImGui.TextUnformatted("界面透明度");
        ImGui.SetNextItemWidth(Em * 12);
        if (ImGui.SliderInt("##uiTransparency", ref opacity, 5, 85, "%d%%", ImGuiSliderFlags.AlwaysClamp))
            previewTransparency = opacity;
        if (ImGui.IsItemActive()) previewFrame = ImGui.GetFrameCount();
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            StoreAppearance(c => c.UiTransparency = opacity);
            previewTransparency = null;
        }
        ImGui.SameLine();
        if (ImGui.Button("恢复默认"))
        {
            previewTransparency = null;
            StoreAppearance(c => c.UiTransparency = LocalToolkit.Configuration.DefaultTransparency);
        }
        ImGui.TextDisabled("数值越大背景越透明，松开保存");
        ImGui.Separator();
    }

    private bool StoreAppearance(Action<LocalToolkit.Configuration> update)
    {
        if (preferences == null) return false;
        try
        {
            preferences.Update(update);
            appearanceError = null;
            return true;
        }
        catch (Exception ex)
        {
            appearanceError = "无法保存界面偏好，已保留原设置。";
            log?.Warning("保存界面偏好失败。{Error}", DiagnosticPrivacy.Error(ex));
            return false;
        }
    }

    private void GoToTopic(HelpTopic topic)
    {
        if (Array.Find(ToolLink.All, x => x.Topic == topic) is not { } link) return;
        Navigate(link.Page, link);
    }
}
