using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;
using Dalamud.Game.ClientState.Conditions;

namespace Wayfinder;

public sealed partial class Plugin
{
    private readonly QuestCatalog catalog = new();
    private ushort catalogArea;
    private ushort reportedArea;
    private long markerRecheck;
    private int reportedCatalogVersion = -1;
    private int reportedDutyVersion = -1;
    private ulong catalogOwner;
    private readonly CatalogFilter allView = new(), mapView = new();
    private bool Executing => run.Requested || run.Active || BatchActive || MapActive;

    private void UpdateCatalog(long now)
    {
        var id = client.IsLoggedIn && !flags[ConditionFlag.LoggingOut] ? identity.ContentId : 0UL;
        var area = id != 0 && client.TerritoryType is > 0 and <= ushort.MaxValue &&
            !flags[ConditionFlag.BetweenAreas] && !flags[ConditionFlag.BetweenAreas51] && objects.LocalPlayer != null
            ? (ushort)client.TerritoryType : (ushort)0;
        if (catalogOwner != id)
        {
            catalogOwner = id;
            mapResult = null;
            reportedCatalogVersion = reportedDutyVersion = -1;
            reportedArea = 0;
            allView.Reset();
            mapView.Reset();
            blacklistView?.Reset();
        }
        if (catalogArea != area) { catalogArea = area; mapView.Reset(); reportedArea = 0; }
        // Publish one read-only diagnostic snapshot after login or a hot reload.
        // Further scans are demand-driven by a visible catalogue or an active plan.
        var visible = MapActive || open && page is View.All or View.Map or View.Blacklist ||
            options.Diagnostics && (!catalog.Ready || reportedCatalogVersion < 0);
        var field = !dialog.InEvent && !gui.GameUiHidden && !InMovie;
        catalog.Update(data, identity, id, area, now, visible, field, dialog.Unlocks);
        catalog.UpdateDutyOffers(data, dialog.Unlocks, area, now, visible && identity.IsLoaded, field);
        if (!options.Diagnostics || area == 0 || !field) return;
        if (visible && catalog.Ready && reportedDutyVersion != catalog.DutyVersion)
        {
            reportedDutyVersion = catalog.DutyVersion;
            if (catalog.DutyOffers.Length != 0)
                log.Information("[WAYFINDER] 现场副本解锁 区域 {Area} 入口 {Count} · {Events}",
                    area, catalog.DutyOffers.Length, string.Join("、", catalog.DutyOffers.Select(q =>
                        $"{q.IssuerName} {q.DutyEventId}/{q.IssuerLevel}/{q.AvailableIcon}")));
        }
        // The first frame after zoning often precedes native marker population.
        if (reportedArea != area || markerRecheck != 0 && now >= markerRecheck)
        {
            markerRecheck = reportedArea != area ? now + 3500 : 0;
            reportedArea = area;
            log.Information("[WAYFINDER] 接取标记核对 {Report}", QuestCatalog.MarkerReport(area, data.GetExcelSheet<Lumina.Excel.Sheets.Quest>()));
        }
        if (visible && catalog.Ready && reportedCatalogVersion != catalog.Version)
        {
            var first = reportedCatalogVersion < 0;
            reportedCatalogVersion = catalog.Version;
            var local = catalog.Rows.Where(q => q.Territory == area).ToArray();
            var stats = QuestScope.Count(local);
            if (first)
            {
                var counts = string.Join("、", local.GroupBy(q => q.Status).OrderBy(g => g.Key)
                    .Select(g => $"{QuestScope.Label(g.Key)} {g.Count()}"));
                foreach (var item in local.Where(q => !q.Completed && catalog.MountCollection(q.Id)))
                    log.Information("[WAYFINDER] 坐骑收集任务 {Task} · {Status} · {Reason}",
                        item.Id, QuestScope.Label(item.Status), item.Reason);
                var folded = catalog.Groups(local);
                if (folded.Length != 0)
                    log.Information("[WAYFINDER] 受阻任务链 区域 {Area} 组数 {Groups} 入口/后续数 {Summary}",
                        area, folded.Length, string.Join("、", folded.Select(g => $"{g.Root.Id}/{g.Children.Length}")));
                log.Information("[WAYFINDER] 接取目录 区域 {Area} 完成 {Done}/{Total} · {Counts}",
                    area, stats.Done, stats.Total, counts);
            }
            else log.Debug("[WAYFINDER] 接取目录 区域 {Area} 标记确认 {Confirmed} 条件可接 {Estimated} 切职 {Switch} 待核实 {Pending}",
                area, stats.Confirmed, stats.Estimated, stats.Switchable, stats.Pending);
        }
    }

