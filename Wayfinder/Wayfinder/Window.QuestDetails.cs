using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Wayfinder;

public sealed partial class Plugin
{
    private static Vector4 QuestColor(QuestStatus status) => status switch
    {
        QuestStatus.Completed => Teal, QuestStatus.Active => Violet,
        QuestStatus.Confirmed => new(.53f, .89f, .65f, 1), QuestStatus.Estimated => new(.98f, .84f, .48f, 1),
        QuestStatus.SwitchJob => new(.49f, .79f, 1, 1), QuestStatus.Prerequisite => new(.94f, .73f, .57f, 1),
        QuestStatus.Level or QuestStatus.Locked => Warning, QuestStatus.Pending => Quiet,
        _ => new(.61f, .6f, .68f, 1),
    };

    private static string ExpansionName(uint id) => id switch
    {
        0 => "2.0 重生之境", 1 => "3.0 苍穹之禁城", 2 => "4.0 红莲之狂潮",
        3 => "5.0 暗影之逆焰", 4 => "6.0 晓月之终途", 5 => "7.0 金曦之遗辉",
        _ => $"资料片 {id}",
    };

    private string SelectedScope(CatalogFilter view) => string.Join(" · ", new[]
    {
        view.Expansion is { } pack ? ExpansionName(pack) : "",
        view.Area == 0 ? "" : Region(view.Area), view.Group,
    }.Where(part => part.Length != 0));

    private void DrawQuestStatistics(CatalogFilter view, bool local, float em)
    {
        if (ImGui.Button("返回列表")) view.Statistics = false;
        if (view.Restricted)
        {
            ImGui.SameLine();
            if (ImGui.Button("清除范围"))
            {
                view.Expansion = null;
                view.Area = 0;
                view.Group = "";
                view.Restart();
            }
        }
        if (ImGui.BeginChild("##statistics", Vector2.Zero, false))
        {
            try
            {
                ImGui.TextWrapped(view.Restricted ? $"当前范围 · {SelectedScope(view)}" :
                    local ? "按当前地图统计" : "按当前角色统计");
                void Tab(int index, string label)
                {
                    if (view.Tab != index) ImGui.PushStyleColor(ImGuiCol.Text, Quiet);
                    var clicked = ImGui.Button(label);
                    if (view.Tab != index) ImGui.PopStyleColor();
                    if (clicked && view.Tab != index) { view.Tab = index; view.StatsVersion = -1; }
                }
                Tab(0, "资料片");
                if (!local) { ImGui.SameLine(); Tab(1, "地图"); }
                ImGui.SameLine();
                Tab(2, "分类");
                if (mapResult is { } report && report.Owner == catalogOwner)
                {
                    if (ImGui.GetContentRegionAvail().X > 24 * em) ImGui.SameLine();
                    Tab(3, "清图结果");
                    if (view.Tab == 3)
                    {
                        ImGui.TextWrapped(report.Title);
                        foreach (var service in report.Services) ImGui.TextWrapped(service);
                        ImGui.TextDisabled("本轮结束时的未完成项");
                        foreach (var (id, text) in report.Remaining)
                        {
                            if (ImGui.Selectable($"{text}###result{id}", false, ImGuiSelectableFlags.None, BlacklistRowSize()))
                                view.Details.Push(id);
                            if (ImGui.IsItemHovered()) ImGui.SetTooltip(text);
                            ImGui.PushID((int)id);
                            try { BlacklistButton(id); }
                            finally { ImGui.PopID(); }
                        }
                        return;
                    }
                }
                if (view.StatsVersion != view.Version)
                {
                    // Keep the other two filters, so a selection can be changed
                    // without first clearing the current value of this dimension.
                    var scope = view.Source.Where(q =>
                        (view.Tab == 0 || view.Expansion == null || q.Expansion == view.Expansion) &&
                        (view.Tab == 1 || view.Area == 0 || q.Territory == view.Area) &&
                        (view.Tab == 2 || view.Group == "" || q.Category == view.Group));
                    view.Stats = view.Tab switch
                    {
                        0 => scope.GroupBy(q => q.Expansion).OrderBy(g => g.Key)
                            .Select(g => (g.Key, ExpansionName(g.Key), QuestScope.Count(g))).ToArray(),
                        1 => scope.GroupBy(q => q.Territory).OrderBy(g => Region(g.Key))
                            .Select(g => ((uint)g.Key, Region(g.Key), QuestScope.Count(g))).ToArray(),
                        _ => scope.GroupBy(q => q.Category).OrderBy(g => g.Key)
                            .Select((g, i) => ((uint)i, g.Key, QuestScope.Count(g))).ToArray(),
                    };
                    view.StatsVersion = view.Version;
                }
                ImGui.TextWrapped("点一行查看任务。搜索和状态筛选不改变完成率。");
                foreach (var (key, name, count) in view.Stats)
                {
                    var percent = count.Total == 0 ? "—" : $"{(float)count.Done / count.Total:P1}";
                    var text = $"{count.Done:N0}/{count.Total:N0}  {percent}  ·  {name}";
                    if (ImGui.Selectable($"{text}###scope{key}"))
                    {
                        if (view.Tab == 0) view.Expansion = key;
                        else if (view.Tab == 1) view.Area = (ushort)key;
                        else view.Group = name;
                        view.Restart();
                    }
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{text}\n进行中 {count.Active} · 确认可接 {count.Confirmed} · 预计可接 {count.Estimated}\n可切职业 {count.Switchable} · 待核实 {count.Pending} · 不计入总数 {count.Excluded}");
                }
            }
            finally { ImGui.EndChild(); }
        }
        else ImGui.EndChild();
    }

