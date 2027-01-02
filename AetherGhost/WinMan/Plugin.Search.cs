namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private bool focusSearch, openAppearance, alternateSearch;

    // Extra destinations have no separate help article. Keep them out of the
    // manual and the persistent favorites registry. Never index a live plugin or a draft.
    internal sealed record SearchShortcut(int? Window = null, CenterTab? Center = null,
        int? Group = null, string Filter = "", bool Appearance = false, int Manual = 0);

    private static class SearchIndex
    {
        internal static readonly (ToolLink Link, FeatureSearch.Entry Entry)[] Entries = Build();

        private static (ToolLink, FeatureSearch.Entry)[] Build()
        {
            var rows = new List<(ToolLink, FeatureSearch.Entry)>();
            foreach (var link in ToolLink.All)
                rows.Add((link, link.Index()));

            void Add(ToolPage page, string title, string path, string aliases, SearchShortcut route)
            {
                var label = (route.Appearance ? "顶部工具栏" : MenuTitle(page)) + (path.Length > 0 ? "  /  " + path : "");
                var link = new ToolLink(new(title, "", []), label, page, route.Window ?? 0, null)
                    { PathLabel = label, Shortcut = route };
                rows.Add((link, FeatureSearch.Index(title, label, aliases)));
            }

            foreach (var (item, _) in Menu)
            {
                if (item is not { } page || rows.Any(row =>
                    row.Item1.Page == page && row.Item1.Topic.Title == MenuTitle(page))) continue;
                Add(page, MenuTitle(page), "", page == ToolPage.Manual ? "操作手册 指南 帮助" : "", new());
            }
            for (int i = 0; i < Styling.GuideTabs.Titles.Length; i++)
                Add(ToolPage.Manual, Styling.GuideTabs.Titles[i], "", i switch
                {
                    1 => "新手 入门 初次使用 guide",
                    4 => "DR Daily Routines 兼容公告 订阅",
                    _ => ""
                }, new(Manual: i));
            Add(ToolPage.Maintenance, "AETHER GHOST 外观", "外观", "界面透明度 欢迎页 开屏 接管系统菜单", new(Appearance: true));
            for (var i = 0; i < WindowTabs.Length; i++)
                Add(ToolPage.Windows, WindowTabs[i], "", i == 4 ? "窗口来源 屏幕外 离屏 复位 雷达 BMR 悬浮窗 特殊图层" : "", new(Window: i));
            foreach (var tab in Enum.GetValues<CenterTab>())
            {
                if (tab == CenterTab.Health) continue;
                var title = CenterTabs[(int)tab];
                Add(ToolPage.Plugins, title, "", tab switch
                {
                    CenterTab.Store => "插件商店 安装插件",
                    CenterTab.Updates => "插件更新 批量更新",
                    CenterTab.Repositories => "插件仓库 管理仓库",
                    _ => "",
                }, new(Center: tab));
            }
            Add(ToolPage.Plugins, "插件兼容", "诊断", "加载异常 兼容性", new(Center: CenterTab.Health));
            for (var i = 0; i < HostSettings.Groups.Length; i++)
            {
                var group = HostSettings.Groups[i];
                Add(ToolPage.HostSettings, group.Name, "", group.Native, new(Group: i));
                foreach (var option in group.Options)
                    Add(ToolPage.HostSettings, option.Title, group.Name, option.Key + " " + option.Hint,
                        new(Group: i, Filter: option.Title));
            }
            return rows.ToArray();
        }

        internal static ToolLink[] Find(string query) => Entries
            .Select(row => (row.Link, Rank: FeatureSearch.Score(row.Entry, query)))
            .Where(row => row.Rank >= 0)
            .OrderByDescending(row => row.Rank)
            .Select(row => row.Link).ToArray();
    }

    private bool RefreshSearch()
    {
        var key = ShowingFavorites ? null : search.Trim();
        var saved = key == null ? preferences?.Current.FavoriteTools : null;
        if (key == lastQuery && ReferenceEquals(saved, lastFavorites) && results != null) return false;
        results = key == null
            ? ToolLink.All.Where(x => IsFavorite(saved, x.Topic)).ToArray()
            : SearchIndex.Find(key);
        lastQuery = key;
        lastFavorites = saved;
        return true;
    }

    private void OpenFirstResult()
    {
        if (string.IsNullOrWhiteSpace(search)) return;
        RefreshSearch();
        if (results.Length > 0) Navigate(results[0].Page, results[0]);
    }

    private void OpenSearchShortcut(SearchShortcut route)
    {
        if (route.Window is { } tab) windowTab = tab;
        if (route.Center is { } centerPage) SelectCenterTab(centerPage);
        if (route.Group is { } group)
        {
            hostGroup = group;
            hostFilter = route.Filter;
        }
        if (page == ToolPage.Manual)
        {
            destination = null;
            manualPage = route.Manual;
            if (manualPage == 1) TutorialGuide?.Restart();
        }
    }
}
