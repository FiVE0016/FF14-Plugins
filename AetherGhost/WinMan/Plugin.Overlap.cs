using System.Numerics;
using Dalamud.Bindings.ImGui;
using static LocalToolkit.WinMan.GhostUi;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private readonly OverlapMonitor? overlap;
    private long overlapLastDraw;
    private bool WatchingOverlaps => open && !Listing && page == ToolPage.Maintenance && Selected == "重复功能" &&
        overlapLastDraw != 0 && Environment.TickCount64 - overlapLastDraw < 750;
    private int overlapFilter;
    private string overlapSearch = "";
    private bool resetOverlapScroll;
    private OverlapMonitor.Finding? confirmPlugin;
    private static readonly string[] OverlapTabs =
        ["同时开启", "条件重叠", "正常联动", "恢复记录", "待核实", "全部开关", "外部变更"];

    private static int Bucket(OverlapMonitor.Pair pair) => !pair.Verified ? 4 : (int)pair.Rule.Kind;

    private void DrawOverlaps()
    {
        var f = Em;
        overlapLastDraw = Environment.TickCount64;
        ImGui.TextUnformatted("自动检测与恢复");
        ToolboxHelp.Inline(MaintenanceHelpTopics.Overlaps);
        if (overlap == null) { ImGui.TextWrapped("正在等待插件配置服务。"); return; }

        ToolboxHelp.SameLineIfFits(5 * f);
        if (ImGui.SmallButton("重新检测")) overlap.Refresh();
        var report = overlap.Last;
        if (report != null)
        {
            ToolboxHelp.SameLineIfFits(f * 9);
            ImGui.TextDisabled(overlap.Scanning ? "正在检测…" : $"更新于 {report.CheckedAt:HH:mm:ss}");
        }
        if (overlap.Busy) ImGui.TextColored(ToolboxUi.Accent, "正在核对原值、运行状态与保存结果…");
        else if (overlap.Message is { } message)
        {
            if (ImGui.SmallButton("关闭提示##overlap")) overlap.Dismiss();
            ToolboxHelp.SameLineIfFits(8 * f);
            ImGui.TextWrapped(message);
        }
        if (report == null)
        {
            ImGui.TextWrapped("正在读取已加载插件的开关。只检查已适配的项目，不会自动更改设置。");
            return;
        }

        // Only the settings links need installed plugin handles. Do not load the installer's catalog here.
        RefreshLauncher(lastLauncherDraw = overlapLastDraw);
        if (launcherError != null) ImGui.TextWrapped(launcherError);
        if (launcherListError != null) ImGui.TextWrapped(launcherListError);
        Span<int> counts = stackalloc int[7];
        counts.Clear();
        foreach (var item in report.Rows) counts[Bucket(item)]++;
        counts[3] = report.Controls.Values.Count(c => c.Backup != null);
        counts[5] = report.Controls.Count;
        counts[6] = overlap.Changes.Count;
        for (var i = 0; i < counts.Length; ++i)
        {
            if (i == 4 && counts[i] == 0 && overlapFilter != i) continue;
            var label = OverlapTabs[i] + " " + counts[i];
            if (i != 0) ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(label).X + 2 * ImGui.GetStyle().FramePadding.X);
            if (ToolboxUi.Tab(label, overlapFilter == i))
            {
                overlapFilter = i;
                confirmPlugin = null;
                resetOverlapScroll = true;
            }
        }
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##featureSearch", "搜索功能、插件名或开关键名", ref overlapSearch, 80))
        {
            confirmPlugin = null;
            resetOverlapScroll = true;
        }
        ImGui.TextWrapped(overlapFilter switch
        {
            0 => "两边均已开启。建议仅供参考，可分别关闭任一侧。整插件停用在「全部开关」。",
            1 => "仅在特定职业、地图或操作中重叠。关闭会影响该功能的其他场景。",
            2 => "这些插件各有分工，建议保留。关闭依赖可能让其他功能不可用。",
            3 => "只还原本页关闭过的项目。若已在别处恢复，可核实后移除记录。",
            4 => "两侧配置有交集，当前无法核实部分开关。仅允许修改已核实的一侧。",
            5 => "按插件查看所有已适配的开关，包括另一侧已关闭的项目。整插件停用会中断它的其他功能。",
            _ => "本次加载以来在本页操作之外检测到的最近 50 条变化。只记录观察到的状态，不自动改回。",
        });
        if (report.Unreadable.Length != 0)
            ImGui.TextWrapped("有开关或记录无法读取，请核对 " + string.Join("、", report.Unreadable));
        var reason = overlap.Busy ? "正在处理" : CenterBlock();
        if (reason != null && !overlap.Busy) ImGui.TextWrapped(reason);
        if (confirmPlugin is { } confirm)
        {
            bool current = report.Controls.GetValueOrDefault(confirm.Key) == confirm;
            var caption = confirm.Backup == null ? "停用" : "恢复";
            ImGui.TextColored(ToolboxUi.Accent, $"确认{caption}整个 {confirm.Owner}？");
            ImGui.TextWrapped(!current ? "状态已变化，请取消后重新检查。" :
                confirm.Backup == null ? "将中断该插件全部任务，依赖它的其他功能也会停止。会保留配置和恢复记录。" :
                "将重新加载该插件，并启用原有启动设置。");
            if (ImGui.Button("取消##whole")) confirmPlugin = null;
            ToolboxHelp.SameLineIfFits(f * 8);
            ImGui.BeginDisabled(!current || reason != null);
            try
            {
                if (ImGui.Button("确认" + caption + "##whole") && current && reason == null)
                {
                    overlap.Request(confirm);
                    confirmPlugin = null;
                }
            }
            finally { ImGui.EndDisabled(); }
            return;
        }
        var draw = ImGui.BeginChild("##overlapList", new Vector2(0, Math.Max(f * 9, ImGui.GetContentRegionAvail().Y)), false);
        try
        {
            if (!draw) return;
            if (resetOverlapScroll) { ImGui.SetScrollY(0); resetOverlapScroll = false; }
            var term = overlapSearch.Trim();
            bool Match(string value) => value.Contains(term, StringComparison.OrdinalIgnoreCase);
            var found = false;
            if (overlapFilter == 6)
            {
                if (overlap.Changes.Count > 0 && ImGui.SmallButton("清空变更提示")) overlap.ClearChanges();
                foreach (var change in overlap.Changes)
                {
                    var label = OverlapRule.Label(OverlapRule.Owner(change.Key));
                    if (!(Match(change.Title) || Match(change.Key) || Match(label) || Match(change.Detail))) continue;
                    found = true;
                    ImGui.TextWrapped($"{change.Time:HH:mm:ss}   {label} · {change.Title}   {change.Detail}");
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(change.Key);
                }
            }
            else if (overlapFilter is 3 or 5)
            {
                foreach (var item in report.Controls.Values.OrderBy(c => c.Owner, StringComparer.Ordinal)
                             .ThenByDescending(c => c.Whole).ThenBy(c => c.Title, StringComparer.Ordinal))
                {
                    if (overlapFilter == 3 && item.Backup == null) continue;
                    if (!(Match(item.Title) || Match(item.Key) || Match(OverlapRule.Label(item.Owner)))) continue;
                    found = true;
                    DrawSwitch(item, reason, true);
                    ImGui.Separator();
                }
            }
            else foreach (var item in report.Rows)
            {
                if (Bucket(item) != overlapFilter) continue;
                var rule = item.Rule;
                if (!(Match(rule.Title) || Match(rule.Target) || Match(rule.Keep) ||
                    Match(rule.Left) || Match(rule.Right) || Match(rule.Reason))) continue;
                found = true;
                ImGui.PushID(rule.Target + "/" + rule.Keep);
                try
                {
                    ImGui.Spacing();
                    ImGui.TextColored(ToolboxUi.Accent, rule.Title);
                    if (rule.Kind != OverlapKind.Linked)
                    {
                        ToolboxHelp.SameLineIfFits(f * 14);
                        ImGui.TextColored(ToolboxUi.Accent, "建议保留 " + rule.Right);
                    }
                    ImGui.TextWrapped(rule.Reason);
                    if (item.Suspended) ImGui.TextWrapped("QST 16 当前缺少原版 BossMod 或 MTR，或 BMR 未停用。");
                    DrawSwitch(item.Left, reason, false);
                    DrawSwitch(item.Right, reason, false);
                    ImGui.Separator();
                }
                finally { ImGui.PopID(); }
            }
            if (!found) ImGui.TextDisabled(term.Length != 0 ? "没有匹配结果" : "此分类暂无项目");
        }
        finally { ImGui.EndChild(); }
    }

    private static HelpTopic? LocalOption(string key) => key switch
    {
        "LocalToolkit.PveAutoAttack" => ToolboxHelp.PveAutoAttack,
        "LocalToolkit.AutoTankStanceOnDutyEntry" => ToolboxHelp.TankStance,
        "LocalToolkit.AutoSprint" => ToolboxHelp.Sprint,
        "LocalToolkit.AutoBestGearset" => MaintenanceHelpTopics.BestGearset,
        "LocalToolkit.PreventIdleLogout" => MaintenanceHelpTopics.Idle,
        "LocalToolkit.SkipStartupScreens" => MaintenanceHelpTopics.Session,
        "LocalToolkit.SkipExitCountdown" => MaintenanceHelpTopics.ExitCountdown,
        "LocalToolkit.AutoStoreGlamourOutfits" => MaintenanceHelpTopics.Dresser,
        "LocalToolkit.AutoStoreCabinetItems" => MaintenanceHelpTopics.Cabinet,
        "LocalToolkit.AllianceHealing" => ToolboxHelp.AllianceHealing,
        "Navex.ShowWaypoints" or "Navex.EnableDTR" => ToolboxHelp.Navigation,
        _ => null,
    };

    private void DrawSwitch(OverlapMonitor.Finding item, string? reason, bool title)
    {
        var name = OverlapRule.Label(item.Owner);
        ImGui.PushID(item.Key);
        try
        {
            var state = item.Current == null ? "未读取" : item.Current == true ? "已开启" : "已关闭";
            var text = title || item.Whole || item.Key is "Dredgen.Radar" or "Questionable.ConfigureTextAdvance"
                ? $"{name} · {item.Title}" : name;
            ImGui.TextWrapped($"{text}    {state}" + (item.Verified ? "" : "（待核实）"));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(item.Key);
            if (item.Backup is { } backup)
            {
                ImGui.TextWrapped($"{backup.SavedUtc.ToLocalTime():MM-dd HH:mm}   原值为开启" +
                    (item.Current == true ? "，检测到当前已开启。" : "。"));
                if (!item.CanChange) ImGui.TextWrapped("请核对安装版本、配置档、运行状态和分项原值。记录已保留。");
            }
            if (item.CanChange)
            {
                var caption = item.Backup != null ? item.Current == true ? "核实并移除记录" : "恢复 " + name + (item.Whole ? " 插件" : " 此项") :
                    item.Whole ? "停用整个 " + name : "关闭 " + name + " 此项";
                if (item.Backup == null) ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(caption).X + Em * 2);
                ImGui.BeginDisabled(reason != null);
                try
                {
                    if (ImGui.Button(caption) && reason == null)
                    {
                        if (item.Whole && (item.Backup == null || item.Current == false)) confirmPlugin = item;
                        else overlap!.Request(item);
                    }
                }
                finally { ImGui.EndDisabled(); }
            }
            else if (item.Backup == null && item.Current != false)
            {
                ToolboxHelp.SameLineIfFits(Em * 8);
                ImGui.TextDisabled(item.Whole ? "由卫月管理" : "暂不可修改");
            }
            if (LocalOption(item.Key) is { } topic)
            {
                ToolboxHelp.SameLineIfFits(Em * 6);
                if (ImGui.SmallButton("查看设置")) GoToTopic(topic);
            }
            else if (item.Owner != "LocalToolkit" && launcherListError == null &&
                launcherEntries.FirstOrDefault(r => r.Key.Internal == item.Owner) is { Settings: true } entry)
            {
                ToolboxHelp.SameLineIfFits(Em * 6);
                if (ImGui.SmallButton("插件设置")) QueueLaunch(entry.Plugin, true);
            }
        }
        finally { ImGui.PopID(); }
    }
}
