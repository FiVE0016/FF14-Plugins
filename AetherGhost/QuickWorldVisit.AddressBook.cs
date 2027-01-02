using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class QuickWorldVisit
{
    private string addressFilter = "";
    private HousingAddress? editingAddress;
    private string noteDraft = "";
    private HousingAddress? rowNoteAddress;
    private string rowNoteDraft = "";

    private HousingAddressBook? CurrentAddressBook => addressOwner == 0 ? null :
        prefs.Current.HousingBookmarks?.GetValueOrDefault(addressOwner);

    private HousingBookmark Bookmark(HousingAddress address) =>
        CurrentAddressBook?.Entries.GetValueOrDefault(address.HistoryKey) ?? HousingBookmark.None;

    private void ResetAddressEditor()
    {
        editingAddress = null;
        noteDraft = "";
    }

    private void ToggleAddressFavorite(HousingAddress address)
    {
        var owner = addressOwner;
        if (owner == 0 || !address.Valid) return;
        var mark = Bookmark(address);
        var next = mark with { Favorite = !mark.Favorite };
        Save(c => HousingAddressBook.Store(c, owner, address, next));
    }

    private void DrawAddressActions(HousingAddress address, float width)
    {
        if (editingAddress is { } editing && editing != address) ResetAddressEditor();
        var owner = addressOwner;
        if (owner == 0 || !address.Valid) return;
        var mark = Bookmark(address);
        var editLabel = mark.Note.Length == 0 ? "添加备注" : "编辑备注";
        if (ImGui.Button(mark.Favorite ? "取消收藏" : "收藏地址"))
        {
            ToggleAddressFavorite(address);
            mark = Bookmark(address);
        }

        if (editingAddress == null)
        {
            if (ImGui.GetContentRegionAvail().X >= 11 * ImGui.GetFontSize()) ImGui.SameLine();
            if (ImGui.Button(editLabel))
            {
                editingAddress = address;
                noteDraft = mark.Note;
                ImGui.SetKeyboardFocusHere();
            }
            else
            {
                if (mark.Note.Length > 0)
                {
                    ImGui.PushTextWrapPos(0);
                    try { ImGui.TextUnformatted("备注 · " + mark.Note); }
                    finally { ImGui.PopTextWrapPos(); }
                }
                return;
            }
        }

        if (DrawNoteEditor(address, width, ref noteDraft)) ResetAddressEditor();
    }

    // Open outside the row ID and clipper. The editor stays bound to the original
    // address even if sorting or filtering changes which item occupies the row.
    private void DrawRowNotePopup(HousingAddress? requested)
    {
        const string id = "##rowAddressNote";
        if (requested is { } item)
        {
            rowNoteAddress = item;
            rowNoteDraft = editingAddress == item ? noteDraft : Bookmark(item).Note;
            ImGui.OpenPopup(id);
        }
        if (!ImGui.BeginPopup(id)) return;
        try
        {
            if (rowNoteAddress is not { } address || addressOwner == 0)
            {
                ImGui.CloseCurrentPopup();
                return;
            }
            ImGui.TextColored(ToolboxUi.Accent, address.Label);
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            if (DrawNoteEditor(address, ImGui.GetFontSize() * 24, ref rowNoteDraft))
            {
                rowNoteAddress = null;
                rowNoteDraft = "";
                ImGui.CloseCurrentPopup();
            }
            else if (!string.IsNullOrEmpty(saveIssue)) ImGui.TextWrapped(saveIssue);
        }
        finally { ImGui.EndPopup(); }
    }

    private bool DrawNoteEditor(HousingAddress address, float width, ref string draft)
    {
        ImGui.SetNextItemWidth(width);
        ImGui.InputTextWithHint("##addressNote", "输入备注，留空保存可删除", ref draft, 384);
        var focused = ImGui.IsItemActive() || ImGui.IsItemDeactivated();
        var enter = focused && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false));
        var cancel = focused && ImGui.IsKeyPressed(ImGuiKey.Escape, false);
        var commit = ImGui.Button("保存备注") || enter;
        ImGui.SameLine();
        if (ImGui.Button("取消##addressNote") || cancel) return true;
        if (!commit) return false;
        var owner = addressOwner;
        var mark = Bookmark(address);
        var updated = mark with { Note = draft };
        if (updated != mark)
        {
            Save(c => HousingAddressBook.Store(c, owner, address, updated));
            if (!string.IsNullOrEmpty(saveIssue)) return false;
        }
        if (editingAddress == address) ResetAddressEditor();
        return true;
    }
}
