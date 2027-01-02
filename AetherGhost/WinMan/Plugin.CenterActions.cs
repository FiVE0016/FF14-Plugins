using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using static LocalToolkit.WinMan.GhostUi;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private enum ChangeKind { Enable, Disable, Install, Update, Remove }
    private sealed record ReviewItem(CenterRow Row, string? Blocked)
    {
        internal bool Selected = Blocked == null;
    }
    private sealed record CenterReview(ChangeKind Kind, ReviewItem[] Items, bool Batch = false)
    {
        internal string Name => Kind switch
        {
            ChangeKind.Enable => "启用", ChangeKind.Disable => "停用", ChangeKind.Install => "安装",
            ChangeKind.Update => "更新", _ => "卸载",
        };
        internal CenterRow[] Selected() => Items.Where(i => i.Selected && i.Blocked == null).Select(i => i.Row).ToArray();
    }

    private CenterReview? review;
    private Task<string>? centerJob;

    private void DrawPluginDetails(CenterRow row)
    {
        if (!ReferenceEquals(row, checkedRow))
        {
            if (row.Key != checkedRow?.Key) ImGui.SetScrollY(0);
            checkedRow = row;
            offerGuard = row.Offer is { } remote ? InstallerActions.Check(
                remote.Update == null ? InstallerAction.Install : InstallerAction.Update, remote) : null;
            removeGuard = row.Local == null ? null : InstallerActions.CheckUninstall(row.Local);
        }
        ImGui.PushStyleColor(ImGuiCol.Text, ToolboxUi.Accent);
        try { ImGui.TextWrapped(row.Name); }
        finally { ImGui.PopStyleColor(); }
        if (row.Id != row.Name) ImGui.TextWrapped(row.Id);
        var oldVersion = row.Offer?.Update != null && row.Local == null ? row.Plugin?.Version?.ToString() : null;
        var versions = (oldVersion == null ? "" : oldVersion + " → ") + row.Version;
        ImGui.TextWrapped($"{row.State}    {versions}" + (row.Testing ? "    测试版" : ""));
        ImGui.TextWrapped(row.Source);
        if (row.Issue != null) ImGui.TextWrapped(row.Issue);

        if (preferences != null)
        {
            var pinned = preferences.Current.FavoritePlugins?.Contains(row.Id) == true;
            if (ImGui.SmallButton(pinned ? "取消收藏" : "收藏"))
            {
                if (StoreAppearance(c =>
                {
                    if (pinned) c.FavoritePlugins.Remove(row.Id);
                    else c.FavoritePlugins.Add(row.Id);
                })) centerReset = true;
            }
            ToolboxHelp.SameLineIfFits(Em * 6);
        }
        if (ImGui.SmallButton("原版查看")) NativeCenter(row.Id);
        if (row.Id is "BossMod" or "BossModReborn")
        {
            ToolboxHelp.SameLineIfFits(Em * 5);
            if (ImGui.SmallButton("版本切换")) GoToTopic(ToolboxHelp.BossPvpTarget);
        }
        ImGui.Separator();
        ImGui.BeginDisabled(centerJob != null);
        try
        {
            if (row.Plugin is { IsLoaded: true } && centerTab is CenterTab.Local or CenterTab.Health)
            {
                if (row.Plugin.HasMainUi && ImGui.Button("打开主界面")) QueueLaunch(row.Plugin, false);
                if (row.Plugin.HasMainUi && row.Plugin.HasConfigUi) ToolboxHelp.SameLineIfFits(Em * 5.6f);
                if (row.Plugin.HasConfigUi && ImGui.Button("插件设置")) QueueLaunch(row.Plugin, true);
            }
            if (row.Local is { } local)
            {
                if (local.BlockReason == null)
                {
                    var on = row.Plugin!.IsLoaded;
                    if (ImGui.Button(on ? "停用" : "启用")) ReviewSingle(on ? ChangeKind.Disable : ChangeKind.Enable, row);
                    if (removeGuard == null) ToolboxHelp.SameLineIfFits(Em * 3.5f);
                }
                else ImGui.TextWrapped(local.BlockReason);
                if (removeGuard == null && local.BlockReason == null && ImGui.Button("卸载"))
                    ReviewSingle(ChangeKind.Remove, row);
                if (local.BlockReason == null && row.Plugin!.IsLoaded)
                {
                    ToolboxHelp.SameLineIfFits(Em * 10);
                    ImGui.TextDisabled("停用后可卸载");
                }
                if (local.BlockReason == null && removeGuard != null && !row.Plugin!.IsLoaded) ImGui.TextWrapped(removeGuard);
            }
            if (row.Offer is { } offer)
            {
                if (offerGuard == null)
                {
                    bool install = offer.Update == null;
                    if (ImGui.Button(install ? "安装" : "更新至 " + offer.Version))
                        ReviewSingle(install ? ChangeKind.Install : ChangeKind.Update, row);
                }
                else ImGui.TextWrapped(offerGuard);
            }
        }
        finally { ImGui.EndDisabled(); }
        ImGui.Separator();
        if (!string.IsNullOrWhiteSpace(row.Author)) ImGui.TextWrapped("作者  " + row.Author);
        if (!string.IsNullOrWhiteSpace(row.Summary)) ImGui.TextWrapped(row.Summary);
        if (!string.IsNullOrWhiteSpace(row.Description) && row.Description != row.Summary) ImGui.TextWrapped(row.Description);
        if (!string.IsNullOrWhiteSpace(row.Tags)) ImGui.TextWrapped("标签  " + row.Tags);
    }

    private void ReviewSingle(ChangeKind kind, CenterRow row) =>
        review = new(kind, [new(row, null)]);

    private void ReviewUpdates()
    {
        if (centerJob != null) return;
        var items = centerRows.Where(r => r.Offer?.Update != null)
            .Select(r => new ReviewItem(r, InstallerActions.Check(InstallerAction.Update, r.Offer!, batch: true))).ToArray();
        if (items.Length > 0) review = new(ChangeKind.Update, items, true);
    }

    private string? CenterBlock()
    {
        if (centerJob != null || PluginCatalog.Busy) return "正在操作插件，请稍候。";
        return ChangeBlock();
    }

    private string? ChangeBlock()
    {
        if (disposed || framework.IsFrameworkUnloading || condition[ConditionFlag.LoggingOut]) return "退出时不能操作插件。";
        if (condition[ConditionFlag.InCombat]) return "请在战斗结束后操作。";
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]) return "请在切换区域后操作。";
        return null;
    }

    private void DrawCenterReview(CenterReview plan)
    {
        ToolboxUi.Section(plan.Batch ? "选择要更新的插件" : "确认" + plan.Name);
        ImGui.TextWrapped(plan.Kind switch
        {
            ChangeKind.Install => "安装会运行插件代码，请核对来源和版本，仅安装信任的插件。",
            ChangeKind.Update => "更新会重新加载已启用的插件。请先停止自动任务，核对版本及来源。",
            ChangeKind.Remove => "将从卫月移除此插件并安排清理插件文件。保留插件配置。",
            ChangeKind.Enable => "启用将运行插件代码，并保存启用状态。请确认信任此插件。",
            _ => "停用会中断此插件正在执行的任务，并保存停用状态。配置保留。",
        });
        if (plan.Batch)
        {
            if (ImGui.SmallButton("全选可更新项")) foreach (var item in plan.Items) item.Selected = item.Blocked == null;
            ToolboxHelp.SameLineIfFits(Em * 4);
            if (ImGui.SmallButton("清空")) foreach (var item in plan.Items) item.Selected = false;
        }

        var space = Math.Max(Em * 6, ImGui.GetContentRegionAvail().Y - Em * 5);
        var visible = ImGui.BeginChild("##reviewChanges", new Vector2(0, space), true);
        try
        {
            if (visible)
            {
                for (var i = 0; i < plan.Items.Length; ++i)
                {
                    var item = plan.Items[i];
                    var row = item.Row;
                    var offer = plan.Kind is ChangeKind.Install or ChangeKind.Update ? row.Offer : null;
                    ImGui.PushID(i);
                    try
                    {
                        if (plan.Batch && item.Blocked == null)
                        {
                            ImGui.Checkbox("##include", ref item.Selected);
                            ImGui.SameLine();
                        }
                        ImGui.TextWrapped($"{row.Name}    {row.Id}");
                        var from = plan.Kind == ChangeKind.Update && row.Plugin != null ? row.Plugin.Version + " → " : "";
                        ImGui.TextWrapped($"{from}{offer?.Version ?? row.Version}    {offer?.Source ?? row.Source}");
                        if (item.Blocked != null) ImGui.TextWrapped("跳过    " + item.Blocked);
                        ImGui.Separator();
                    }
                    finally { ImGui.PopID(); }
                }
            }
        }
        finally { ImGui.EndChild(); }

        var blocked = CenterBlock();
        if (blocked != null) ImGui.TextWrapped(blocked);
        if (ImGui.Button("取消")) { review = null; return; }
        ToolboxHelp.SameLineIfFits(Em * 11);
        int count = plan.Items.Count(i => i.Selected && i.Blocked == null);
        ImGui.BeginDisabled(blocked != null || count == 0);
        try
        {
            if (ImGui.Button($"确认{plan.Name}  {count} 项") && blocked == null && count != 0)
            {
                var selected = plan.Selected();
                review = null;
                BeginCenterJob(() => plan.Kind switch
                {
                    ChangeKind.Install => InstallerActions.ExecuteAsync(InstallerAction.Install, [selected[0].Offer!]),
                    ChangeKind.Update => InstallerActions.ExecuteAsync(InstallerAction.Update,
                        selected.Select(s => s.Offer!).ToArray(), plan.Batch),
                    ChangeKind.Remove => InstallerActions.UninstallAsync(selected[0].Local!),
                    _ => PluginCatalog.SetEnabledAsync(selected[0].Local!, plan.Kind == ChangeKind.Enable),
                });
            }
        }
        finally { ImGui.EndDisabled(); }
    }

    private void BeginCenterJob(Func<Task<string>> run)
    {
        if (CenterBlock() is { } issue) { centerNotice = issue; return; }
        centerNotice = null;
        try { centerJob = run(); }
        catch (Exception ex)
        {
            centerNotice = "未能确认结果，请在原版安装器核对。";
            log.Warning("[插件中心] {Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    private void UpdatePluginCenter(bool loggingOut)
    {
        if (overlap != null)
        {
            var watching = !loggingOut && WatchingOverlaps;
            if (!watching) confirmPlugin = null;
            overlap.Tick(watching, loggingOut, ChangeBlock);
        }
        if (centerJob is { IsCompleted: true } job)
        {
            centerNotice = job.IsCompletedSuccessfully ? job.Result : "插件操作中断，请在原版安装器核对。";
            if (job.Exception is { } ex) log.Warning("[插件中心] {Error}", DiagnosticPrivacy.Error(ex.GetBaseException()));
            centerJob = null;
            centerRefreshAt = nextLauncherRefresh = 0;
            launcherIcons?.Invalidate();
        }
        if (centerLastDraw != 0 && (loggingOut || Environment.TickCount64 - centerLastDraw > 5000))
        {
            review = null;
            ForgetCatalog();
        }
    }
}
