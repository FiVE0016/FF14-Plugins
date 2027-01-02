using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LocalToolkit.Styling;
using static LocalToolkit.WinMan.GhostUi;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private static readonly string[] CenterTabs = ["已安装", "速启", "商店", "更新", "仓库", "诊断"];
    private static readonly string[] CenterFilters = ["全部插件", "仅收藏", "已加载", "未加载", "有更新", "开发版"];
    private PluginCenterIndex? center;
    private CenterTab centerTab;
    private int centerFilter;
    private string centerQuery = "";
    private string? centerSelection, centerNotice;
    private long centerRefreshAt, centerLastDraw, centerRetryAt;
    private bool centerBack, centerReset;
    private CenterRow[] centerRows = [];
    private (PluginCenterIndex?, CenterTab, int, string, HashSet<string>?) centerCriteria;
    private CenterRow? checkedRow;
    private string? offerGuard, removeGuard;

    private void ForgetCatalog()
    {
        center = null;
        centerRows = [];
        centerCriteria = default;
        checkedRow = null;
        centerRefreshAt = centerLastDraw = 0;
    }

    private void ReadCenter(long now)
    {
        if (center != null && (now < centerRefreshAt || review != null || centerJob != null)) return;
        centerRefreshAt = now + 4000;
        try
        {
            var catalog = PluginCatalog.Read();
            center = new(catalog, pi.InstalledPlugins.Where(p => p != null));
        }
        catch (Exception ex)
        {
            log?.Warning("[插件中心] 列表暂不可用。{Error}", DiagnosticPrivacy.Error(ex));
            center = new(new([], [], [], [], "插件列表暂不可用，请稍后刷新或使用原版安装器。"), []);
        }
    }

    private void SelectCenterTab(CenterTab tab)
    {
        centerTab = tab;
        centerFilter = 0;
        centerQuery = "";
        centerSelection = null;
        centerReset = true;
        centerBack = false;
    }

    private void FilterCenter(PluginCenterIndex index)
    {
        var query = centerQuery.Trim();
        var pins = preferences?.Current.FavoritePlugins;
        var key = (index, centerTab, centerFilter, query, pins);
        if (centerCriteria == key) return;
        centerCriteria = key;
        bool Pinned(CenterRow p) => pins?.Contains(p.Id) == true;
        centerRows = index.Rows(centerTab).Where(p => p.Matches(query) && centerFilter switch
        {
            1 => Pinned(p),
            2 => p.Plugin?.IsLoaded == true,
            3 => p.Plugin?.IsLoaded == false,
            4 => p.Offer != null,
            5 => p.Plugin?.IsDev == true,
            _ => true,
        }).OrderByDescending(Pinned).ToArray();
        if (centerSelection == null || !centerRows.Any(r => r.Key == centerSelection))
        {
            centerSelection = centerRows.FirstOrDefault()?.Key;
            centerBack = false;
        }
    }

    private void DrawPluginCenter()
    {
        var now = centerLastDraw = lastLauncherDraw = Environment.TickCount64;
        if (now < centerRetryAt)
        {
            ImGui.TextWrapped("插件列表发生变化，稍后重试。也可以用 /xlplugins 打开原版。");
            if (ImGui.Button("原版安装器")) NativeCenter();
            return;
        }
        try { DrawCenterContent(now); }
        catch (Exception ex)
        {
            review = null;
            ForgetCatalog();
            centerRetryAt = now + 5000;
            log?.Warning("[插件中心] 显示失败。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    private void DrawCenterContent(long now)
    {
        ReadCenter(now);
        var index = center!;
        if (review != null) { DrawCenterReview(review); return; }
        var f = Em;
        for (var i = 0; i < CenterTabs.Length; ++i)
        {
            var tab = (CenterTab)i;
            var label = CenterTabs[i];
            if (tab == CenterTab.Updates && index.Updates.Length != 0) label += " " + index.Updates.Length;
            if (tab == CenterTab.Health && index.Health.Length != 0) label += " " + index.Health.Length;
            if (i > 0) ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2);
            if (ToolboxUi.Tab(label, tab == centerTab)) SelectCenterTab(tab);
        }
        ToolboxHelp.SameLineIfFits(f * 9);
        if (ImGui.Button("原版安装器")) NativeCenter();
        ToolboxHelp.Inline(MaintenanceHelpTopics.PluginCenter);
        if (centerJob != null) ImGui.TextColored(ToolboxUi.Accent, "正在处理，请稍候…");
        else if (centerNotice is { } message)
        {
            if (ImGui.SmallButton("关闭提示")) centerNotice = null;
            ToolboxHelp.SameLineIfFits(f * 8);
            ImGui.TextWrapped(message);
        }
        if (centerTab == CenterTab.Launcher) { DrawLauncher(); return; }
        if (launcherError != null) ImGui.TextWrapped(launcherError);
        if (index.Catalog.Warning != null) ImGui.TextWrapped(index.Catalog.Warning);
        if (centerTab == CenterTab.Repositories) { DrawRepositories(index); return; }

        var width = ImGui.GetContentRegionAvail().X;
        var compact = width < f * 40;
        float filterWidth = f * 7.5f;
        ImGui.SetNextItemWidth(width > f * 19 ? width - filterWidth - f * .5f : -1);
        if (ImGui.InputTextWithHint("##centerQuery", "搜索名称、作者、标签或来源", ref centerQuery, 96))
        {
            centerBack = false;
            centerReset = true;
        }
        ToolboxHelp.SameLineIfFits(filterWidth);
        ImGui.SetNextItemWidth(filterWidth);
        if (ImGui.BeginCombo("##centerFilter", CenterFilters[centerFilter]))
        {
            try
            {
                var count = centerTab is CenterTab.Local or CenterTab.Health ? CenterFilters.Length : 2;
                for (var i = 0; i < count; i++)
                {
                    if (!ImGui.Selectable(CenterFilters[i], centerFilter == i)) continue;
                    centerFilter = i;
                    centerBack = false;
                    centerReset = true;
                }
            }
            finally { ImGui.EndCombo(); }
        }
        FilterCenter(index);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(ToolboxUi.Accent, $"{CenterTabs[(int)centerTab]}   {centerRows.Length} / {index.Rows(centerTab).Length}");
        ToolboxHelp.SameLineIfFits(f * 5.4f);
        if (ImGui.SmallButton("刷新仓库")) BeginCenterJob(PluginCatalog.RefreshAsync);
        if (centerTab == CenterTab.Updates)
        {
            ToolboxHelp.SameLineIfFits(f * 5.6f);
            if (ImGui.SmallButton("更新日志")) NativeCenter(kind: PluginInstallerOpenKind.Changelogs);
            if (centerRows.Length != 0)
            {
                ToolboxHelp.SameLineIfFits(f * 6);
                if (ImGui.SmallButton("批量选择")) ReviewUpdates();
            }
        }
        if (centerTab == CenterTab.Health)
        {
            ImGui.TextWrapped("插件兼容检查涵盖 API、加载异常、重复实例、两版 BossMod 和 QST 16 的已知依赖。");
            if (index.Local.Count(r => (r.Id is "Sparrow" or "Navex" or "vnavmesh" or "MappingTheRealm") && r.Plugin?.IsLoaded == true) > 1)
            {
                if (ImGui.SmallButton("统一寻路管理")) GoToTopic(ToolboxHelp.Navigation);
                ToolboxHelp.SameLineIfFits(f * 11);
                ImGui.TextWrapped("已加载多套寻路引擎，可在这里核对实际移动控制。");
            }
        }
        if (centerRows.Length == 0)
        {
            ImGui.TextWrapped(centerFilter != 0 || centerQuery.Trim().Length != 0 ? "没有匹配结果，请更改筛选条件。" :
                index.Catalog.Warning != null ? "列表暂无数据，可在原版核对。" : centerTab switch
                {
                    CenterTab.Health => "当前检查范围内未发现异常。",
                    CenterTab.Updates => "卫月当前没有列出可用更新。",
                    CenterTab.Store => "卫月当前没有列出未安装插件。",
                    _ => "没有已安装的插件。",
                });
            return;
        }
        // Keep both columns on one surface with a single vertical divider.
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        try { DrawCenterColumns(width, compact); }
        finally { ImGui.PopStyleColor(); }
    }

    private void DrawCenterColumns(float width, bool compact)
    {
        var f = Em;
        var height = Math.Max(f * 10, ImGui.GetContentRegionAvail().Y);
        if (!compact || !centerBack)
        {
            var left = compact ? width : Math.Min(width * .43f, 27 * f);
            var draw = ImGui.BeginChild("##pluginList", new Vector2(left, height), false);
            try { if (draw) DrawCenterRows(); }
            finally { ImGui.EndChild(); }
            if (compact) return;
            ImGui.SameLine();
        }
        if (!compact)
        {
            var edge = ImGui.GetCursorScreenPos() - new Vector2(ImGui.GetStyle().ItemSpacing.X * .5f, 0);
            ImGui.GetWindowDrawList().AddLine(edge, edge + new Vector2(0, height), Line);
        }
        var shown = ImGui.BeginChild("##pluginInfo", new Vector2(0, height), false);
        try
        {
            if (!shown) return;
            if (compact && ImGui.SmallButton("返回列表")) centerBack = false;
            if (Array.Find(centerRows, row => row.Key == centerSelection) is { } choice)
                DrawPluginDetails(choice);
        }
        finally { ImGui.EndChild(); }
    }

    private void DrawCenterRows()
    {
        var f = Em;
        var w = Math.Max(1, ImGui.GetContentRegionAvail().X);
        var step = 3.64f * f + ImGui.GetStyle().ItemSpacing.Y;
        if (centerReset) { ImGui.SetScrollY(0); centerReset = false; }
        // Advance over offscreen rows without texture requests or per-row reflection.
        int start = Math.Clamp((int)(ImGui.GetScrollY() / step) - 1, 0, centerRows.Length - 1);
        int end = Math.Min(centerRows.Length, start + 4 + (int)(ImGui.GetWindowHeight() / step));
        void Skip(int n)
        {
            if (n > 0) ImGui.Dummy(new Vector2(1, n * step - ImGui.GetStyle().ItemSpacing.Y));
        }
        Skip(start);
        for (int i = start; i < end; i++)
        {
            var row = centerRows[i];
            var p = ImGui.GetCursorScreenPos();
            var box = new Vector2(w, 3.64f * f);
            var active = row.Key == centerSelection;
            ImGui.PushID(row.Key);
            try
            {
                if (Hit("##select", box)) { centerSelection = row.Key; centerBack = true; }
                var hover = ImGui.IsItemHovered() || ImGui.IsItemFocused();
                var draw = ImGui.GetWindowDrawList();
                if (active || hover)
                    draw.AddRectFilled(p, p + box, active ? UiPaint.Pack(ToolboxUi.Selected) : Light, .24f * f);
                else draw.AddLine(p + new Vector2(.62f * f, box.Y), p + box - new Vector2(.62f * f, 0), Line);
                if (active)
                    draw.AddRectFilled(p + new Vector2(0, .71f * f), p + new Vector2(.19f, 2.93f) * f, Ice, .1f * f);
                var icon = (launcherIcons ??= new LauncherIcons()).Get(row);
                var c = p + new Vector2(1.91f, 1.82f) * f;
                if (icon != null)
                {
                    var half = new Vector2(f * 1.14f);
                    draw.AddImageRounded(icon.Handle, c - half, c + half, Vector2.Zero, Vector2.One, ArtTint, f * .4f);
                }
                else
                {
                    draw.AddCircle(c, 1.15f * f, Edge);
                    var initials = Initials(row.Name);
                    Label(c - new Vector2(ImGui.CalcTextSize(initials).X * .5f, 0), initials, Ice, 2.05f * f);
                }
                float x = p.X + 3.68f * f;
                Label(new(x, p.Y + 1.15f * f), row.Name, active ? White : Text, w - 5.2f * f);
                var detail = row.Issue != null ? "需检查" : row.Local != null && row.Offer != null ? "有更新" : row.State;
                Label(new(x, p.Y + 2.52f * f), $"{detail}   {row.Version}", row.Issue != null ? Gold : Muted, w - 4.1f * f);
                var dot = row.Issue != null ? Gold : row.Offer != null ? Ice : row.Plugin?.IsLoaded == true ? Green : Inactive;
                draw.AddCircleFilled(p + new Vector2(w - f * .86f, f * 1.18f), f * .18f, dot);
                if (preferences?.Current.FavoritePlugins?.Contains(row.Id) == true)
                    art?.Symbol(1, p + new Vector2(w - f * .86f, 2.46f * f), .86f * f, Gold);
                if (PointerOverItem()) ImGui.SetTooltip(row.Name + "\n" + row.Source);
            }
            finally { ImGui.PopID(); }
        }
        Skip(centerRows.Length - end);
    }

    private void NativeCenter(string? id = null, PluginInstallerOpenKind? kind = null)
    {
        var tab = kind ?? (centerTab switch
        {
            CenterTab.Local or CenterTab.Health => PluginInstallerOpenKind.InstalledPlugins,
            CenterTab.Updates => PluginInstallerOpenKind.UpdateablePlugins,
            _ => PluginInstallerOpenKind.AllPlugins,
        });
        if (!OpenNativeInstaller(tab, id)) centerNotice = "原版安装器尚未就绪，请使用 /xlplugins。";
    }

    private void DrawRepositories(PluginCenterIndex index)
    {
        if (ImGui.Button("刷新仓库")) BeginCenterJob(PluginCatalog.RefreshAsync);
        ToolboxHelp.SameLineIfFits(Em * 7);
        if (ImGui.Button("管理仓库"))
        {
            if (!OpenNativeSettings(HostSettings.Repositories))
                centerNotice = $"请使用 /xlsettings，在「{HostSettings.RepositoryPage}」中选择插件仓库。";
        }
        ImGui.TextWrapped($"列表按卫月当前加载顺序显示来源。添加、移除和启停仓库请在原版「{HostSettings.RepositoryPage}」中选择「插件仓库」。");
        foreach (var repo in index.Catalog.Repositories)
        {
            ImGui.Separator();
            ImGui.TextColored(ToolboxUi.Accent, repo.Enabled ? repo.State : "未启用");
            ToolboxHelp.SameLineIfFits(Em * 10);
            ImGui.TextWrapped($"{repo.Source}    {repo.Count} 个插件");
        }
    }
}