    private const ImGuiWindowFlags CatalogFixed = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;

    private sealed class CatalogFilter
    {
        internal string Text = "", Group = "";
        internal uint? Expansion;
        internal ushort Area;
        internal readonly Stack<uint> Details = new();
        internal bool Statistics;
        internal int Tab;
        internal QuestScope Scope;
        internal bool Restricted => Expansion != null || Area != 0 || Group.Length > 0;
        internal CatalogQuest[] Range = [];
        internal int Status, Page, PerPage, Version = -1;
        internal bool ResetScroll = true;
        private bool byId;

        internal void Restart()
        {
            Page = 0;
            Details.Clear();
            Statistics = false;
            ResetScroll = Dirty = true;
        }

        internal int Layout(bool scroll, int capacity)
        {
            int perPage = scroll ? 0 : Math.Max(1, capacity);
            if (PerPage != perPage)
            {
                Page = perPage == 0 ? 0 : Page * PerPage / perPage;
                if (scroll) ResetScroll = true;
                PerPage = perPage;
            }
            if (scroll) { Page = 0; return 0; }
            int pages = Math.Max(1, (Visible.Length + perPage - 1) / perPage);
            Page = Math.Clamp(Page, 0, pages - 1);
            return pages;
        }
        internal CatalogQuest[] Source = [], Visible = [];
        private QuestCatalog? book;
        private int dutyVersion = -1;
        internal int Matches, ServiceCount;
        internal readonly HashSet<uint> Expanded = [];
        internal readonly Dictionary<uint, QuestGroup> Chains = [];
        internal readonly HashSet<uint> Children = [];
        internal string[] Groups = [];
        internal int StatsVersion = -1;
        internal (uint Key, string Name, QuestScope Scope)[] Stats = [];
        internal bool Dirty = true;

        internal void Reset()
        {
            Version = -1;
            Text = Group = "";
            Area = 0;
            Expansion = null;
            Tab = 0;
            Range = [];
            Stats = [];
            StatsVersion = -1;
            Status = PerPage = 0;
            Source = Visible = [];
            book = null;
            dutyVersion = -1;
            Expanded.Clear();
            Chains.Clear();
            Children.Clear();
            Groups = [];
            Restart();
        }

        internal void Load(QuestCatalog source, ushort area)
        {
            if (Version == source.Version && dutyVersion == source.DutyVersion) return;
            book = source;
            dutyVersion = source.DutyVersion;
            Version = source.Version;
            Source = area == 0 ? source.Rows : source.Rows.Where(q => q.Territory == area).ToArray();
            StatsVersion = -1;
            Groups = Source.Select(q => q.Category).Where(s => s.Length != 0).Distinct().Order().ToArray();
            if (Group.Length > 0 && !Groups.Contains(Group)) { Group = ""; Restart(); }
            Dirty = true;
        }

