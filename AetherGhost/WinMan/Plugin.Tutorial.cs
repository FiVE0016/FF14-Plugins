using Dalamud.Plugin;
using Dalamud.Plugin.Services;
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

    private void LeaveTutorial()
    {
        if (page != ToolPage.Tutorial) return;
        page = ToolPage.Combat;
        favorites = true;
        destination = null;
        search = "";
    }
}
