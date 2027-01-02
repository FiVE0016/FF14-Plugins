using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace LocalToolkit;

// Shared by source only. The two plugin assemblies keep separate selection,
// preferences and help registries.
internal static class InputSettingsPage
{
    internal const string Title = "快捷键与热键栏";
#if DREDGEN
    private const string Command = "/dredgen";
    private const string Example = "可分别修改临时查看原版地图、全局地图回正和临时操作穿透窗口的按键。";
#else
    private const string Command = "/windowfix";
    private const string Example = "可分别修改启动时取消自动操作、临时操作穿透窗口和拖动窗口时允许停靠的按键。";
#endif

    internal static readonly HelpTopic Keys = new(
        "自定义快捷键", "为插件操作指定按键。Alt、Ctrl、Shift 和 Win 均可区分左右，也可以设置为两侧任一键。",
        ["打开「快捷键与热键栏 → 快捷键」。点击「设置」，从列表选择普通键或修饰键，如左 Alt、右 Ctrl。",
         "也可以点「录入」，先松开所有按键，再按下组合键。松开后检查预览，点「保存」。按 Esc 可取消录入。",
         Example, "额外按下修饰键仍会匹配。同一组按键分配给多个操作时，这些操作会一起生效。"],
        Scope: "仅影响当前插件，游戏和系统快捷键仍然有效。点击「恢复默认」可还原单个操作的按键。",
        Commands: [Command + " keys"]);

    internal static readonly HelpTopic Hotbar = new(
        "拖放到热键栏", "把游戏技能或插件功能放到游戏热键栏的空槽。",
        ["打开「快捷键与热键栏 → 热键栏」，解锁游戏热键栏并留出空格。",
         "游戏技能可直接拖动。插件功能优先复用仅含对应命令的单行宏。也可右键点击功能图标复制命令。",
         "没有匹配的宏时，可勾选「允许拖放时新建个人宏」。成功拖到空格时才使用空白个人宏。",
         "按住图标拖到游戏热键栏的空格，松开左键放置。右键或 Esc 取消。"],
        Scope: "战斗或过场期间不可放置。已有动作和已用宏不会被覆盖。",
        Commands: [Command + " hotbar"]);

    internal static bool ShowingKeys { get; private set; }
    private static bool scrollToTop;
    internal static bool Contains(HelpTopic topic) => topic == Keys || topic == Hotbar;
    internal static void Select(HelpTopic? topic)
    {
        ShowingKeys = topic == Keys;
        scrollToTop = true;
    }

    internal static void Draw(ToolboxPreferences preferences)
    {
        if (scrollToTop)
        {
            ImGui.SetScrollY(0);
            scrollToTop = false;
        }
        // Keep the two labels in pinyin order. The default landing tab is the palette.
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var half = (ImGui.GetContentRegionAvail().X - spacing) * .5f;
        var width = Math.Max(ImGui.CalcTextSize("热键栏").X + 2 * ImGui.GetStyle().FramePadding.X,
            Math.Min(half - ToolboxHelp.InlineWidth, ImGui.GetFontSize() * 9));
        if (ToolboxUi.Tab("快捷键", ShowingKeys, width)) Select(Keys);
        ToolboxHelp.Inline(Keys);
        ToolboxHelp.SameLineIfFits(width + ToolboxHelp.InlineWidth);
        if (ToolboxUi.Tab("热键栏", !ShowingKeys, width)) Select(Hotbar);
        ToolboxHelp.Inline(Hotbar);
        ImGui.Separator();
        if (ShowingKeys) ShortcutKeys.Draw(preferences);
        else HotbarPalette.Draw(preferences);
    }

    internal static void DrawIcon(Vector2 center, float size, uint color)
    {
        var d = ImGui.GetWindowDrawList();
        var unit = size / 24;
        var stroke = SuiteUi.IconStroke(ImGui.GetFontSize());
        Vector2 P(float x, float y) => center + new Vector2(x, y) * unit;
        d.AddRect(P(-11, -8), P(11, 8), color, unit * 2, ImDrawFlags.None, stroke);
        for (var y = -4; y <= 0; y += 4)
            for (var x = -8; x <= 8; x += 4)
                d.AddLine(P(x - .85f, y), P(x + .85f, y), color, stroke);
        d.AddLine(P(-6, 4), P(6, 4), color, stroke);
    }
}
