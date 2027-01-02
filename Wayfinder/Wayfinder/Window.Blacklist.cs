using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Wayfinder;

public sealed partial class Plugin
{
    private CatalogFilter? blacklistView;
    private CatalogFilter BlacklistView => blacklistView ??= new();
    private (uint Id, string Name, string State)[] blacklistRows = [];
    private IReadOnlyCollection<uint>? displayedBlacklist;

    // Keep the row's normal text height so both the catalogue and the
    // prerequisite tree can retain their fixed clipping and paging pitch.
    private static Vector2 BlacklistRowSize(float height = 0)
    {
        var style = ImGui.GetStyle();
        var button = ImGui.CalcTextSize("加入黑名单").X + 2 * style.FramePadding.X;
        return new(Math.Max(1, ImGui.GetContentRegionAvail().X - button - style.ItemSpacing.X), height);
    }

    private void BlacklistButton(uint id, bool inline = true)
    {
        var listed = IsBlacklisted(id);
        if (inline) ImGui.SameLine();
        if (listed) ImGui.PushStyleColor(ImGuiCol.Text, Violet);
        try
        {
            if (ImGui.SmallButton(listed ? "移出黑名单###blacklist" : "加入黑名单###blacklist"))
            {
                SetBlacklisted(id, !listed);
                if (blacklistView != null) blacklistView.Dirty = true;
            }
        }
        finally { if (listed) ImGui.PopStyleColor(); }
        if (ImGui.IsItemHovered())
        {
            var name = catalog?.Ready == true ? catalog.Find(id)?.Name : null;
            name ??= journal.FirstOrDefault(q => q.Id == id)?.Name;
            var label = name == null ? $"任务 #{id}" : $"「{name}」#{id}";
            WrappedTip(saveIssue.Length > 0 ? saveIssue : listed ? $"移出{label}，允许今后自动执行。" :
                $"所有角色都将跳过{label}。如正在执行该任务，会停止处理并保留游戏进度。");
        }
    }

    private void BlacklistPage(float em)
    {
        var view = BlacklistView;
        if (view.Details.TryPeek(out var selectedId) && catalog.Ready && catalog.Find(selectedId) is { } item)
        {
            DrawQuestDetails(view, item, em);
            return;
        }

        var ids = BlacklistedIds;
        Section($"任务黑名单 · {ids.Count:N0} 项", "在「全部任务」「当前地图」或「已接任务」中点击「加入黑名单」。按任务编号保存，本地所有角色共用。已接任务保留在游戏日志中，仍可手动完成。");
        ImGui.TextWrapped("所有角色均跳过这些任务，无论是否已接取。");
        if (saveIssue.Length != 0) ImGui.TextColored(Warning, saveIssue);
        if (ids.Count == 0)
        {
            ImGui.TextDisabled("暂无任务。可在「全部任务」中添加。");
            if (ImGui.Button("前往全部任务")) { allView.Restart(); page = View.All; }
            return;
        }

        // Render a snapshot. Removing a quest must never mutate an enumerator
        // or change the number of rows midway through a clipped pass.
        if (view.Dirty || view.Version != catalog.Version || !ReferenceEquals(ids, displayedBlacklist))
        {
            var search = view.Text.Trim().TrimStart('#');
            var rows = new List<(uint, string, string)>();
            foreach (var id in ids.Order())
            {
                var quest = catalog.Ready ? catalog.Find(id) : null;
                var active = quest == null ? journal.FirstOrDefault(q => q.Id == id) : null;
                var name = quest?.Name ?? active?.Name ?? "任务名待核实";
                if (search.Length != 0 && !id.ToString().Contains(search) &&
                    !name.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                rows.Add((id, name, quest != null ? QuestScope.Label(quest.Status) : active != null ? "进行中" : "待核实"));
            }
            blacklistRows = rows.ToArray();
            displayedBlacklist = ids;
            view.Version = catalog.Version;
            view.Dirty = false;
        }
        if (blacklistRows.Length == 0) { ImGui.TextDisabled("没有符合条件的任务。"); return; }
        var visible = ImGui.BeginChild("##blacklistedRows", Vector2.Zero, false);
        try
        {
            if (!visible) return;
            if (view.ResetScroll) { ImGui.SetScrollY(0); view.ResetScroll = false; }
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(blacklistRows.Length, -1);
                while (clipper.Step())
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; ++i)
                    {
                        var (id, name, state) = blacklistRows[i];
                        ImGui.PushID((int)id);
                        try
                        {
                            if (ImGui.Selectable($"{name}###entry", false, ImGuiSelectableFlags.None, BlacklistRowSize()) &&
                                catalog.Ready && catalog.Find(id) != null) view.Details.Push(id);
                            if (ImGui.IsItemHovered()) WrappedTip($"{name}  ·  #{id}  ·  {state}");
                            BlacklistButton(id);
                            ImGui.TextColored(Quiet, $"#{id}  ·  {state}");
                        }
                        finally { ImGui.PopID(); }
                    }
            }
            finally { clipper.Destroy(); }
        }
        finally { ImGui.EndChild(); }
    }
}
