using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Wayfinder;

public sealed partial class Plugin
{
    private const string RecordsTitle = "执行记录###Wayfinder.Records";
    private bool recordsOpen, focusRecords, recordsExpanded, restoreRecords;
    private Vector2 recordsPosition, recordsSize;
    private string[]? displayedRecords;
    private uint recordQuest;
    private byte? recordStep;
    private string? recordIssue, recordTitle, recordBasis;
    private readonly record struct RecordPath(string Stage, string Next);

    private void ResetRecord()
    {
        recordQuest = 0;
        recordStep = null;
        recordIssue = recordTitle = recordBasis = null;
    }

    // Capture the actual choice at the time of the event. A preview of another
    // quest, or the next item in a batch, must not inherit its predecessor's failure.
    private string UpdateRecord(uint id, string? issue)
    {
        var issuer = MapActive && !BatchActive && seeking?.Id == id ? seeking : null;
        var item = issuer == null && selected?.Id == id ? selected : null;
        var changed = id != recordQuest || item != null && recordStep != item.Sequence;
        if (changed || !Executing) ResetRecord();
        recordQuest = id;
        if (id == 0 || !Executing) return "";
        recordStep = item?.Sequence ?? recordStep;
        recordIssue = issue ?? recordIssue;
        var quest = issuer?.Name ?? item?.Name;
        if (quest == null) return "";
        var trip = issuer != null ? mapSpatial : passage as SpatialTrip;
        var target = trip?.WalkInTarget ?? trip?.Npc?.Actor ?? trip?.Target ??
            (issuer == null && run.QuestId == id ? run.Locked : null);
        if (target == null && recovery.Pending && recordTitle != null) return "";
        var action = issuer != null ? $"接取 · {issuer.IssuerName}" :
            target == null ? "核对任务目标" :
            target.EventItemId != 0 ? $"使用任务道具 · {target.Name}" :
            target.Emote is { } emote ? $"{emote.Name} · {target.Name}" :
            $"{Kind(target.Kind)} · {target.Name}";
        recordTitle = $"「{quest}」 {action}";
        recordBasis = target?.Evidence ?? issuer?.Reason;
        return changed && !lastEvent.Contains(quest, StringComparison.Ordinal) ? $"「{quest}」 " : "";
    }

    // Navigation and interaction are separate observations. Reaching a pad,
    // an NPC's interaction range or a dialogue window does not establish entry.
    private RecordPath RecordProgress()
    {
        if (recovery.Pending) return new("复核中", "核对任务进度和当前位置，再选择路线或操作。");
        var trip = MapActive && !BatchActive ? mapSpatial : passage as SpatialTrip;
        if (trip?.WalkInTarget != null)
            return trip.Landing ? new("复核交互位置", "核对现场对象和任务进度。") :
                new("步行接近目标", "沿可走路线接近，核对视线和交互距离。");
        if (trip?.Npc is { WalkIn: true } plan)
            return plan.Floor == null ? new("查找开阔落点", "确认地面支撑和上方净空。") :
                trip.Landing ? new("确认着陆", "下马后步行接近原目标。") :
                new("飞往开阔落点", "确认着陆后下马，继续步行。");
        if (passage != null || mapSpatial != null || mapRoute || pathfinderTrip != null)
            return new(StatusLabel, "抵达后核对任务进度和现场对象。");
        if (dialog.Active && dialog.ReadingPage)
            return new("阅读任务对白", "等待翻页，再核对任务进度。");
        if (MapActive && !BatchActive) return new(MapPhase, "核对发放人和任务登记状态。");
        return run.State switch
        {
            Journey.Verifying => new("核对回执", "等待游戏确认任务进度。"),
            Journey.WaitingForUi => new("等待界面恢复", "界面恢复后重新核对当前步骤。"),
            Journey.SceneLoad => new("等待场景载入", "核对所在地图和任务目标。"),
            Journey.Travelling => new("前往目标", "到达后核对当前任务要求。"),
            Journey.AwaitProgress => new("核对当前步骤", "检查任务进度是否变化。"),
            _ => new(StatusLabel, "核对任务要求与可用目标。")
        };
    }

    private void RecordOverview()
    {
        if (!Executing || recordTitle == null || recordQuest != RecoveryKey.Quest ||
            BatchActive && batch is not { Launched: true }) return;
        var progress = RecordProgress();
        ImGui.TextColored(Violet, recordTitle);
        if (!string.IsNullOrWhiteSpace(recordBasis)) ImGui.TextColored(Quiet, $"依据　{recordBasis}");
        ImGui.TextUnformatted($"当前　{progress.Stage}");
        if (recordIssue != null) ImGui.TextColored(Warning, $"上次受阻　{recordIssue}");
        ImGui.TextUnformatted($"下一步　{progress.Next}");
        ImGui.Separator();
    }

