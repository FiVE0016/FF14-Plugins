using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    internal StarterGuide? TutorialGuide { get; init; }

    internal static StarterGuide CreateGuide(IDalamudPluginInterface pi, IPluginLog log) =>
        new(pi, log, "/windowfix", "先把两个常用插件窗口放在一起，再试试一键收起和展开。阅读教程不会改动设置。",
            new StarterGuide.Step("托管窗口",
                "先打开两个插件窗口。输入 /windowfix，进入「窗口管理 → 窗口与组合」。在「可托管窗口」列表中，找到第一个窗口，点「托管此窗口／选项卡组」。在第二个窗口下点「加入已有组合」，选中刚建的组合。",
                "点页签切换，拖动页签排序。游戏原生界面、弹出菜单和分割布局无法托管。找不到窗口时，点「查找未列出的窗口」查看原因。"),
            new StarterGuide.Step("角落收起",
                "在「窗口管理 → 行为设置」开启「最大化或全屏时隐藏到屏幕角落」。回到「窗口与组合」，点「最大化」或「无边框全屏」。",
                "点半透明三角形收起这一组，再点原处恢复原来的页签。三角形默认在右上角，黑色半透明。可在「行为设置」换角落、选颜色和调整透明度。普通大小的组合请用「折叠」和「展开」。"),
            new StarterGuide.Step("隐藏与找回",
                "输入 /windowfix toggleall 隐藏或恢复整个卫月界面，角落三角也会一起隐藏。只想隐藏用 /windowfix hideall，恢复显示用 /windowfix showall。游戏原生界面不受影响。",
                "组合跑到屏幕外时，在「窗口与组合」点「收回可见屏幕」。单独的插件窗口可在「窗口检查」中点「扫描屏幕外窗口」。"),
            new StarterGuide.Step("常用入口",
                "在顶部搜索功能名，点设置旁的问号查看说明或收藏。输入 /windowfix keys 设置快捷键，或用 /windowfix hotbar 找到「隐藏或显示窗口」。",
                "想调整欢迎图和透明度，点击顶部齿轮打开「外观」。新安装默认不显示欢迎图。"),
            new StarterGuide.Step("行程与排查",
                "输入 /windowfix travel 打开「轨道转移」。出发前核对目的地与费用。输入 /windowfix stop 中止行程，已交给游戏的传送仍可能完成。",
                "遇到两个插件同时执行同一动作，在「诊断与维护」查看「重复功能」。角色突然折返时，打开「故障回放」，勾选「移动取证」。"));

    private int manualPage;
    private bool tutorialQueued;

    private void UpdateTutorial()
    {
        if (TutorialGuide?.AwaitingTurn != true) return;
        // A different plugin's tutorial can hold the shared slot for many frames.
        // Keep submitting the main window, or the group will infer a user close.
        if (tutorialQueued && !open) return;
        if (TutorialGuide.TryAutoOpen())
        {
            welcomePending = false;
            OpenGuide();
            open = focusRequested = true;
        }
        else if (!tutorialQueued)
        {
            // A version update normally opens our own tab. Restore it once even
            // when queued, without unfolding the group or forcing global visibility.
            if (!open && config.Groups.Any(g => g.Open && g.Members.Exists(IsSettingsWindow)))
                open = true;
            tutorialQueued = true;
            log.Information("[新手教程] 等待其他教程结束，主窗口保持独立绘制。");
        }
    }

    private void OpenGuide()
    {
        Navigate(ToolPage.Manual);
        manualPage = 1;
        TutorialGuide?.Restart();
    }

    private void LeaveTutorial()
    {
        if (page == ToolPage.Manual && manualPage == 1) manualPage = 0;
    }

    private static void DrawUpdates()
    {
        ImGui.TextColored(ToolboxUi.Accent, "AETHER GHOST   " + DisplayVersion);
        ImGui.TextWrapped("「按址前往」的地址表单移到列表上方。每条记录都可以直接收藏、取消收藏或编辑备注，不用回填。历史和收藏共用同一条备注。");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(ToolboxUi.Accent, "1.0.10.231   地址列表与直接前往");
        ImGui.TextWrapped("「按址前往」直接显示收藏与历史。点行内「前往」立即出发，点击地址文字只回填。历史上限可按角色调整，收藏不限制条数。");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(ToolboxUi.Accent, "1.0.10.230   收藏地址与备注");
        ImGui.TextWrapped("「轨道转移 → 按址前往」可以直接收藏地址、添加备注，支持按备注和门牌查找。收藏与备注按角色保存，清空历史不影响它们。");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(ToolboxUi.Accent, "1.0.10.229   任务界面优化");
        ImGui.TextWrapped("新增「任务界面优化」，默认开启。黄条上可直接切换设置，点击任务名称就报名该项。需要多选时可在「窗口管理 → 行为设置」关闭。");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(ToolboxUi.Accent, "1.0.10.228   地址历史与数字输入");
        ImGui.TextWrapped("按址前往新增历史记录。每个角色保留最近发起的 10 个地址。选择记录只填入地址，点击前往后才出发。");
        ImGui.TextWrapped("贴边范围、三角形外观和组合名称可即时预览。拖动结束或输入完成后再保存，减少连续输入时的停顿。");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(ToolboxUi.Accent, "1.0.10.227   组合页签");
        ImGui.TextWrapped("其他插件的新手教程正在展示时，机灵主窗口仍可使用，组合会保留机灵页签。");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(ToolboxUi.Accent, "1.0.10.226   住宅小水晶");
        ImGui.TextWrapped("前往住宅地址时，按小水晶菜单的实际当前站和完整编号选择目的地。修复跨分区时反复打开传送列表却不出发的问题。");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(ToolboxUi.Accent, "1.0.10.225   战斗联动");
        ImGui.TextWrapped("适配 BossMod Reborn 7.5.8.40 的登录跟随、战斗站位、咏唱避险、复活队列和临时设置。按住组合键临时改变移动设置时，遵循当前生效的选择。");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(ToolboxUi.Accent, "1.0.10.224   使用说明");
        ImGui.TextWrapped("使用说明汇集功能介绍、新手教程、更新历史、致谢和插件推荐。安装或更新后首次打开新手教程，随时可用 /windowfix guide 重看。标题花纹改为透明渐变。");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(ToolboxUi.Accent, "1.0.10.223   商店出售");
        ImGui.TextWrapped("第一组成交后，即使商店切换到回购物品列表，也能在同一次开店中继续检查符合规则的背包物品。");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(ToolboxUi.Accent, "1.0.10.218   职业切换");
        ImGui.TextWrapped("在角色的职业列表中点击已保存套装的职业即可切换。连续切换时，自动更新套装只处理确认已经穿戴完成的装备。");
    }
}
