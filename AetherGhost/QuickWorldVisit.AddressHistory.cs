using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class QuickWorldVisit
{
    private bool confirmClearHistory;
    private int? historyLimitDraft;
    private string[]? historySource;
    private int historySourceLimit;
    private HousingAddress[]? recentAddresses;
    private bool resetRecentScroll;

    private int HistoryLimit(ulong owner) => owner == 0 ? HousingHistory.DefaultLimit :
        Math.Max(1, prefs.Current.HousingHistoryLimits?.GetValueOrDefault(owner, HousingHistory.DefaultLimit)
            ?? HousingHistory.DefaultLimit);

    private void RememberAddress(ulong owner, HousingAddress address)
    {
        if (owner == 0 || !address.Valid) return;
        var limit = HistoryLimit(owner);
        var recent = HousingHistory.Read(prefs.Current.HousingHistory, owner, worlds, limit);
        if (recent.Length > 0 && recent[0] == address) return;
        Save(c => c.HousingHistory[owner] = HousingHistory.Prepend(recent, address, limit));
        resetRecentScroll = true;
    }

    private HousingAddress[] RecentAddresses()
    {
        var owner = addressOwner;
        if (owner == 0 || prefs.Current.HousingHistory?.GetValueOrDefault(owner) is not { Length: > 0 } entries)
            return [];
        var limit = HistoryLimit(owner);
        if (historySource != entries || historySourceLimit != limit || recentAddresses == null)
        {
            recentAddresses = HousingHistory.Read(prefs.Current.HousingHistory, owner, worlds, limit);
            historySource = entries;
            historySourceLimit = limit;
        }
        return recentAddresses;
    }

    private void ApplyHistoryLimit(int limit)
    {
        var owner = addressOwner;
        if (owner == 0 || limit < 1 || limit == HistoryLimit(owner)) return;
        var recent = RecentAddresses();
        Save(c =>
        {
            if (limit == HousingHistory.DefaultLimit) c.HousingHistoryLimits.Remove(owner);
            else c.HousingHistoryLimits[owner] = limit;
            if (recent.Length > limit)
                c.HousingHistory[owner] = recent.Take(limit).Select(x => x.HistoryKey).ToArray();
        });
        if (string.IsNullOrEmpty(saveIssue)) historyLimitDraft = null;
    }

    private void RemoveHistoryItem(HousingAddress item)
    {
        var owner = addressOwner;
        var recent = RecentAddresses();
        if (owner == 0 || !recent.Contains(item)) return;
        Save(c =>
        {
            if (recent.Length == 1) c.HousingHistory.Remove(owner);
            else c.HousingHistory[owner] = recent.Where(x => x != item).Select(x => x.HistoryKey).ToArray();
        });
        confirmClearHistory = false;
    }

    private void DrawHistoryControls(int count)
    {
        var owner = addressOwner;
        var current = HistoryLimit(owner);
        var draft = historyLimitDraft ?? current;
        var em = ImGui.GetFontSize();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(ToolboxUi.Accent, $"历史记录 · {count}");
        if (ImGui.GetContentRegionAvail().X >= em * 21) ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("上限");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(em * 7);
        if (ImGui.InputInt("##historyLimit", ref draft, 1, 10))
        {
            historyLimitDraft = draft == current ? null : draft;
            confirmClearHistory = false;
        }

        if (historyLimitDraft is { } limit)
        {
            if (limit < 1) ImGui.TextDisabled("上限至少为 1");
            else if (ImGui.SmallButton(limit < count ? $"确认移除最早的 {count - limit} 条" : "应用"))
                ApplyHistoryLimit(limit);
            ImGui.SameLine();
            if (ImGui.SmallButton("取消##discardLimit")) historyLimitDraft = null;
            return;
        }

        if (count == 0) { confirmClearHistory = false; return; }
        ImGui.SameLine();
        if (ImGui.SmallButton("清空")) confirmClearHistory = true;
        if (!confirmClearHistory) return;
        if (ImGui.SmallButton("确认清空本角色记录"))
        {
            Save(c => c.HousingHistory.Remove(owner));
            confirmClearHistory = false;
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("取消##clearRecent")) confirmClearHistory = false;
    }

    private HousingAddress? DrawAddressHistory(float height)
    {
        var recent = RecentAddresses();
        DrawHistoryControls(recent.Length);
        return DrawAddressRows(RecentAddresses(), height, true, ref resetRecentScroll);
    }
}
