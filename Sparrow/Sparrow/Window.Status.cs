using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace Sparrow;

public sealed partial class Plugin
{
    private void Footer(SuiteUi.Layout layout, float em, bool wide)
    {
        var draw = ImGui.GetWindowDrawList();
        var footer = SuiteUi.DrawFooter(layout, em, EdgeInk);
        var middle = footer.Mid;
        var right = footer.Right;
        var status = message;
        var detail = "";
        bool warn = false;
        if (panel == Panel.Review)
        {
            status = reading != null ? "正在读取本机记录…" : settings.RecordRoutes ? "只读回放" : "只读回放 · 记录已关闭";
            if (replay is { } tape)
            {
                int last = tape.Find(replayIndex,-1,false);
                if (last >= 0)
                {
                    var entry = tape.Frames[last];
                    status = $"{entry.Ms/1000f:F2} 秒 · {entry.Event}";
                    warn = entry.Alert;
                }
                detail = $"{replayIndex + 1} / {tape.Frames.Length} 帧";
            }
            if ((archive?.Error ?? recorderWarning) is { } warning) { status = warning; warn = true; }
        }
        else if (panel == Panel.Navigation)
        {
            if (route != null)
            {
                var estimate = remaining.Estimate(preview ? 0 : speed);
                var metric = remaining.Planned ? "余程" : "直距";
                detail = $"{metric} {remaining.Meters:F1} 米";
                if (estimate != "—") detail += "   ·   预计 " + estimate;
            }
            if (Environment.TickCount64 < flagHintUntil)
            {
                status = "前往旗标请用 /agflag，旧命令未发起行程";
                warn = true;
                detail = "";
            }
            else if (pathfinderHold != null || !drive.Available)
            {
                status = (pathfinderHold ?? drive.Status) + "，仅可预览";
                warn = true;
            }
        }
        else if (!Busy)
        {
            status = settings.AllowIpc ? "允许外部导航" : "外部导航已关闭";
            detail = "/sparrow";
        }
        if (detail.Length > 0 && ImGui.CalcTextSize(detail).X + 5.5f * em < layout.Width)
        {
            Label(new(right,middle),detail,TextInk,1);
            right -= ImGui.CalcTextSize(detail).X + .85f * em;
            draw.AddLine(new(right,middle-.4f*em),new(right,middle+.4f*em),EdgeInk);
            right -= .84f * em;
        }

        draw.AddCircleFilled(footer.Icon, .15f * em, Busy || warn ? AccentInk : MutedInk, 16);
        footer.Status(status, warn ? AccentInk : TextInk, right, wide ? null : BuildLabel, MutedInk);
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(footer.Start, new(footer.Right, footer.Bottom)))
            ImGui.SetTooltip(status + (detail.Length == 0 ? "" : "\n" + detail) + (wide ? "" : "\n" + BuildLabel));
    }

    private void Diagnostics(float em)
    {
        if (!ImGui.BeginPopup("##routeInfo")) return;
        try
        {
            var width = Math.Min(29 * em, ImGui.GetMainViewport().WorkSize.X * .84f);
            ImGui.Dummy(new(width,1));
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            try
            {
                if (panel == Panel.Review)
                {
                    ReplayDetails();
                    return;
                }
                var atlas = AtlasDisplay();
                ImGui.TextColored(Amber,"导航诊断");
                ImGui.TextUnformatted(message);
                if (external && Busy)
                    ImGui.TextUnformatted("停止路段后，发起插件仍可续行。要结束整趟行程，请在发起插件中停止。");
                ImGui.Separator();
                var cache = string.IsNullOrWhiteSpace(atlas.Status) ? "无数据" : atlas.Status;
                ImGui.TextUnformatted(cache.StartsWith("网格缓存",StringComparison.Ordinal) ? cache : "网格缓存 · " + cache);
                if (route != null)
                {
                    var velocity = float.IsFinite(speed) && speed > 0 ? $"{speed:F1} 米/秒" : "—";
                    ImGui.TextUnformatted($"速度 {velocity}   ·   重规划 {route.Replans} 次   ·   接回原路 {atlas.Repairs} 次");
                    ImGui.TextUnformatted((Busy ? "" : "上次威胁快照 · ") + risk.Summary);
                }
                if (pathfinderHold != null) ImGui.TextColored(Amber,pathfinderHold);
                if (!drive.Available) ImGui.TextColored(Amber,drive.Status ?? "移动接口不可用");
                ImGui.Separator();
                ImGui.TextColored(Muted,"滚轮缩放，左键拖动，双击切换大图。");
                ImGui.TextColored(Muted,"预计用时按本区余程与当前速度估算，不含换区等待。");
            }
            finally { ImGui.PopTextWrapPos(); }
        }
        finally { ImGui.EndPopup(); }
    }
}
