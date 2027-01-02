using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;
using static LocalToolkit.WinMan.GhostUi;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private static readonly string DisplayVersion = typeof(WindowManagerModule).Assembly.GetName().Version?.ToString() ?? "";
    private readonly ToolboxPreferences? preferences;
    internal static readonly string[] WindowTabs = ["窗口与组合", "行为设置", "选项卡顺序", "界面层级", "窗口检查"];
    // Keep persisted/tab routing IDs stable while displaying the new tab in pinyin order.
    private static readonly int[] WindowTabOrder = [0, 4, 3, 1, 2];
    private ToolPage page = ToolPage.Combat;
    private int windowTab;
    private string search = "";
    private bool favorites = true;
    private ToolLink? destination;
    private string? favoriteError;
    private string? lastQuery;
    private HashSet<string>? lastFavorites;
    private ToolLink[] results = [];

    private const ImGuiWindowFlags FixedPane = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
    private bool Listing => favorites || !string.IsNullOrWhiteSpace(search);
    private bool ShowingFavorites => favorites && string.IsNullOrWhiteSpace(search);

    private void DrawSettings()
    {
        var em = Em;
        var focus = focusRequested;
        focusRequested = false;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, em * .27f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, em * .18f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        try
        {
            var shown = BeginSettingsWindow(ref open, focus, preferences?.Current.MouseClickThrough == true);
            try
            {
                if (!shown || DrawWelcome()) return;
                var root = ImGuiP.GetCurrentWindow();
                var available = ImGui.GetContentRegionAvail();
                // A very short window also uses the menu so every page stays reachable.
                var wide = available.X >= em * 46 && available.Y >= em * 26;
                if (wide)
                {
                    var width = Math.Clamp(available.X * .198f, em * 12.8f, em * 15.8f);
                    ImGui.PushStyleColor(ImGuiCol.ChildBg, ToolboxUi.Rail);
                    var rail = ImGui.BeginChild("##navigation", new Vector2(width, 0), false, FixedPane);
                    try { if (rail) DrawRail(em); }
                    finally { ImGui.EndChild(); ImGui.PopStyleColor(); }
                    ImGui.SameLine(0, 0);
                }
                ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
                var body = ImGui.BeginChild("##body", Vector2.Zero, false, FixedPane);
                try { if (body) DrawBody(root, em, wide); }
                finally { ImGui.EndChild(); ImGui.PopStyleColor(); }
            }
            finally { WindowMouse.Finish(); ImGui.End(); }
        }
        finally { ImGui.PopStyleVar(4); }
    }

    private void DrawBody(ImGuiWindowPtr root, float em, bool wide)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = ImGui.GetContentRegionAvail();
        var inset = Math.Clamp(size.X * .027f, em * .7f, em * 1.7f);
        var shortWindow = size.Y < 23 * em;
        var row = Math.Max(ImGui.GetFrameHeight() + .72f * em, 2.36f * em);
        var bar = wide ? Math.Max(row, Math.Clamp(size.Y * .072f, 2.85f * em, 3.45f * em)) : row * 2;
        var foot = (shortWindow ? 1.85f : 2.2f) * em;
        var hero = wide ? Math.Clamp(size.Y * .076f, 2.35f * em, 3.45f * em) : 0;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(em * .73f));
        try { DrawToolbar(root, pos, size.X, bar, inset, em, wide); }
        finally { ImGui.PopStyleVar(); }
        if (!open) return;
        if (wide) DrawHeading(pos + new Vector2(0, bar), size.X, hero, inset, em);

        var top = pos + new Vector2(inset, bar + hero + (wide ? .12f : .58f) * em);
        var bottom = pos.Y + size.Y - foot;
        ImGui.SetCursorScreenPos(top);
        if (commandNotice != null) ImGui.TextWrapped(commandNotice);
        if (favoriteError != null) ImGui.TextWrapped(favoriteError);
        if (appearanceError != null) ImGui.TextWrapped(appearanceError);
        top.Y = ImGui.GetCursorScreenPos().Y;
        var area = new Vector2(size.X - 2 * inset, Math.Max(em * 2, bottom - top.Y - em * .58f));
        var listing = Listing;
        var id = listing ? "##find" : $"##page{(int)page}.{windowTab}";
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(em * .9f));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, ToolboxUi.Surface);
        var content = ImGui.BeginChild(id, area, true);
        try
        {
            if (content)
            {
                if (listing) DrawResults();
                else if (page == ToolPage.Tutorial)
                {
                    if (TutorialGuide?.Draw() != false) LeaveTutorial();
                }
                else if (page == ToolPage.Manual) ToolboxHelp.DrawManual();
                else DrawPage();
            }
        }
        finally { ImGui.EndChild(); ImGui.PopStyleColor(); ImGui.PopStyleVar(2); }

        DrawFooter(new Vector2(pos.X, bottom), size.X, foot, inset, em, wide);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(.8f * em));
        try { DrawAppearance(); }
        finally { ImGui.PopStyleVar(); }
    }

    private void DrawHeading(Vector2 start, float width, float height, float pad, float em)
    {
        var draw = ImGui.GetWindowDrawList();
        var query = !string.IsNullOrWhiteSpace(search);
        var title = query ? "搜索结果" : MenuTitle(favorites ? null : page);
        var hint = query ? "按回车打开首项" : favorites ? "常用功能与快捷入口" : page switch
        {
            ToolPage.Tutorial => "从常用入口开始，随时可以重看",
            ToolPage.Combat => "选敌、技能与输出循环",
            ToolPage.Support => "复活、治疗与队伍支援",
            ToolPage.Mobility => "寻路、站位与机制避险",
            ToolPage.WorldVisit => "传送、住宅、旅馆、军营、跨服与旗标",
            ToolPage.Windows => "组合、页签与界面层级",
            ToolPage.Input => "按键绑定与热键栏",
            ToolPage.Items => "比价、修理与装备管理",
            ToolPage.Languages => "界面语言和翻译选项",
            ToolPage.Plugins => "安装、更新与兼容检查",
            ToolPage.HostSettings => "卫月与插件环境",
            ToolPage.Maintenance => "运行状态、性能与诊断",
            _ => "功能说明与操作方法",
        };
        var end = start + new Vector2(width, height);
        var text = start + new Vector2(pad + .65f * em, .5f * height);
        var left = text.X + ImGui.CalcTextSize(title).X + 1.28f * em;
        var subWidth = ImGui.CalcTextSize(hint).X;
        var showSub = left + subWidth <= end.X - pad;
        var patternX = Math.Max(left + (showSub ? subWidth : 0) + em, start.X + width * .55f);
        draw.PushClipRect(start, end, true);
        try
        {
            var tint = UiPaint.Ink(UiPart.Decoration, ToolboxUi.Backdrop((Ice & 0xFFFFFF) | 0x9E000000));
            draw.AddRectFilledMultiColor(start, end, 0, WithOpacity(tint, .19f), 0, 0);
            if (end.X - patternX >= 3 * em)
                DrawContours(new(patternX, start.Y), end, tint);
            draw.AddRectFilled(new(start.X + pad, text.Y - .5f * em),
                new(start.X + pad + .17f * em, text.Y + .5f * em), Ice);
            Label(text, title, White, width - 2 * pad);
            if (showSub)
            {
                draw.AddCircleFilled(new(left - .62f * em, text.Y), .085f * em, Ice, 8);
                Label(new(left, text.Y), hint, Muted, end.X - left);
            }
        }
        finally { draw.PopClipRect(); }
    }

    private static uint WithOpacity(uint color, float fraction) =>
        color & 0xffffffu | (uint)MathF.Round((color >> 24) * fraction) << 24;

    private static void DrawContours(Vector2 a, Vector2 b, uint ink)
    {
        var draw = ImGui.GetWindowDrawList();
        var w = b.X - a.X;
        var h = b.Y - a.Y;
        var dim = WithOpacity(ink, .39f);
        Span<Vector2> points = stackalloc Vector2[ContourSamples];
        for (var row = 0; row < Contours.Length; ++row)
        {
            var profile = Contours[row];
            for (var i = 0; i < ContourSamples; ++i)
                points[i] = new(a.X + w * i / (ContourSamples - 1), a.Y + profile[i] * h);
            draw.AddPolyline(ref points[0], ContourSamples, row % 5 == 0 ? ink : dim, ImDrawFlags.None, 1f);
        }
        var fade = WithOpacity(UiPaint.Ink(UiPart.Window, ToolboxUi.Backdrop(0xB4060403)), (ink >> 24) / 255f);
        draw.AddRectFilledMultiColor(a, new(a.X + w * .38f, b.Y), fade, 0, 0, fade);
    }

    private const int ContourSamples = 65;
    private static readonly float[][] Contours = CreateContours();
    private static float[][] CreateContours()
    {
        var data = new float[22][];
        for (var row = 0; row < data.Length; ++row)
        {
            var values = data[row] = new float[ContourSamples];
            var y = (row - 3) / 15f;
            for (var i = 0; i < values.Length; ++i)
            {
                var u = (float)i / (ContourSamples - 1);
                values[i] = y + .205f * MathF.Sin(u * 7.75f + y - 1f)
                    + .078f * MathF.Sin(18f * u - y * 2) + .032f * MathF.Cos(41f * u + y * 3.7f)
                    + .014f * MathF.Sin(59f * u - y);
            }
        }
        return data;
    }

    // Session-only trail. Store keys, not draw callbacks, plugin rows or live window references.
    private readonly record struct Location(ToolPage Page, string? Header, int Tab, CenterTab Center,
        bool Keys, string Query, bool Favorites, int HostGroup, string? HostFilter);
    private List<Location>? trail;
    private Dictionary<ToolPage, string>? selections;
    private string? Selected => selections?.GetValueOrDefault(page);

    private void Remember()
    {
        var here = new Location(page, Selected, windowTab, centerTab,
            InputSettingsPage.ShowingKeys, search, favorites, hostGroup, hostFilter);
        trail ??= [];
        if (trail.Count > 0 && trail[^1] == here) return;
        if (trail.Count >= 24) trail.RemoveAt(0);
        trail.Add(here);
    }

    private void GoBack()
    {
        if (search.Length != 0)
        {
            alternateSearch = !alternateSearch;
            search = "";
            destination = null;
            return;
        }
        if (trail is not { Count: > 0 }) return;
        var last = trail[^1];
        trail.RemoveAt(trail.Count - 1);
        review = null;
        orderDrag.Reset();
        destination = null;
        page = last.Page;
        windowTab = last.Tab;
        favorites = last.Favorites;
        alternateSearch = !alternateSearch;
        search = last.Query;
        hostGroup = last.HostGroup;
        hostFilter = last.HostFilter ?? "";
        if (last.Header != null) (selections ??= [])[page] = last.Header;
        if (page == ToolPage.Input) InputSettingsPage.Select(last.Keys ? InputSettingsPage.Keys : InputSettingsPage.Hotbar);
        if (page == ToolPage.Plugins && centerTab != last.Center) SelectCenterTab(last.Center);
    }

    private void Navigate(ToolPage next, ToolLink? link = null)
    {
        // Appearance is a toolbar popup. Leave the current page and search intact underneath.
        if (link?.Shortcut?.Appearance == true) { openAppearance = true; return; }
        if (link != null) next = link.Page;
        if (next != page || favorites || search.Length > 0 || link != null) Remember();
        review = null;
        orderDrag.Reset();
        page = next;
        if (next == ToolPage.Tutorial) TutorialGuide?.Restart();
        alternateSearch = !alternateSearch;
        search = "";
        favorites = false;
        destination = link;
        if (link?.Shortcut is { } shortcut)
        {
            OpenSearchShortcut(shortcut);
            return;
        }
        if (link?.Header != null) (selections ??= [])[page] = link.Header;
        if (next == ToolPage.Input) InputSettingsPage.Select(link?.Topic);
        if (link == null) return;
        if (next == ToolPage.Plugins)
            SelectCenterTab(link.Topic == MaintenanceHelpTopics.Launcher ? CenterTab.Launcher : CenterTab.Local);
        if (link.Topic == MaintenanceHelpTopics.Overlaps)
        {
            overlapFilter = 0;
            overlapSearch = "";
            confirmPlugin = null;
            resetOverlapScroll = true;
        }
        if (next == ToolPage.Windows) windowTab = link.WindowTab;
    }

    // Read existing favorites in place, even before the next preference save.
    private static bool IsFavorite(HashSet<string>? saved, HelpTopic topic) =>
        saved != null && (saved.Contains(topic.Title) || topic == ToolboxHelp.WorldVisit &&
            (saved.Contains("快速跨服") || saved.Contains("一键跨服") || saved.Contains("一键旅行")));

    private void DrawFavorite(HelpTopic topic)
    {
        if (preferences == null) return;
        var exists = IsFavorite(preferences.Current.FavoriteTools, topic);
        if (!ImGui.SmallButton(exists ? "取消收藏" : "收藏")) return;
        try
        {
            preferences.Update(c =>
            {
                if (topic == ToolboxHelp.WorldVisit)
                {
                    c.FavoriteTools.Remove("快速跨服");
                    c.FavoriteTools.Remove("一键跨服");
                    c.FavoriteTools.Remove("一键旅行");
                }
                if (exists) c.FavoriteTools.Remove(topic.Title);
                else c.FavoriteTools.Add(topic.Title);
            });
            favoriteError = null;
        }
        catch (Exception ex)
        {
            favoriteError = "收藏未能保存，原设置已保留。";
            log.Warning("收藏保存失败。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    private void DrawResults()
    {
        if (RefreshSearch()) ImGui.SetScrollY(0);
        var saved = ShowingFavorites;
        if (saved && DrawSavedShortcuts()) return;
        ToolboxUi.Section((saved ? "我的收藏" : "搜索结果") + $"   {results.Length} 项");
        foreach (var link in results)
        {
            ImGui.PushID(link.PathLabel);
            ImGui.PushID(link.Topic.Title);
            try
            {
                var shortcut = link.Shortcut != null;
                ImGui.TextColored(ToolboxUi.Accent, link.PathLabel);
                if (ImGui.Selectable(link.Topic.Title)) { Navigate(link.Page, link); return; }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"前往「{link.Topic.Title}」");
                if (ImGui.SmallButton("前往设置")) { Navigate(link.Page, link); return; }
                if (!shortcut)
                {
                    ToolboxHelp.Inline(link.Topic);
                    ToolboxHelp.SameLineIfFits(ImGui.GetFontSize() * 5);
                    DrawFavorite(link.Topic);
                }
                ImGui.Separator();
            }
            finally { ImGui.PopID(); ImGui.PopID(); }
        }
        if (results.Length == 0) ImGui.TextWrapped(saved
            ? "点击设置旁的问号或搜索功能，选择「收藏」即可加入这里。"
            : "没有找到相关功能。可以试试「治疗」「身位」或「寻路」。");
    }

    private void DrawPage()
    {
        var windowError = error ?? manager?.Error;
        var ready = windowError == null && manager?.Ready == true;
        if (destination is { } target)
        {
            ImGui.SetScrollY(0);
            ToolboxUi.Jump = target;
            destination = null;
        }
        if (windowError != null) ImGui.TextWrapped(windowError);
        if (page == ToolPage.Windows)
        {
            foreach (var i in WindowTabOrder)
            {
                if (i > 0) ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(WindowTabs[i]).X + 2 * ImGui.GetStyle().FramePadding.X);
                if (ToolboxUi.Tab(WindowTabs[i], i == windowTab) && windowTab != i)
                {
                    Remember();
                    windowTab = i;
                    orderDrag.Reset();
                }
            }
            ImGui.Separator();
            if (windowTab == 3) { DrawDirectoryPage(drawCombat); return; }
            if (windowTab == 4) { DrawWindowInspector(ready); return; }
            if (DrawRelated(windowTab == 1 ? "窗口行为" : "窗口管理")) return;
            if (!ready) { ImGui.TextWrapped("等待窗口管理就绪，其他页面仍可使用。"); return; }
            if ((ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.DockingEnable) == 0)
                ImGui.TextWrapped("卫月原生停靠已关闭。仍可托管符合条件的窗口。");
            if ((ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.ViewportsEnable) == 0)
                ImGui.TextWrapped("跨屏窗口未生效。请确认卫月允许窗口移出游戏，且游戏使用窗口化或无边框模式。");
            if (windowTab == 0) { DrawGroups(); DrawCandidates(); }
            else if (windowTab == 1) DrawBehaviorColumn();
            else DrawOrderColumn();
            return;
        }
        switch (page)
        {
            case ToolPage.Combat:
            case ToolPage.Support:
            case ToolPage.Mobility:
                DrawDirectoryPage(drawCombat);
                break;
            case ToolPage.WorldVisit:
                if (DrawRelated(QuickWorldVisit.Title)) return;
                if (navigation?.WorldVisit is { } visit) visit.Draw();
                else
                {
                    ImGui.TextWrapped(QuickWorldVisit.Title + "未就绪，请查看卫月日志。");
                    ToolboxHelp.Inline(ToolboxHelp.WorldVisit);
                }
                break;
            case ToolPage.Input:
                if (DrawRelated("按键设置")) return;
                if (preferences != null) InputSettingsPage.Draw(preferences);
                else ImGui.TextWrapped("快捷键与热键栏设置尚未就绪。");
                break;
            case ToolPage.Items: DrawDirectoryPage(drawItems); break;
            case ToolPage.Languages: if (!DrawRelated("插件汉化")) drawTranslations?.Invoke(); break;
            case ToolPage.Plugins: if (!DrawRelated("插件中心")) DrawPluginCenter(); break;
            case ToolPage.HostSettings: if (!DrawRelated("卫月设置")) DrawHostSettings(); break;
            case ToolPage.Maintenance: DrawDirectoryPage(maintenance.Draw); break;
        }
    }
}