        internal void Apply(Func<ushort,string> place, bool sortById)
        {
            if (byId != sortById) { byId = sortById; Restart(); }
            if (!Dirty) return;
            var search = Text.Trim();
            bool Match(string value) => value.Contains(search, StringComparison.OrdinalIgnoreCase);
            Range = !Restricted ? Source : Source.Where(q => (Group.Length == 0 || q.Category == Group) &&
                (Expansion == null || q.Expansion == Expansion) && (Area == 0 || q.Territory == Area)).ToArray();
            Scope = QuestScope.Count(Range);
            StatsVersion = -1;
            var filtered = Range.Where(q =>
                (Status switch
                {
                    1 => !q.Completed && q.Status != QuestStatus.Unobtainable,
                    2 => !q.Completed && q.CanOffer && !q.Accepted,
                    3 => q.Accepted, 4 => q.Completed, 5 => q.Status == QuestStatus.Locked,
                    6 => q.PendingOffer, 7 => q.Status == QuestStatus.Confirmed, 8 => q.Status == QuestStatus.Estimated,
                    9 => q.Status == QuestStatus.SwitchJob, 10 => q.Status == QuestStatus.Level,
                    11 => q.Status == QuestStatus.Prerequisite, 12 => q.Status == QuestStatus.Unobtainable, 13 => false, _ => true,
                }) && (search.Length == 0 || Match(q.Name) || Match(q.IssuerName) || Match(q.Category) ||
                    Match(q.Id.ToString()) || Match(place(q.Territory))));
            var ordinary = (sortById ? filtered.OrderBy(q => q.Id) :
                filtered.OrderBy(q => q.Level).ThenBy(q => q.Id)).ToArray();
            var services = book != null && Status is 0 or 1 or 2 or 7 or 13 &&
                Expansion == null && Group.Length == 0 ? book.DutyOffers.Where(q =>
                    (Area == 0 || Area == q.Territory) && (search.Length == 0 || Match(q.Name) || Match(q.IssuerName) ||
                    Match(q.DutyEventId.ToString()) || Match(place(q.Territory)) ||
                    book.TryDutyOffer(q, out var offer) && offer.Choices.Any(c => Match(c.Duty)))).ToArray() : [];
            var chains = book != null && search.Length == 0 && Status == 0 ? book.Groups(ordinary) : [];
            Project(ordinary, services, chains);
            Dirty = false;
        }

        // Only the presentation is folded. Summary totals, planning and the
        // automatic sweep continue to consume the original snapshot.
        internal void Project(CatalogQuest[] ordinary, CatalogQuest[] services, QuestGroup[] chains)
        {
            Matches = ordinary.Length;
            ServiceCount = services.Length;
            Chains.Clear();
            Children.Clear();
            if (chains.Length == 0)
            {
                Visible = services.Length == 0 ? ordinary : [.. services, .. ordinary];
                return;
            }
            foreach (var group in chains)
            {
                Chains[group.Root.Id] = group;
                foreach (var child in group.Children) Children.Add(child.Id);
            }
            var rows = new List<CatalogQuest>(ordinary.Length + services.Length);
            rows.AddRange(services);
            foreach (var item in ordinary)
            {
                if (Children.Contains(item.Id)) continue;
                rows.Add(item);
                if (Expanded.Contains(item.Id) && Chains.TryGetValue(item.Id, out var chain))
                    rows.AddRange(chain.Children);
            }
            Visible = rows.ToArray();
        }
    }

    private static readonly string[] CatalogStates = ["全部状态", "未完成", "可接取", "进行中", "已完成",
        "条件未满足", "待核实", "确认可接", "预计可接", "可切职业", "等级不足", "缺少前置", "不可获得", "副本解锁"];

