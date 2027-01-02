using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class QuickWorldVisit
{
    private HousingAddressBook? savedSource;
    private string? lastAddressFilter;
    private HousingAddress[]? savedAddresses;
    private bool resetSavedScroll;
    private static float AddressRowHeight => 2 * (ImGui.GetTextLineHeight() + ImGui.GetStyle().FramePadding.Y);

    private static float ActionWidth(string label) =>
        ImGui.CalcTextSize(label).X + 2 * ImGui.GetStyle().FramePadding.X + ImGui.GetStyle().ItemSpacing.X;

    // Keep one height for the whole list, including rows with a longer unstar button.
    private static bool WrapRowActions(float width) =>
        width < 13 * ImGui.GetFontSize() + ActionWidth("前往") + ActionWidth("取消收藏") +
            ActionWidth("备注") + ActionWidth("删除");

    private static float AddressRowStep(bool wrap) => AddressRowHeight + ImGui.GetStyle().ItemSpacing.Y +
        (wrap ? ImGui.GetTextLineHeightWithSpacing() : 0);

    private HousingAddress? DrawAddressLists()
    {
        if (addressOwner == 0) return null;
        var em = ImGui.GetFontSize();
        var available = ImGui.GetContentRegionAvail().X;
        var wide = available >= 60 * em;
        var style = ImGui.GetStyle();
        var rowWidth = (wide ? available / 2 - 2 * style.CellPadding.X : available)
            - 2 * style.WindowPadding.X - style.ScrollbarSize;
        var step = AddressRowStep(WrapRowActions(rowWidth));
        float Height(int count) => step * Math.Clamp(count, 1, wide ? 5 : 3) + 2 * ImGui.GetStyle().WindowPadding.Y;
        var saved = CurrentAddressBook?.Entries.Count ?? 0;
        var recent = RecentAddresses().Length;
        ImGui.TextDisabled("点击地址回填到上方，点「前往」直接出发。");
        if (!wide)
        {
            var requested = DrawAddressBook(Height(saved));
            return DrawAddressHistory(Height(recent)) ?? requested;
        }

        if (!ImGui.BeginTable("##addressLists", 2, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings))
            return null;
        try
        {
            var height = Height(Math.Max(saved, recent));
            ImGui.TableNextColumn();
            var requested = DrawAddressBook(height);
            ImGui.TableNextColumn();
            return DrawAddressHistory(height) ?? requested;
        }
        finally { ImGui.EndTable(); }
    }

    // Preferences publish a new copy on save. Resolve stable keys only when the
    // book or search changes, then draw just the visible part of either list.
    private HousingAddress[] SavedAddresses(HousingAddressBook? book)
    {
        if (book == null || book.Entries.Count == 0) return [];
        var query = addressFilter.Trim();
        if (book == savedSource && lastAddressFilter == query && savedAddresses != null) return savedAddresses;
        var result = new List<HousingAddress>();
        foreach (var (key, mark) in book.Entries.Where(p => p.Value is { Empty: false })
                     .OrderByDescending(p => p.Value.Favorite))
        {
            var item = HousingAddress.FromKey(key, worlds);
            if (!item.Valid || item.HistoryKey != key) continue;
            if (query.Length != 0 && !mark.Note.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !item.Label.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !$"{item.District.Short}{item.District.Name}{item.Ward}区{item.Plot}号".Contains(query) &&
                !$"{item.Ward}-{item.Plot}".Contains(query)) continue;
            result.Add(item);
        }
        if (lastAddressFilter != query) resetSavedScroll = true;
        savedSource = book;
        lastAddressFilter = query;
        return savedAddresses = result.ToArray();
    }

    private HousingAddress? DrawAddressBook(float height)
    {
        var book = CurrentAddressBook;
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(ToolboxUi.Accent, $"收藏与备注 · {book?.Entries.Count ?? 0}");
        if (ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 21) ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##addressFilter", "搜索备注、服务器、住宅区或门牌", ref addressFilter, 384);
        return DrawAddressRows(SavedAddresses(book), height, false, ref resetSavedScroll);
    }

    private unsafe HousingAddress? DrawAddressRows(HousingAddress[] items, float height, bool history, ref bool reset)
    {
        var visible = ImGui.BeginChild(history ? "##recentRows" : "##savedRows", new Vector2(0, height), true);
        try
        {
            if (!visible) return null;
            if (reset) { ImGui.SetScrollY(0); reset = false; }
            if (items.Length == 0)
            {
                ImGui.TextDisabled(history ? "暂无历史记录" : string.IsNullOrWhiteSpace(addressFilter)
                    ? "可在上方收藏地址或添加备注" : "没有符合条件的地址");
                return null;
            }
            var wrap = WrapRowActions(ImGui.GetContentRegionAvail().X);
            HousingAddress? requestedNote = null;
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(items.Length, AddressRowStep(wrap));
                while (clipper.Step())
                {
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; ++i)
                    {
                        var item = items[i];
                        ImGui.PushID(item.HistoryKey);
                        try
                        {
                            if (ImGui.SmallButton("前往")) return item;
                            ImGui.SameLine();
                            var mark = Bookmark(item);
                            var favorite = mark.Favorite ? "取消收藏" : "收藏";
                            var reserve = wrap ? 0 : ActionWidth(favorite) + ActionWidth("备注") +
                                (history ? ActionWidth("删除") : 0);
                            DrawAddressLabel(item, mark, reserve);
                            if (!wrap) ImGui.SameLine();
                            if (ImGui.SmallButton(favorite)) ToggleAddressFavorite(item);
                            ImGui.SameLine();
                            if (ImGui.SmallButton("备注")) requestedNote = item;
                            if (!history) continue;
                            ImGui.SameLine();
                            if (ImGui.SmallButton("删除"))
                            {
                                RemoveHistoryItem(item);
                                return null;
                            }
                        }
                        finally { ImGui.PopID(); }
                    }
                }
            }
            finally { clipper.Destroy(); }
            DrawRowNotePopup(requestedNote);
        }
        finally { ImGui.EndChild(); }
        return null;
    }

    // The text area fills the form. The independent button returns the exact
    // row to the caller, which runs RequestHouse only after closing all lists.
    private void DrawAddressLabel(HousingAddress item, HousingBookmark mark, float reserve)
    {
        var style = ImGui.GetStyle();
        var size = new Vector2(Math.Max(1, ImGui.GetContentRegionAvail().X - reserve), AddressRowHeight);
        var origin = ImGui.GetCursorScreenPos();
        var fill = ImGui.Selectable("##fill", false, ImGuiSelectableFlags.None, size);
        var division = item.Division == 2 ? "扩建区" : "普通区";
        var address = $"{item.World.Name} · {item.District.Name} {item.Ward}区{item.Plot}号";
        var detail = division;
        if (ImGui.CalcTextSize(address).X > size.X)
        {
            address = $"{item.World.Name} · {item.Ward}区{item.Plot}号";
            detail = item.District.Name + " · " + division;
        }
        if (mark.Note.Length > 0) detail += " · " + mark.Note;
        var draw = ImGui.GetWindowDrawList();
        var text = origin + new Vector2(0, style.FramePadding.Y);
        draw.PushClipRect(origin, origin + size, true);
        try
        {
            draw.AddText(text, mark.Favorite ? ImGui.GetColorU32(ToolboxUi.Accent) : ImGui.GetColorU32(ImGuiCol.Text), address);
            draw.AddText(text + new Vector2(0, ImGui.GetTextLineHeight()), ImGui.GetColorU32(ImGuiCol.TextDisabled), detail);
        }
        finally { draw.PopClipRect(); }
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(28 * ImGui.GetFontSize());
            try
            {
                ImGui.TextUnformatted(item.Label + " · " + division);
                if (mark.Note.Length > 0) ImGui.TextUnformatted(mark.Note);
            }
            finally { ImGui.PopTextWrapPos(); ImGui.EndTooltip(); }
        }
        if (!fill) return;
        addressWorld = item.World.Id;
        addressCity = Array.IndexOf(HousingDistrict.All, item.District);
        addressWard = item.Ward;
        addressPlot = item.Plot;
        worldSearch = "";
    }
}