    private View pageBeforeRecords;
    private bool ShowingRecords => options.SeparateRecordsWindow ? recordsOpen : open && page == View.Records;

    private string RecordsHint => options.SeparateRecordsWindow
        ? (alias ? "切换独立执行记录窗口  /wf records" : "切换独立执行记录窗口  /wayfinder records")
        : ShowingRecords ? "返回之前的页面"
        : (alias ? "查看执行记录  /wf records" : "查看执行记录  /wayfinder records");

    private void OpenRecordsPage()
    {
        if (page != View.Records) pageBeforeRecords = page;
        page = View.Records;
        open = true;
    }

    private void ToggleRecords()
    {
        if (!options.SeparateRecordsWindow)
        {
            if (ShowingRecords) page = pageBeforeRecords;
            else OpenRecordsPage();
            return;
        }

        recordsOpen = !recordsOpen;
        focusRecords = recordsOpen;
        if (!recordsOpen) RestoreRecords();
    }

    private void SetSeparateRecordsWindow(bool separate)
    {
        if (options.SeparateRecordsWindow == separate) return;
        var updated = options.Copy();
        updated.SeparateRecordsWindow = separate;
        // Only the presentation changes. Never reset a running quest or its event history.
        if (!Persist(updated)) return;
        if (page == View.Records) page = pageBeforeRecords;
        recordsOpen = focusRecords = false;
        RestoreRecords();
    }

    private void RestoreRecords()
    {
        if (!recordsExpanded) return;
        recordsExpanded = false;
        restoreRecords = true;
    }

    private bool DrawRecords(float em)
    {
        var window = CatalogFixed | ImGuiWindowFlags.NoCollapse;
        if (recordsExpanded)
        {
            var viewport = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(viewport.WorkPos);
            ImGui.SetNextWindowSize(viewport.WorkSize);
            window |= ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoSavedSettings;
        }
        else
        {
            if (restoreRecords)
            {
                ImGui.SetNextWindowPos(recordsPosition);
                ImGui.SetNextWindowSize(recordsSize);
                restoreRecords = false;
            }
            else ImGui.SetNextWindowSize(new Vector2(25, 20) * em, ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSizeConstraints(new Vector2(16, 10) * em, new Vector2(float.MaxValue));
        }
        if (focusRecords) { ImGui.SetNextWindowFocus(); focusRecords = false; }
        var visible = ImGui.Begin(RecordsTitle, ref recordsOpen, window);
        bool owned;
        try
        {
            if (visible && recordsOpen) RecordBody(em);
        }
        finally { owned = FinishWindow(); }
        if (!recordsOpen) RestoreRecords();
        return owned;
    }

    private void RecordBody(float em)
    {
        var width = ImGui.GetContentRegionAvail().X;
        var toggle = 4 * em;
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Executing ? Violet : Quiet, StatusLabel);
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - toggle));
        if (ImGui.Button(recordsExpanded ? "还原" : "铺满", new Vector2(toggle, 0)))
        {
            if (recordsExpanded) RestoreRecords();
            else
            {
                recordsPosition = ImGui.GetWindowPos();
                recordsSize = ImGui.GetWindowSize();
                recordsExpanded = true;
            }
        }

        var footer = Executing ? ImGui.GetStyle().ItemSpacing.Y + 2.1f * em : 0;
        var visible = ImGui.BeginChild("##events", new Vector2(0, Math.Max(1, ImGui.GetContentRegionAvail().Y - footer)), true);
        try
        {
            if (visible) EventList();
        }
        finally { ImGui.EndChild(); }
        if (Executing) StopButton(em, width);
    }

    private void EventList()
    {
        if (history.Count == 0)
        {
            ImGui.TextDisabled("暂无执行记录");
            ImGui.TextWrapped("开始任务后，最近的进度会显示在这里。");
            return;
        }
        var entries = displayedRecords ??= history.ToArray();
        ImGui.PushTextWrapPos(0);
        try
        {
            RecordOverview();
            for (var i = entries.Length - 1; i >= 0; i--)
            {
                if (i != entries.Length - 1) ImGui.Separator();
                var line = entries[i];
                if (line.Length > 11 && line.AsSpan(8, 3).SequenceEqual("   "))
                {
                    ImGui.TextColored(i == entries.Length - 1 ? Violet : Quiet, line[..8]);
                    ImGui.SameLine();
                    ImGui.TextUnformatted(line[11..]);
                }
                else ImGui.TextUnformatted(line);
            }
        }
        finally { ImGui.PopTextWrapPos(); }
    }
}
