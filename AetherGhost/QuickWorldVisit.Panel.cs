using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class QuickWorldVisit
{
    internal const string Title = "轨道转移";
    private enum Page { Crystals, Inn, World, Flag, Company, House }
    private Page page;
    private static string CrystalKey(uint id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);
    internal void OpenTravelPage(bool world, bool house = false) =>
        page = house ? Page.House : world ? Page.World : Page.Crystals;
    private string crystalFilter = "";
    private bool savedOnly, byPrice;
    private string filter = "";
    private string? district;
    private static readonly string[] Districts = ["", "陆行鸟", "莫古力", "猫小胖", "豆豆柴"];
    private string saveIssue = "";
    private static string HubLabel(uint id) => id switch { 2 => "森都", 9 => "沙都", 8 => "海都", _ => "自动" };
    private string Name(uint id) => worlds.FirstOrDefault(w => w.Id == id).Label;
    internal IEnumerable<VisitWorld> Favorites => worlds.Where(w => prefs.Current.WorldFavorites?.Contains(w.Name) == true);

    private void Save(Action<Configuration> change)
    {
        try { prefs.Update(change); saveIssue = ""; }
        catch (Exception ex)
        {
            saveIssue = "未能保存旅行设置，原配置已保留。";
            log.Warning("[快速跨服] {Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    internal void Draw()
    {
        ImGui.TextColored(ToolboxUi.Accent, $"当前 · {Name(player.CurrentWorld.RowId)}");
        if (ImGui.GetContentRegionAvail().X > 33 * ImGui.GetFontSize()) ImGui.SameLine();
        ImGui.TextUnformatted($"原服 · {Name(player.HomeWorld.RowId)}");
        ToolboxHelp.Inline(ToolboxHelp.WorldVisit);
        if (saveIssue.Length > 0) ImGui.TextWrapped(saveIssue);
        if (status.Length > 0) ImGui.TextWrapped(status);
        if (!travelRegistered) ImGui.TextWrapped("旅行命令已被占用，请使用本页按钮。");
        if (Active)
        {
            if (residence != null) ImGui.TextWrapped($"目的地 · {residence.Address.Label}");
            if (ImGui.Button(submitted || menu.Submitted ? "停止观察排队###AGTripStop" : "停止旅行###AGTripStop"))
                Cancel();
            ImGui.SameLine();
            ImGui.TextDisabled("/agtravel stop");
            return;
        }
        if (page != Page.Flag && navigation.Flag is { Busy: true } running)
        {
            running.DrawToggle();
            return;
        }

        void Tab(Page value, string label)
        {
            if (value != Page.Crystals && ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X +
                ImGui.CalcTextSize(label).X + 2 * ImGui.GetStyle().FramePadding.X <=
                ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X) ImGui.SameLine();
            var width = ImGui.CalcTextSize(label).X + 2 * ImGui.GetStyle().FramePadding.X;
            if (value == page) ImGui.PushStyleColor(ImGuiCol.Button, ToolboxUi.Selected);
            var selected = value == page;
            try { if (ImGui.Button(label, new Vector2(width, 0))) page = value; }
            finally { if (selected) ImGui.PopStyleColor(); }
        }
        Tab(Page.Crystals, "传送");
        Tab(Page.House, "按址前往");
        Tab(Page.Inn, "回旅馆");
        Tab(Page.Company, "大国防联军");
        Tab(Page.World, "跨服");
        Tab(Page.Flag, "旗标");
        ImGui.Separator();
        if (page == Page.World) { DrawWorlds(); return; }
        if (page == Page.Flag)
        {
            if (navigation.Flag is not { } flag) { ImGui.TextWrapped("旗标功能未就绪。"); return; }
            flag.DrawToggle();
            flag.DrawSettings();
            return;
        }

        var current = prefs.Current.FlagFare;
        ImGui.SetNextItemWidth(9 * ImGui.GetFontSize());
        if (ImGui.BeginCombo("费用策略", FlagRoute.FareName(current)))
        {
            try
            {
                for (int i = FlagRoute.Fastest; i <= FlagRoute.FreeOnly; i++)
                {
                    var mode = i;
                    if (ImGui.Selectable(FlagRoute.FareName(mode), mode == current)) Save(c => c.FlagFare = mode);
                }
            }
            finally { ImGui.EndCombo(); }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("与旗标路线共用。旅馆会比较路线，指定水晶按实时报价直达。");
        if (page == Page.House) DrawAddressPanel();
        else if (page == Page.Company) DrawCompany();
        else if (page == Page.Inn) DrawInns();
        else DrawCrystals();
    }

    private void DrawInns()
    {
        if (navigation.VisitNotice(panel: true) is { } notice) ImGui.TextWrapped(notice);
        ImGui.TextWrapped("优先当前主城，在外地按已解锁主城的水晶报价选旅馆。可指定一家，优先由 SPARROW 带到前台，AETHER GHOST 自动办理入住。");
        ImGui.TextWrapped("旅馆本身免费，途中可能产生交通费。SPARROW 寻路失败或不可用时，若队伍及费用设置允许，可改用探路者。");
        var id = prefs.Current.TravelInn;
        var preferred = Inns.FirstOrDefault(r => r.Id == id);
        ImGui.SetNextItemWidth(MathF.Min(ImGui.GetContentRegionAvail().X, ImGui.GetFontSize() * 24));
        if (ImGui.BeginCombo("##preferredInn", id == 0 ? "自动选择旅馆" :
            preferred.Id != 0 ? preferred.Label : "请选择旅馆"))
        {
            try
            {
                if (ImGui.Selectable("自动选择旅馆", id == 0)) Save(c => c.TravelInn = 0);
                foreach (var room in Inns)
                    if (ImGui.Selectable(room.Label, room.Id == id)) Save(c => c.TravelInn = room.Id);
            }
            finally { ImGui.EndCombo(); }
        }
        if (ImGui.Button("返回旅馆")) BeginTravel(Trip.Inn);
        ImGui.Separator();
        foreach (var room in Inns)
        {
            if (ImGui.Selectable(room.Label + (room.Id == client.TerritoryType ? " · 当前" : ""), false))
                BeginTravel(Trip.Inn, room.Id.ToString());
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"仅此次前往{room.Name}，不更改常用旅馆。");
        }
    }

    private void DrawHousing()
    {
        ImGui.TextColored(ToolboxUi.Accent, "住宅直达");
        var visiting = player.HomeWorld.RowId != player.CurrentWorld.RowId;
        if (visiting) ImGui.TextWrapped("住宅传送需回到原服，可在「跨服」页一键回原服。");
        var current = CurrentList;
        var grouped = crystals.InParty;
        var freeOnly = prefs.Current.FlagFare == FlagRoute.FreeOnly;
        foreach (var kind in new[] { Wayfinder.Residence.Personal, Wayfinder.Residence.Company, Wayfinder.Residence.Apartment })
        {
            var name = kind == Wayfinder.Residence.Personal ? "个人房屋" :
                kind == Wayfinder.Residence.Company ? "部队房屋" : "个人公寓";
            var rows = current ? homes.Where(q => Kind(q) == kind).Take(2).ToArray() : [];
            var q = rows.Length == 1 ? rows[0] : null;
            var cost = !current ? "核对中" : q == null ? "不可用" : q.Cost == 0 ? "免费" : $"{q.Cost:N0} 金币";
            var text = $"{name} · {cost}";
            if (kind != Wayfinder.Residence.Personal && ImGui.GetItemRectMax().X + ImGui.CalcTextSize(text).X +
                ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X <=
                ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X) ImGui.SameLine();
            ImGui.BeginDisabled(visiting || q == null || grouped || freeOnly && q.Cost != 0);
            try
            {
                if (ImGui.Button(text) && q != null) BeginTravel(Trip.Crystal, quote: q);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(!current ? "正在读取游戏传送列表。" : q == null ? "当前传送列表中没有唯一可用的" + name + "目的地。" :
                        grouped ? "组队时不发起邀请传送。" : freeOnly && q.Cost > 0 ? "当前设置为不许付款。" :
                        "传送到" + name + "的住宅区落点，使用游戏实时报价。");
            }
            finally { ImGui.EndDisabled(); }
        }
    }

    private void DrawCrystals()
    {
        var current = CurrentList;
        if (!current || Environment.TickCount64 >= refreshAt) refreshQuotes = true;
        DrawHousing();
        ImGui.Separator();
        if (ImGui.Button("刷新报价")) { refreshQuotes = true; refreshAt = 0; }
        ImGui.SameLine();
        ImGui.Checkbox("仅收藏", ref savedOnly);
        ImGui.SameLine();
        ImGui.Checkbox("按价格", ref byPrice);
        var em = ImGui.GetFontSize();
        var span = ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemWidth(MathF.Min(span, 12 * em));
        if (ImGui.BeginCombo("##travelRegion", region == "" ? "全部地区" : region))
        {
            try
            {
                if (ImGui.Selectable("全部地区", region == "")) region = "";
                foreach (var label in regionNames)
                    if (ImGui.Selectable(label, region == label)) region = label;
            }
            finally { ImGui.EndCombo(); }
        }
        if (span > 32 * em) ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Min(ImGui.GetContentRegionAvail().X, em * 27));
        ImGui.InputTextWithHint("##crystalSearch", "搜索水晶名称、地图或编号", ref crystalFilter, 64);
        if (!current || available.Length == 0)
        {
            ImGui.TextWrapped("等待已解锁的普通水晶和实时报价。");
            return;
        }
        var grouped = crystals.InParty;
        if (grouped) ImGui.TextWrapped("组队期间暂停直接传送，避免向队友发送邀请。");
        else ImGui.TextWrapped(prefs.Current.FlagFare == FlagRoute.FreeOnly
            ? "当前不许付款，仅能前往零金币水晶。"
            : "点击传送按游戏报价直接出发，可能消耗金币。游戏确认窗口由你处理。");
        var rows = region.Length == 0 ? available :
            available.Where(q => regions.GetValueOrDefault(q.Territory) == region).ToArray();
        var (id, save) = CrystalList(rows, areas, prefs.Current.TravelFavorites, crystalFilter.Trim(),
            savedOnly, byPrice, grouped, prefs.Current.FlagFare == FlagRoute.FreeOnly);
        if (id == 0) return;
        if (save) Save(c =>
        {
            c.TravelFavorites ??= [];
            var key = CrystalKey(id);
            if (!c.TravelFavorites.Add(key)) c.TravelFavorites.Remove(key);
        });
        else if (available.FirstOrDefault(q => q.Id == id) is { } quote) BeginTravel(Trip.Crystal, quote: quote);
    }

    private static (uint, bool) CrystalList(Wayfinder.AetheryteQuote[] quotes, Dictionary<uint, string> zones,
        HashSet<string>? saved, string query, bool only, bool price, bool grouped, bool freeOnly)
    {
        var rows = quotes.Where(q => (!only || saved?.Contains(CrystalKey(q.Id)) == true) &&
            TravelCatalog.Matches(q.Id, q.Name, zones.GetValueOrDefault(q.Territory, ""), query));
        var sorted = rows.OrderByDescending(q => !price && saved?.Contains(CrystalKey(q.Id)) == true)
            .ThenBy(q => price ? q.Cost : 0).ThenBy(q => q.Name, StringComparer.CurrentCulture).ThenBy(q => q.Id);
        var count = 0;
        var wide = ImGui.GetContentRegionAvail().X >= 29 * ImGui.GetFontSize();
        if (!ImGui.BeginTable("##travelCrystals", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.NoSavedSettings)) return default;
        (uint, bool) result = default;
        try
        {
            ImGui.TableSetupColumn("目的地", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * (wide ? 13 : 6));
            foreach (var q in sorted)
            {
                count++;
                ImGui.TableNextRow();
                if (!ImGui.TableNextColumn()) continue;
                ImGui.PushID((int)q.Id);
                try
                {
                    var starred = saved?.Contains(CrystalKey(q.Id)) == true;
                    if (starred) ImGui.TextColored(ToolboxUi.Accent, q.Name);
                    else ImGui.TextUnformatted(q.Name);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{q.Name}  #{q.Id}\n{zones.GetValueOrDefault(q.Territory, "")}");
                    if (wide && ImGui.GetContentRegionAvail().X > ImGui.CalcTextSize(q.Name).X + 9 * ImGui.GetFontSize())
                        ImGui.SameLine();
                    ImGui.TextDisabled(q.Cost == 0 ? "免费" : $"{q.Cost:N0} 金币");
                    ImGui.TableNextColumn();
                    ImGui.BeginDisabled(grouped || freeOnly && q.Cost != 0);
                    try { if (ImGui.Button("传送")) result = (q.Id, false); }
                    finally { ImGui.EndDisabled(); }
                    if (wide) ImGui.SameLine();
                    if (ImGui.Button(starred ? "取消收藏" : "收藏")) result = (q.Id, true);
                }
                finally { ImGui.PopID(); }
            }
        }
        finally { ImGui.EndTable(); }
        if (count == 0) ImGui.TextDisabled("没有匹配的水晶。");
        return result;
    }

    private void DrawWorlds()
    {
        var here = player.CurrentWorld.RowId;
        var home = player.HomeWorld.RowId;
        if (navigation?.VisitNotice(panel: true) is { } notice)
            ImGui.TextWrapped($"同城可用 Navex 或 vnavmesh 步行。跨区直达所选水晶沿用旗标费用设置。通过步行出口换区时，{notice}");
        if (!registered) ImGui.TextWrapped("跨服命令已被占用，仅可用本页面按钮。");
        ImGui.BeginDisabled(home == 0 || home == here);
        try { if (ImGui.Button("一键回原服")) Request("home"); }
        finally { ImGui.EndDisabled(); }
        ImGui.SameLine();
        var pref = prefs.Current.WorldVisitHub;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 6);
        if (ImGui.BeginCombo("出发主城", HubLabel(pref)))
        {
            try
            {
                foreach (var id in new uint[] { 0, 8, 2, 9 })
                    if (ImGui.Selectable(HubLabel(id), pref == id)) Save(c => c.WorldVisitHub = id);
            }
            finally { ImGui.EndCombo(); }
        }
        ImGui.TextWrapped("优先由 SPARROW 按所选主城和旗标费用设置前往大水晶，使用游戏原生选服界面。寻路失败或不可用时，若队伍及费用设置允许，可改用探路者。");
        var detailed = prefs.Current.WorldVisitDiagnostics;
        if (ImGui.Checkbox("记录跨服诊断", ref detailed)) Save(c => c.WorldVisitDiagnostics = detailed);
        if (registered && ImGui.CollapsingHeader("拖到热键栏 · 回原服和收藏服务器"))
            HotbarPalette.DrawWorlds(prefs);

        ImGui.Spacing();
        var em = ImGui.GetFontSize();
        var current = worlds.FirstOrDefault(w => w.Id == here);
        var selected = district ?? "";
        ImGui.TextDisabled("按原大区筛选，能否访问以游戏实时列表为准。");
        foreach (var group in Districts)
        {
            var label = group == "" ? "全部" : group;
            if (group == current.District) label += " · 当前";
            if (group != "" && ImGui.GetItemRectMax().X + ImGui.CalcTextSize(label).X +
                ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X <=
                ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X) ImGui.SameLine();
            var highlight = selected == group;
            if (highlight) ImGui.PushStyleColor(ImGuiCol.Button, ToolboxUi.Selected);
            try { if (ImGui.Button(label)) district = selected = group; }
            finally { if (highlight) ImGui.PopStyleColor(); }
        }
        ImGui.SetNextItemWidth(MathF.Min(24 * em, ImGui.GetContentRegionAvail().X));
        ImGui.InputTextWithHint("##worldSearch", "搜索服务器名称或编号", ref filter, 48);
        var visible = selected == "" ? worlds : worlds.Where(w => w.District == selected).ToArray();
        var (world, favorite) = ServerList(visible, prefs.Current.WorldFavorites, filter.Trim(), home, here);
        if (world.Id == 0) return;
        if (!favorite) Request(world.Name);
        else Save(c => { if (!c.WorldFavorites.Add(world.Name)) c.WorldFavorites.Remove(world.Name); });
    }

    // A server and both actions always occupy one cell. Additional screen
    // width creates more cells instead of stretching the space between controls.
    internal static int Columns(float available, float em) =>
        Math.Clamp((int)(available / (em * 21f)), 1, 6);

    private static (VisitWorld, bool) ServerList(VisitWorld[] available, HashSet<string>? saved,
        string query, uint home, uint here)
    {
        var em = ImGui.GetFontSize();
        var width = ImGui.GetContentRegionAvail().X;
        var columns = Columns(width, em);
        if (!ImGui.BeginTable("##visitCards", columns, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV |
                ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings,
                new Vector2(MathF.Min(width, columns * 24f * em), 0))) return default;
        (VisitWorld, bool) clicked = default;
        var count = 0;
        try
        {
            foreach (var w in available.OrderByDescending(x => saved?.Contains(x.Name) == true))
            {
                if (!w.Name.Contains(query, StringComparison.OrdinalIgnoreCase) && !w.Id.ToString().Contains(query)) continue;
                count++;
                if (!ImGui.TableNextColumn()) continue;
                ImGui.PushID((int)w.Id);
                ImGui.BeginGroup();
                try
                {
                    var label = w.Label + (w.Id == home ? " · 原服" : "");
                    var star = saved?.Contains(w.Name) == true;
                    var cell = ImGui.GetContentRegionAvail().X;
                    var gap = ImGui.GetStyle().ItemSpacing.X;
                    var favoriteWidth = MathF.Max(5.5f * em, ImGui.CalcTextSize("取消收藏").X + 2 * ImGui.GetStyle().FramePadding.X);
                    var visitWidth = MathF.Max(3.5f * em, ImGui.CalcTextSize("访问").X + 2 * ImGui.GetStyle().FramePadding.X);
                    var actions = favoriteWidth + gap + visitWidth;
                    var nameWidth = MathF.Min(10 * em, cell - actions - gap);
                    var sameLine = nameWidth >= ImGui.CalcTextSize(label).X;
                    var x = ImGui.GetCursorPosX();
                    if (sameLine) ImGui.AlignTextToFramePadding();
                    if (w.Id == here || star) ImGui.TextColored(ToolboxUi.Accent, label);
                    else ImGui.TextUnformatted(label);
                    if (sameLine)
                    {
                        ImGui.SameLine();
                        ImGui.SetCursorPosX(x + nameWidth + gap);
                    }
                    if (ImGui.Button(star ? "取消收藏" : "收藏", new Vector2(favoriteWidth, 0))) clicked = (w, true);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip((star ? "取消收藏 " : "收藏 ") + w.Name);
                    if (cell >= actions) ImGui.SameLine();
                    if (w.Id == here)
                    {
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextColored(ToolboxUi.Accent, "当前");
                    }
                    else
                    {
                        if (ImGui.Button("访问", new Vector2(visitWidth, 0))) clicked = (w, false);
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip("访问 " + w.Name);
                    }
                }
                finally { ImGui.EndGroup(); ImGui.PopID(); }
            }
        }
        finally { ImGui.EndTable(); }
        if (count == 0) ImGui.TextDisabled("没有匹配的服务器。");
        return clicked;
    }
}