    private void DrawDutyDetails(CatalogFilter view, uint id)
    {
        if (ImGui.Button("返回列表")) { view.Details.Pop(); return; }
        ImGui.SameLine();
        ImGui.TextColored(Teal, "副本解锁 · 现场入口");
        var visible = ImGui.BeginChild("##dutyDetails", Vector2.Zero, false);
        try
        {
            if (!visible) return;
            if (!Executing && hintUntil > Environment.TickCount64) ImGui.TextWrapped(hint);
            var item = catalog.DutyOffers.FirstOrDefault(q => q.Id == id);
            if (item == null || !catalog.TryDutyOffer(item, out var service))
            {
                ImGui.TextWrapped(dutyVisit?.Offer.Item.Id == id ? mapStatus :
                    "当前没有可核实的现场入口。对话或转场期间标记可能暂时隐藏。");
                return;
            }
            ImGui.TextWrapped($"{Region(item.Territory)} · {item.IssuerName}");
            ImGui.TextWrapped("这个入口独立于普通任务，不影响完成率。到场后只处理游戏实际列出且尚未解锁的可选项，不会报名。");
            ImGui.BeginDisabled(Executing);
            try
            {
                if (ImGui.Button("仅前往解锁地点")) StartDuty(item, true);
                if (options.AutoUnlockDuties)
                {
                    if (ImGui.Button("前往并解锁副本")) StartDuty(item, false);
                }
                else
                {
                    ImGui.TextWrapped("开启「自动处理副本解锁菜单」后，清图也会处理这类入口。");
                    if (ImGui.Button("前往设置")) page = View.Settings;
                }
            }
            finally { ImGui.EndDisabled(); }
            ImGui.Separator();
            ImGui.TextWrapped("尚未解锁的关联副本 · 是否可开放以现场菜单为准");
            foreach (var choice in service.Choices)
                ImGui.TextWrapped("· " + choice.Duty);
        }
        finally { ImGui.EndChild(); }
    }

    private (int Version, uint Id, long Until, string? Issue) gearPreview;
    private string? PreviewQuestGear(CatalogQuest step)
    {
        var now = Environment.TickCount64;
        if (gearPreview.Version != catalog.Version || gearPreview.Id != step.Id || now >= gearPreview.Until)
            gearPreview = (catalog.Version, step.Id, now + 750, QuestGearIssue(step.EligibleJobs));
        return gearPreview.Issue;
    }

