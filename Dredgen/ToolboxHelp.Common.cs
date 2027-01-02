using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed record HelpTopic(
    string Title,
    string Purpose,
    string[] Steps,
    string? Scope = null,
    string[]? Commands = null);

internal static class MemoryHelpTopics
{
    internal static readonly HelpTopic Diagnostics = new(
        "常驻内存诊断",
        "约每分钟记录游戏进程内存、托管堆、垃圾回收（GC）、程序集和本插件的缓存规模。关闭窗口后仍会采样。",
        [
            "点击「立即采样」可在热重载前后或切换区域时记录对照。两次手动采样至少间隔 5 秒。可在本机卫月日志 dalamud.log 中搜索「内存诊断」。",
            "AETHER GHOST 与 DREDGEN 共用游戏进程，进程和托管堆的数据不能相加。比较各自的缓存时，请留意同一场景下哪些项目持续增长。",
            "旧实例或加载上下文仍存活，可能只是尚未发生垃圾回收。请在自然发生多次第 2 代回收后再比较。仅凭弱引用存活无法确认泄漏。",
            "「回调归属」显示仍指向本次加载的入口数和已登记入口总数。尚未启用相关功能时可为 0/0。错代大于 0 时会列出异常方法，请保留对应日志。该检查不统计技能触发次数。",
        ],
        Scope: "两个插件分别保存开关。诊断不强制回收、不清理缓存，也不上传数据。",
#if DREDGEN
        Commands: ["/dredgen memory"]);
#else
        Commands: ["/windowfix memory"]);
#endif
}

internal static partial class ToolboxHelp
{
    internal static float InlineWidth => ImGui.GetStyle().ItemSpacing.X + ButtonWidth;
    private static float ButtonWidth => ImGui.CalcTextSize("?").X + 2 * ImGui.GetStyle().FramePadding.X;

    internal static void SameLineIfFits(float width)
    {
        // Use the current cell's right edge. A long plugin name can otherwise clip the entire button.
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + width <= right)
            ImGui.SameLine();
    }

    internal static void Inline(HelpTopic topic)
    {
        ToolboxUi.Reveal(topic);
        const string popup = "##ToolboxFeatureHelp";
        SameLineIfFits(ButtonWidth);
        ImGui.PushID(topic.Title);
        try
        {
            if (ImGui.SmallButton("?"))
                ImGui.OpenPopup(popup);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"查看「{topic.Title}」的用途和操作步骤");
            if (!ImGui.IsPopupOpen(popup))
                return;

            var scale = ImGui.GetFontSize();
            var width = Math.Clamp(scale * 28, 320f, 560f);
            var maxHeight = Math.Clamp(scale * 25, 260f, 550f);
            ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0f), new Vector2(width, maxHeight));
            if (ImGui.BeginPopup(popup))
            {
                try
                {
                    ImGui.TextUnformatted(topic.Title);
                    ToolboxUi.Favorite?.Invoke(topic);
                    ImGui.Separator();
                    DrawTopic(topic);
                }
                finally { ImGui.EndPopup(); }
            }
        }
        finally { ImGui.PopID(); }
    }

    private static void DrawTopic(HelpTopic topic)
    {
        ImGui.TextUnformatted("用途");
        ImGui.TextWrapped(topic.Purpose);
        ImGui.Spacing();
        ImGui.TextUnformatted("使用方法");
        for (var i = 0; i < topic.Steps.Length; i++)
            ImGui.TextWrapped($"{i + 1}. {topic.Steps[i]}");

        if (!string.IsNullOrEmpty(topic.Scope))
        {
            ImGui.Spacing();
            ImGui.TextUnformatted("适用范围与注意事项");
            ImGui.TextWrapped(topic.Scope);
        }

        if (topic.Commands is { Length: > 0 } commands)
        {
            ImGui.Spacing();
            ImGui.TextUnformatted("相关命令");
            foreach (var command in commands)
                ImGui.TextWrapped(command);
        }
    }
}
