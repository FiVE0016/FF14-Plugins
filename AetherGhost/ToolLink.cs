using LocalToolkit.WinMan;

namespace LocalToolkit;

// Leave retired page IDs 0 and 8 unused so existing ImGui IDs stay stable.
internal enum ToolPage { Combat = 1, Windows, Items, Languages, Plugins, Maintenance, Manual, Support = 9, Mobility, HostSettings, Input, WorldVisit }

// Index the existing help registry. There is only one description, command
// list and set of options regardless of whether a user arrives via search.
internal sealed record ToolLink(HelpTopic Topic, string Section, ToolPage Page, int WindowTab,
    string? Header)
{
    internal static readonly ToolLink[] All = ToolboxHelp.Sections.SelectMany(section =>
        section.Topics.Select(t => Create(section.Title, t))).ToArray();

    // One home per editor, shared by the index, sidebar, manual, shortcuts and favorites.
    internal static ToolPage CombatHome(string title) => title switch
    {
        "复活统一管理" or "跨小队自动治疗" or "坦克无敌治疗" or "致死保护" or "保留坦克无敌" => ToolPage.Support,
        "BossMod 联动" or "智能位移避险" or "统一寻路管理" or "移动与咏唱协调" or "近战自动身位" or
            "群攻自动站位" or "悬崖保护" or "自动冲刺" => ToolPage.Mobility,
        "快捷面板置顶" or "小地图层级" or "职业量谱置底" => ToolPage.Windows,
        _ => ToolPage.Combat,
    };

    internal WindowManagerModule.SearchShortcut? Shortcut { get; init; }
    internal string PathLabel { get; init; } = PathFor(Page, WindowTab, Header, Topic);

    private static string PathFor(ToolPage page, int tab, string? header, HelpTopic topic)
    {
        var root = WindowManagerModule.MenuTitle(page);
        var child = page switch
        {
            ToolPage.Windows => WindowManagerModule.WindowTabs[tab],
            ToolPage.Plugins => topic == MaintenanceHelpTopics.Launcher ? "速启" : "已安装",
            ToolPage.Input => topic == InputSettingsPage.Keys ? "快捷键" : "热键栏",
            _ => null,
        };
        return root + (child == null ? "" : "  /  " + child) + (header == null ? "" : "  /  " + header);
    }

    private string Keywords => string.Join(' ', new[] { Aliases, Section, Topic.Purpose, Topic.Scope }
        .Concat(Topic.Commands ?? []).Concat(Topic.Steps));
    private string Aliases => Topic == ToolboxHelp.MinimapOrder ? "小地图置顶 小地图置底 地图层级 雷达置底 迷你地图 minimap" :
        Topic == ToolboxHelp.AttackWithoutTarget ? "空目标自动循环" :
        Topic == ToolboxHelp.ManualActions ? "手动优先 手动施法 按键优先" :
        Topic == ToolboxHelp.ManualInvalidTarget ? "563 579 无法指定目标 当前状态无法使用" :
        Topic == ToolboxHelp.SheathedMovement ? "收刀自动移动 BMR 移动 躲避 机制" :
        Topic == ToolboxHelp.SheathedAutomation ? "收刀时暂停自动循环 循环 暂停" :
        Topic == ToolboxHelp.JoinPartyAttack ? "同队开战 同队参战 队友开怪 同小队成员攻击" :
        Topic == MaintenanceHelpTopics.Overlaps ? "插件冲突 功能重叠 重复功能检测 冗余" :
        Topic == WindowHelpTopics.DutyFinder ? "任务搜索器 任务副本 排本 匹配 参加 解除选择 黄条 齿轮 解限" :
        Topic == WindowHelpTopics.MouseClickThrough ? "点击穿透 鼠标穿透" :
        Topic == ToolboxHelp.RaiseChatEnabled || Topic == ToolboxHelp.RaiseChatOptions ? "复活喊话 复活播报 拉人喊话 自动说话 对话框" :
        Topic == ToolboxHelp.AutoRaiseDutyOnly ? "副本外不自动复活 海都 野外拉人" :
        Topic == ToolboxHelp.WorldVisit ? "一键旅行 一键跨服 快速跨服 yjkf kskf yjlx 传送 个人房屋 部队房屋 个人公寓 按址前往 收藏地址 地址收藏 收藏与备注 地址备注 备注地址 地址簿 历史记录 历史上限 直接前往 住宅区 门牌 房号 房区 扩建区 海雾村 薰衣草苗圃 高脚孤丘 白银乡 穹顶皓天 地区 筛选 大国防联军 军营 冒险者分队 兵营 军票 人事负责人 陆行鸟 莫古力 猫小胖 豆豆柴 回旅馆 旅店 水晶收藏 前往旗标 转服 服务器 跨界传送 返回原服 世界访问 换服 大水晶 SPARROW 海都 太阳海岸 水晶塔" :
        Topic == ToolboxHelp.SmartEvade ? "自动位移 躲避机制 躲技能" : Header switch
        {
            "BossMod 联动" => "BMR BossMod Reborn 射程",
            "复活统一管理" => "拉人 救人 起死回生 即刻复活",
            "跨小队自动治疗" => "跨队 外队 奶妈",
            "职能技能自动切换" => "共享热键栏 职业切换",
            "统一寻路管理" => "导航 跑图 前往旗标 坐骑 最短耗时 最低费用 不许付款",
            _ => "",
        };

    // Full steps remain searchable as plain text. Build pinyin only for names,
    // paths and aliases so opening search does not transliterate the whole manual.
    internal FeatureSearch.Entry Index() =>
        FeatureSearch.Index(Topic.Title, PathLabel, Aliases) with { Keywords = Keywords };

    internal bool Matches(string word) => FeatureSearch.Score(Index(), word) >= 0;

    private static ToolLink Create(string section, HelpTopic t)
    {
        if (section.StartsWith("战斗", StringComparison.Ordinal))
        {
            var header = t == ToolboxHelp.IncomingAutoTarget ? "受击选敌" :
                t == ToolboxHelp.MovementCast ? "移动与咏唱协调" :
                t == ToolboxHelp.SheathedAutomation || t == ToolboxHelp.SheathedMovement || t == ToolboxHelp.JoinPartyAttack ? "收刀暂停" :
                t == ToolboxHelp.WaitForFirstCountdown || t == ToolboxHelp.AllowCountdownPreparation ? ToolboxHelp.WaitForFirstCountdown.Title :
                t == ToolboxHelp.Navigation ? "统一寻路管理" :
                t == ToolboxHelp.JobGaugesBehindUi ? "职业量谱置底" :
                t == ToolboxHelp.MinimapOrder ? "小地图层级" :
                t == ToolboxHelp.QuickPanelOnTop ? "快捷面板置顶" :
                t == ToolboxHelp.WrathTankTarget ? "坦克仇恨与移动选敌" :
                t == ToolboxHelp.TankStance ? "进本盾姿" :
                t == ToolboxHelp.Sprint || t == ToolboxHelp.SheathedSprint ? "自动冲刺" :
                t == ToolboxHelp.SmartEvade || t == ToolboxHelp.EvadePrefer || t == ToolboxHelp.EvadeReserve ||
                    t == ToolboxHelp.EvadeSprint || t == ToolboxHelp.EvadeLog ? "智能位移避险" :
                t == ToolboxHelp.ReserveInvulnerability ? "保留坦克无敌" :
                t == ToolboxHelp.PveAutoAttack || t == ToolboxHelp.InvincibleTarget ||
                    t == ToolboxHelp.HpFloor || t == ToolboxHelp.BlockedSight || t == ToolboxHelp.TwoEnemies ? "战斗目标" :
                section == "战斗 · 选敌与循环" ? "手动目标优先" : section.Split(" · ")[^1];
            var home = CombatHome(header);
            return new(t, section, home, home == ToolPage.Windows ? 3 : 0, header);
        }
        if (section == "道具与收纳")
            return new(t, section, ToolPage.Items, 0,
                t == MaintenanceHelpTopics.MarketHover || t == MaintenanceHelpTopics.MarketSplitQuality ? "国服比价" :
                t == MaintenanceHelpTopics.BestGearset ? "套装更新" :
                t == MaintenanceHelpTopics.CharacterGearset ? "点击切职" :
                t == MaintenanceHelpTopics.VendorSale ? "自动出售" :
                t == MaintenanceHelpTopics.Repair ? "自动修理" :
                t == MaintenanceHelpTopics.Dresser ? "投影柜" :
                t == MaintenanceHelpTopics.Potions || t == MaintenanceHelpTopics.PotionDutyOnly ||
                t == MaintenanceHelpTopics.PotionCombatOnly ? "自动喝药" : "收藏柜");
        if (t == ToolboxHelp.WorldVisit) return new(t, section, ToolPage.WorldVisit, 0, null);
        if (section == InputSettingsPage.Title) return new(t, section, ToolPage.Input, 0, null);
        if (section == "插件中心") return new(t, section, ToolPage.Plugins, 0, null);
        if (section == "卫月设置") return new(t, section, ToolPage.HostSettings, 0, null);
        if (section == "插件汉化") return new(t, section, ToolPage.Languages, 0, null);
        if (section.StartsWith("维护", StringComparison.Ordinal))
            return new(t, section, ToolPage.Maintenance, 0,
                t == MaintenanceHelpTopics.Overlaps ? "重复功能" :
                t == MemoryHelpTopics.Diagnostics ? "内存诊断" :
                t == MaintenanceHelpTopics.Idle ? "防挂机登出" :
                t == MaintenanceHelpTopics.Session || t == MaintenanceHelpTopics.ExitCountdown ||
                t == MaintenanceHelpTopics.DeveloperModeNotice ? "启动与退出" :
                t == MaintenanceHelpTopics.Squadron ? "分队号令栏" :
                t == MaintenanceHelpTopics.RepoAuto || t == MaintenanceHelpTopics.RepoRetry ? "插件仓库" :
                t == MaintenanceHelpTopics.Positional ? "身位诊断" : "插件图标");
        if (t == WindowHelpTopics.LiveStats || t == WindowHelpTopics.ResizeFeedback || t == WindowHelpTopics.FrameStats ||
            t == WindowHelpTopics.MonitorRefresh || t == WindowHelpTopics.ResizeTrace)
            return new(t, section, ToolPage.Maintenance, 0, "窗口诊断");
        var behavior = section == "窗口行为与诊断" || t == WindowHelpTopics.ConfirmGroupClose ||
            t == WindowHelpTopics.HideToCorner || t == WindowHelpTopics.ExpandCorner ||
            t == WindowHelpTopics.CornerButtonHoverOnly;
        return new(t, section, ToolPage.Windows, t == WindowHelpTopics.Ordering ? 2 : behavior ? 1 : 0, null);
    }
}