    private void DrawQuestDetails(CatalogFilter view, CatalogQuest item, float em)
    {
        if (ImGui.Button(view.Details.Count > 1 ? "返回上级" : view.Statistics ? "返回统计" : "返回列表"))
        { view.Details.Pop(); return; }
        ImGui.SameLine();
        ImGui.TextColored(QuestColor(item.Status), $"{QuestScope.Label(item.Status)} · Lv.{item.Level}");
        var visible = ImGui.BeginChild($"##details{item.Id}", Vector2.Zero, false);
        try
        {
            if (!visible) return;
            ImGui.TextWrapped($"{item.Name}  #{item.Id}");
            BlacklistButton(item.Id, false);
            var listed = IsBlacklisted(item.Id);
            if (listed) ImGui.TextWrapped(BlacklistHint);
            ImGui.TextWrapped($"{ExpansionName(item.Expansion)} · {item.Category}\n{Region(item.Territory)} · {item.IssuerName}");
            if (item.Reason.Length != 0) ImGui.TextWrapped(item.Reason);
            if (item.JobDetail.Length != 0 && (item.JobDetail.Length < 64 || ImGui.TreeNode("职业与等级")))
            {
                ImGui.TextWrapped(item.JobDetail);
                if (item.JobDetail.Length >= 64) ImGui.TreePop();
            }
            if (!Executing && hintUntil > Environment.TickCount64) ImGui.TextWrapped(hint);
            if (!listed && item.WeaponTask && options.SkipWeaponQuests)
                ImGui.TextWrapped("自动执行已跳过发光武器任务，仍可查看路线。");
            var path = catalog.Plan(item.Id, false, true);
            var step = path.Next;
            if (step != null && !item.Completed && !listed && !IsBlacklisted(step.Id))
            {
                ImGui.Separator();
                ImGui.TextWrapped($"下一步 · {path.Reason}（{Region(step.Territory)}）");
                if (step.Id != item.Id)
                {
                    if (ImGui.Button("查看前置任务")) view.Details.Push(step.Id);
                    ImGui.PushID((int)step.Id);
                    try { BlacklistButton(step.Id); }
                    finally { ImGui.PopID(); }
                }
                var maySwitch = step.Status == QuestStatus.SwitchJob;
                var blocked = !options.CrossZones && !step.Accepted && step.Territory != catalogArea;
                if (blocked) ImGui.TextWrapped("前往接取地需先开启自动换区。");
                ImGui.BeginDisabled(Executing || blocked || IsBlacklisted(step.Id));
                try
                {
                    var guide = step.Accepted ? "仅带路到当前目标" : step.Id == item.Id ? "仅前往发放人" : "前往最早可接取的前置任务";
                    if (ImGui.Button(guide)) StartGoal(item, true);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("只带路，不切职业、不接任务。");
                    string? issue = null;
                    if (maySwitch)
                    {
                        issue = !options.QuestJobSwitch ? "可手动换职，或在设置中开启「任务需要时自动切换职业」。" :
                            Executing ? null : PreviewQuestGear(step);
                        if (issue != null) ImGui.TextWrapped(issue);
                        if (!options.QuestJobSwitch && ImGui.Button("前往设置")) page = View.Settings;
                        ImGui.BeginDisabled(issue != null);
                        if (ImGui.Button("切换职业并前往")) StartGoal(item, true, true);
                        ImGui.EndDisabled();
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip("使用已保存的套装，抵达后保留该职业，交由你接取。");
                    }
                    var skipped = options.SkipWeaponQuests && (item.WeaponTask || step.WeaponTask);
                    if (skipped) ImGui.TextWrapped(WeaponHint);
                    ImGui.BeginDisabled(skipped || issue != null);
                    if (ImGui.Button(step.Id == item.Id ? item.Accepted ? "继续执行任务" : "接取并执行任务" :
                        "自动完成前置并继续目标任务")) StartGoal(item, false);
                    ImGui.EndDisabled();
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("按任务日志逐项核对，抵达后只接取现场已确认的任务。正常结束后恢复原套装。");
                }
                finally { ImGui.EndDisabled(); }
            }
            else if (!listed && !item.Completed) ImGui.TextWrapped(path.Reason);
            ImGui.Separator();
            if (path.Rows.Count <= 1) { ImGui.TextDisabled("没有列出的前置任务。"); return; }
            ImGui.TextWrapped($"前置任务 · {path.Rows.Count - 1} 项记录。点名称查看详情。");
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(path.Rows.Count - 1, ImGui.GetTextLineHeightWithSpacing() * 2);
                while (clipper.Step())
                    for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    {
                        var row = path.Rows[i + 1];
                        var prefix = row.Depth > 5 ? $"{row.Depth} 层 " : new string('　', row.Depth - 1) + "└ ";
                        ImGui.PushStyleColor(ImGuiCol.Text, row.Satisfied ? Teal : row.Id == step?.Id ? Gold : Violet);
                        try
                        {
                            if (ImGui.Selectable($"{prefix}{row.Name}###branch{i}", false, ImGuiSelectableFlags.None,
                                BlacklistRowSize()) && catalog.Find(row.Id) != null && !view.Details.Contains(row.Id))
                                view.Details.Push(row.Id);
                        }
                        finally { ImGui.PopStyleColor(); }
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"#{row.Id} {row.Name}\n{row.Detail}");
                        ImGui.PushID($"##branch{i}-{row.Id}");
                        try { BlacklistButton(row.Id); }
                        finally { ImGui.PopID(); }
                        ImGui.TextColored(Quiet, row.Detail);
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(row.Detail);
                    }
            }
            finally { clipper.Destroy(); }
        }
        finally { ImGui.EndChild(); }
    }
}