    private void CatalogPage(bool local, float em)
    {
        var room = ImGui.GetContentRegionAvail();
        if (room.Y >= 17 * em) { DrawCatalog(local, em, room, false); return; }
        // Leave room for a complete two-line row even at the minimum size
        // with the active queue and the stop button both visible.
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, .08f * em));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, .23f * em));
        try { DrawCatalog(local, em, room, true); }
        finally { ImGui.PopStyleVar(2); }
    }

    private void DrawCatalog(bool local, float em, Vector2 room, bool compact)
    {
        if (!compact)
        {
            Section(local && catalogArea != 0 ? $"{Region(catalogArea)} · 任务完成情况" :
                local ? "当前地图 · 任务完成情况" : "全部任务 · 任务完成情况",
                "完成率按角色统计，重复任务计一次，不可获得的分支和独立的副本解锁入口不计入总数。点「展开」查看受阻后续，搜索时逐项列出。预计可接需到场确认。");
        }
        if (catalog?.Ready != true || catalogOwner == 0 || local && catalogArea == 0)
        {
            ImGui.TextDisabled(catalogOwner == 0 ? "等待当前角色登录…" : "正在核对任务与完成记录…");
            return;
        }
        var view = local ? mapView : allView;
        view.Load(catalog, local ? catalogArea : (ushort)0);
        var sortById = local ? options.MapSortById : options.AllSortById;
        view.Apply(Region, sortById);
        if (view.Details.TryPeek(out var id) && (id & 0x80000000u) != 0)
        {
            DrawDutyDetails(view, id);
            return;
        }
        if (view.Details.TryPeek(out id) && catalog.Find(id) is { } item)
        {
            DrawQuestDetails(view, item, em);
            return;
        }
        if (view.Statistics)
        {
            DrawQuestStatistics(view, local, em);
            return;
        }
        var scope = view.Scope;
        int total = scope.Total;
        var ratio = total == 0 ? 0 : (float)scope.Done / total;
        var suffix = SelectedScope(view);
        var progress = total == 0 ? "没有可统计的任务" : $"{scope.Done:N0} / {total:N0}    {ratio:P1}";
        if (suffix.Length > 0 && ImGui.CalcTextSize(progress + suffix).X + 3 * em < room.X)
            progress += "    " + suffix;
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, UiPaint.Color(UiPart.Accent, new(.34f, .25f, .56f, 1)));
        try { ImGui.ProgressBar(ratio, new Vector2(-1, (compact ? 1.2f : 1.42f) * em), progress); }
        finally { ImGui.PopStyleColor(); }
        var summary = $"进行中 {scope.Active:N0}   确认 {scope.Confirmed:N0}   预计 {scope.Estimated:N0}   可切职业 {scope.Switchable:N0}   待核实 {scope.Pending:N0}";
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{suffix}\n{summary}\n未完成 {total - scope.Done:N0} · 不计入总数 {scope.Excluded:N0}".Trim());
        if (!compact && ImGui.CalcTextSize(summary).X <= room.X) ImGui.TextColored(Quiet, summary);
        var wide = ImGui.GetContentRegionAvail().X > 34 * em;
        ImGui.SetNextItemWidth(wide ? 8 * em : ImGui.GetContentRegionAvail().X * .43f);
        if (ImGui.BeginCombo("##status", CatalogStates[view.Status]))
        {
            try
            {
                for (int i = 0; i < CatalogStates.Length; ++i)
                    if (ImGui.Selectable(CatalogStates[i], i == view.Status))
                    { view.Status = i; view.Restart(); }
            }
            finally { ImGui.EndCombo(); }
        }
        ImGui.SameLine();
        var statsCaption = view.Restricted ? "范围" : "统计";
        var statsWidth = ImGui.CalcTextSize(statsCaption).X + 2 * ImGui.GetStyle().FramePadding.X;
        ImGui.SetNextItemWidth(Math.Max(em, ImGui.GetContentRegionAvail().X - statsWidth - ImGui.GetStyle().ItemSpacing.X));
        if (ImGui.BeginCombo("##group", view.Group == "" ? "全部分类" : view.Group))
        {
            try
            {
                if (ImGui.Selectable("全部分类", view.Group == "")) { view.Group = ""; view.Restart(); }
                foreach (var group in view.Groups)
                    if (ImGui.Selectable(group, view.Group == group)) { view.Group = group; view.Restart(); }
            }
            finally { ImGui.EndCombo(); }
        }
        ImGui.SameLine();
        if (ImGui.Button(statsCaption))
        {
            view.Statistics = true;
            view.StatsVersion = -1;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("按资料片、地图或分类查看完成率和清图结果。");
        var scroll = local ? options.MapScroll : options.AllScroll;
        var scrollChoice = CatalogChoice("##display", scroll, "分页浏览", "连续滚动", 6.7f * em);
        ImGui.SameLine();
        var sortChoice = CatalogChoice("##order", sortById, "按等级", "按任务编号", 7.8f * em);
        if (scrollChoice != scroll || sortChoice != sortById)
        {
            // Display preferences must not interrupt the active journey.
            var fresh = options.Copy();
            if (local) { fresh.MapScroll = scrollChoice; fresh.MapSortById = sortChoice; }
            else { fresh.AllScroll = scrollChoice; fresh.AllSortById = sortChoice; }
            if (Persist(fresh))
            {
                scroll = scrollChoice;
                sortById = sortChoice;
                view.Restart();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("刷新")) catalog.Refresh();
        if (saveIssue.Length != 0 && ImGui.IsItemHovered()) ImGui.SetTooltip(saveIssue);
        view.Apply(Region, sortById);
        var count = view.ServiceCount > 0 ? $"{view.Matches:N0} 项 + {view.ServiceCount} 入口" : $"{view.Matches:N0} 项";
        var height = MathF.Ceiling(2 * ImGui.GetTextLineHeightWithSpacing() + .26f * em);
        var inline = room.X > 42 * em;
        var notice = !Executing && hintUntil > Environment.TickCount64 &&
            ImGui.GetContentRegionAvail().Y > height + 2 * ImGui.GetFrameHeightWithSpacing();
        var available = ImGui.GetContentRegionAvail().Y - (notice ? ImGui.GetTextLineHeightWithSpacing() : 0);
        if (!scroll && !inline) available -= ImGui.GetFrameHeightWithSpacing();
        var pages = view.Layout(scroll, (int)MathF.Floor((available - 2) / height));
        if (!scroll)
        {
            if (inline) ImGui.SameLine();
            CatalogPager(view, pages, em);
        }
        if (room.X >= (scroll ? 24 : inline ? 44 : 27) * em)
        {
            ImGui.SameLine();
            ImGui.TextColored(Quiet, count);
        }
        if (notice)
        {
            ImGui.TextColored(Quiet, hint);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(hint);
        }
        if (view.Visible.Length == 0) { ImGui.TextDisabled("没有符合条件的任务。"); return; }

        var visible = ImGui.BeginChild(scroll ? "##questRowsScroll" : "##questRowsPaged", Vector2.Zero, false,
            scroll ? ImGuiWindowFlags.None : CatalogFixed);
        try
        {
            if (!visible) return;
            if (scroll)
            {
                if (view.ResetScroll) { ImGui.SetScrollY(0); view.ResetScroll = false; }
                var clipper = ImGui.ImGuiListClipper();
                try
                {
                    clipper.Begin(view.Visible.Length, height);
                    while (clipper.Step())
                        for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; ++i)
                            CatalogRow(view.Visible[i], local, em, height);
                }
                finally { clipper.Destroy(); }
            }
            else
            {
                var first = view.Page * view.PerPage;
                for (var i = first; i < Math.Min(first + view.PerPage, view.Visible.Length); ++i)
                    CatalogRow(view.Visible[i], local, em, height);
            }
        }
        finally { ImGui.EndChild(); }
    }

    private static bool CatalogChoice(string tag, bool value, string first, string second, float width)
    {
        ImGui.SetNextItemWidth(width);
        if (!ImGui.BeginCombo(tag, value ? second : first)) return value;
        try
        {
            if (ImGui.Selectable(first, !value)) return false;
            if (ImGui.Selectable(second, value)) return true;
            return value;
        }
        finally { ImGui.EndCombo(); }
    }

    private static void CatalogPager(CatalogFilter view, int pages, float em)
    {
        ImGui.BeginDisabled(view.Page == 0);
        if (ImGui.Button("上一页")) view.Page--;
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.SetNextItemWidth(3.7f * em);
        int pageNumber = view.Page + 1;
        if (ImGui.InputInt("##jump", ref pageNumber, 0, 0, "%d", ImGuiInputTextFlags.EnterReturnsTrue))
            view.Page = Math.Clamp(pageNumber, 1, pages) - 1;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("输入页码并按回车跳转");
        ImGui.SameLine();
        ImGui.TextColored(Quiet, $"/ {pages}");
        ImGui.SameLine();
        ImGui.BeginDisabled(view.Page + 1 >= pages);
        if (ImGui.Button("下一页")) view.Page++;
        ImGui.EndDisabled();
    }

    private void CatalogRow(CatalogQuest item, bool local, float em, float height)
    {
        var start = ImGui.GetCursorPosY();
        var service = item.DutyEventId != 0;
        var state = service ? "副本解锁" : QuestScope.Label(item.Status);
        var color = QuestColor(item.Status);
        var view = local ? mapView : allView;
        ImGui.PushID((int)item.Id);
        try
        {
            ImGui.TextColored(color, state);
            ImGui.SameLine();
            if (!service)
            {
                ImGui.TextColored(Quiet, $"Lv.{item.Level}");
                ImGui.SameLine();
            }
            var name = service ? item.IssuerName : view.Children.Contains(item.Id) ? "└ " + item.Name : item.Name;
            if (ImGui.Selectable($"{name}###entry", false))
            {
                if (item.Accepted && !Executing && journal.Any(q => q.Id == item.Id))
                { filter = ""; Select(item.Id); page = View.Quests; }
                else view.Details.Push(item.Id);
            }
            if (ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                try
                {
                    ImGui.PushTextWrapPos(23 * em);
                    ImGui.TextUnformatted($"{item.Name}   #{(service ? item.DutyEventId : item.Id)}");
                    ImGui.TextUnformatted($"{item.Category} · {Region(item.Territory)} · {item.IssuerName}");
                    if (item.Repeatable) ImGui.TextColored(Violet, "可重复任务");
                    if (item.Reason.Length != 0) ImGui.TextWrapped(item.Reason);
                    if (item.JobDetail.Length != 0) ImGui.TextWrapped(item.JobDetail);
                    ImGui.TextColored(Teal, service ? "查看入口和候选副本，实际可选项以现场菜单为准。" : item.Accepted ? "点击查看已接任务，第二行查看前置" : "点击查看前置与前往方式");
                    ImGui.PopTextWrapPos();
                }
                finally { ImGui.EndTooltip(); }
            }
            var subtitle = local ? item.IssuerName : Region(item.Territory);
            ImGui.PushStyleColor(ImGuiCol.Text, Quiet);
            try
            {
                if (view.Chains.TryGetValue(item.Id, out var chain))
                {
                    var expanded = view.Expanded.Contains(item.Id);
                    if (ImGui.Selectable($"{(expanded ? "− 收起" : "+ 展开")} {chain.Children.Length} 项后续 · #{item.Id} · {subtitle}###fold",
                        false, ImGuiSelectableFlags.None, BlacklistRowSize()))
                    {
                        if (!view.Expanded.Remove(item.Id)) view.Expanded.Add(item.Id);
                        view.Dirty = true;
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("点击展开或收起受阻的后续任务。点击上方任务名查看详情。");
                }
                else if (ImGui.Selectable(service ? $"现场标记 · {Region(item.Territory)} · 查看入口###detail" :
                    $"详情 · #{item.Id}  ·  {subtitle}  ·  {item.Category}###detail", false,
                    ImGuiSelectableFlags.None, service ? Vector2.Zero : BlacklistRowSize()))
                    view.Details.Push(item.Id);
            }
            finally { ImGui.PopStyleColor(); }
            if (!service) BlacklistButton(item.Id);
            // One integral line pitch keeps the clipper and the last page
            // aligned even when the font or item spacing uses fractional pixels.
            var gap = ImGui.GetStyle().ItemSpacing.Y;
            ImGui.SetCursorPosY(start + height - gap);
            ImGui.Separator();
        }
        finally { ImGui.PopID(); }
    }

    private void QueueLine(float room) =>
        StatusLine(BatchActive ? BatchStatus : mapStatus, room, Teal);

    private void MapButton(float em, float width)
    {
        ImGui.BeginDisabled(catalog?.Ready != true || catalogArea == 0 || catalogOwner == 0 ||
            !catalog.Rows.Any(q => q.Territory == catalogArea && !q.Completed &&
                q.Status != QuestStatus.Unobtainable && !IsBlacklisted(q.Id)) &&
            (!options.AutoUnlockDuties || catalog.DutyOffers.Length == 0));
        try
        {
            if (ImGui.Button("自动完成当前地图所有任务", new Vector2(width, 2.1f * em))) StartMap();
        }
        finally { ImGui.EndDisabled(); }
        if (ImGui.IsItemHovered())
            WrappedTip("跳过黑名单任务。先处理已接，再处理现场确认的任务与副本解锁入口，最后前往预计可接的发放人。开启「自动处理副本解锁菜单」后才会自动与解锁对象交互。按设置切职业和追溯外地前置。忽略浏览筛选，按本地图接取地统计。结果见「统计」。");
    }
}
