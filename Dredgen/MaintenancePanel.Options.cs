using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static string? memorySaveError;
    private static string? memoryNotice;
    private static long memoryNoticeUntil;

    internal static void DrawMemoryDiagnostics(ToolboxPreferences? preferences)
    {
        DrawCombatOption(preferences, null, MemoryHelpTopics.Diagnostics, "常驻内存诊断",
            static c => c.MemoryDiagnosticsEnabled, static (c, v) => c.MemoryDiagnosticsEnabled = v,
            ref memorySaveError);
        var memory = preferences?.Memory;
        var enabled = preferences?.Current.MemoryDiagnosticsEnabled == true && memory != null;
        ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize("立即采样").X + 2 * ImGui.GetStyle().FramePadding.X);
        ImGui.BeginDisabled(!enabled);
        try
        {
            if (ImGui.Button("立即采样") && enabled)
            {
                memoryNotice = memory!.RequestSample() ? "已请求采样。" : "请稍后再试，手动采样至少间隔 5 秒。";
                memoryNoticeUntil = Environment.TickCount64 + 2500;
            }
        }
        finally { ImGui.EndDisabled(); }
        if (memory == null)
        {
            ImGui.TextWrapped("内存诊断尚未就绪。");
            return;
        }
        if (!enabled)
        {
            ImGui.TextWrapped("本插件的内存诊断已关闭。");
            return;
        }

        if (memoryNotice != null && Environment.TickCount64 < memoryNoticeUntil)
            ImGui.TextWrapped(memoryNotice);
        ImGui.TextWrapped("约每分钟采样一次。两个插件共用进程，进程内存不能相加。");
        MemoryBlock("游戏进程与托管堆", memory.Summary);
        MemoryBlock("内存变化", memory.Trend);
        MemoryBlock("热重载与旧实例", memory.Reload);
#if DREDGEN
        MemoryBlock("本插件缓存", memory.Caches);
#else
        MemoryBlock("AETHER GHOST 缓存与 BMR 绘图队列", memory.Caches);
        ImGui.TextWrapped("BMR 待处理包属于外部插件。连续两次达到 128 包会记录积压警告。移出量只表示离开队列，不能证明画面已显示。");
#endif
        ImGui.Spacing();
        ImGui.Separator();

        static void MemoryBlock(string title, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            ImGui.Spacing();
            ImGui.TextColored(ToolboxUi.Accent, title);
            ImGui.PushTextWrapPos(0f);
            try { ImGui.TextUnformatted(value); }
            finally { ImGui.PopTextWrapPos(); }
        }
    }

    private static void DrawCombatOption(ToolboxPreferences? preferences, string? status, HelpTopic help,
        string label, Func<Configuration, bool> read, Action<Configuration, bool> write, ref string? saveError)
    {
        if (preferences == null)
        {
            ImGui.TextWrapped($"{help.Title}未加载，请查看卫月日志。");
            ToolboxHelp.Inline(help);
            return;
        }

        var enabled = read(preferences.Current);
        if (ToolboxUi.Toggle(label, ref enabled))
        {
            try
            {
                preferences.Update(next => write(next, enabled));
                saveError = null;
            }
            catch (Exception error)
            {
                saveError = $"{help.Title}设置保存失败，仍沿用原设置。{DiagnosticPrivacy.Error(error)}";
            }
        }
        ToolboxHelp.Inline(help);
        ImGui.PushTextWrapPos(0f);
        try
        {
            if (status != null) ImGui.TextUnformatted(status);
            if (saveError != null) ImGui.TextUnformatted(saveError);
        }
        finally { ImGui.PopTextWrapPos(); }
    }

    private static void DrawHealthThreshold(ToolboxPreferences preferences, HelpTopic help, int current,
        int min, int max, Action<Configuration, int> write, ref int? draft, ref string? saveError)
    {
        ImGui.Indent();
        var value = Math.Clamp(draft ?? current, min, max);
        var available = ImGui.GetContentRegionAvail().X;
        var width = available - ImGui.CalcTextSize(help.Title).X - ImGui.GetStyle().ItemInnerSpacing.X - ToolboxHelp.InlineWidth;
#if DREDGEN
        var wrap = width < ImGui.GetFontSize() * 8;
#else
        var wrap = width < ImGui.GetFontSize() * 4;
#endif
        if (wrap)
        {
            ImGui.TextUnformatted(help.Title);
            ToolboxHelp.Inline(help);
        }
#if DREDGEN
        var commit = PvpNumber.Int(wrap ? "##" + help.Title : help.Title, ref value, min, max, "%d%%",
            wrap ? available : MathF.Min(width, ImGui.GetFontSize() * 13), out var active);
        draft = active ? value : null;
        if (commit && value != current)
#else
        ImGui.SetNextItemWidth(wrap ? available : MathF.Min(width, ImGui.GetFontSize() * 9));
        ImGui.SliderInt(wrap ? "##" + help.Title : help.Title, ref value, min, max, "%d%%", ImGuiSliderFlags.AlwaysClamp);
        draft = ImGui.IsItemActive() ? value : null;
        if (ImGui.IsItemDeactivatedAfterEdit() && value != current)
#endif
        {
            try
            {
                preferences.Update(next => write(next, value));
                saveError = null;
            }
            catch (Exception error)
            {
                saveError = $"{help.Title}保存失败，仍沿用原设置。{DiagnosticPrivacy.Error(error)}";
            }
        }
        if (!wrap) ToolboxHelp.Inline(help);
        ImGui.Unindent();
    }
}
