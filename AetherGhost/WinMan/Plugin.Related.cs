using Dalamud.Bindings.ImGui;
using static LocalToolkit.ToolboxHelp;
using static LocalToolkit.WinMan.GhostUi;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    // Keep these as links to the canonical setting. They never invoke a switch or a command.
    private static class Guide
    {
        internal sealed record Route(string Label, HelpTopic Topic);
        internal sealed record Entry(string Hint, params Route[] Links);

        private static readonly Route Pull = new("开怪倒数", WaitForFirstCountdown),
            Join = new("同队开战", JoinPartyAttack), Target = new("手选目标", TargetPriority),
            Attack = new("战斗目标", ToolboxHelp.PveAutoAttack), Assist = new("队友支援", ToolboxHelp.PartySupport),
            Res = new("复活管理", InstantRaiseOnly), Party = new("跨队治疗", AllianceHealing),
            Guard = new("致死保护", LethalGuard), Tank = new("坦克治疗", TankHealing),
            Invuln = new("保留无敌", ReserveInvulnerability), Stance = new("进本盾姿", ToolboxHelp.TankStance),
            Enmity = new("坦克选敌", WrathTankTarget), Move = new("移动咏唱", ToolboxHelp.MovementCast),
            RoutePlan = new("统一寻路", Navigation), Dash = new("位移避险", SmartEvade),
            Boss = new("BossMod", BossPvpTarget), Range = new("技能射程", MaintainCombatRange),
            Area = new("群攻站位", AutoAoePosition), Side = new("近战身位", MeleePositionals),
            Cliff = new("悬崖保护", CliffGuard), Run = new("自动冲刺", Sprint),
            Role = new("职能切换", AdaptRoleActions), Bind = new("快捷键", InputSettingsPage.Keys),
            Bar = new("热键栏", InputSettingsPage.Hotbar), Mouse = new("鼠标穿透", WindowHelpTopics.MouseClickThrough),
            Hud = new("界面层级", MinimapOrder), Frame = new("窗口诊断", WindowHelpTopics.LiveStats),
            Health = new("重复功能", MaintenanceHelpTopics.Overlaps),
            Plugins = new("插件中心", MaintenanceHelpTopics.PluginCenter),
            Repos = new("仓库重试", MaintenanceHelpTopics.RepoAuto),
            Icons = new("插件图标", MaintenanceHelpTopics.IconsAuto),
            Memory = new("内存诊断", MemoryHelpTopics.Diagnostics),
            Host = new("卫月设置", MaintenanceHelpTopics.HostSettings);

        internal static readonly Dictionary<string, Entry> Entries = new()
        {
            ["收刀暂停"] = new("收刀暂停 · 同队开战", Pull, Target, Run),
            ["等待首次倒数"] = new("开怪前准备", Join, Stance, Res),
            ["手动技能优先"] = new("按键 · 排队 · 目标错误", Target, Res, Bind),
            ["手动目标优先"] = new("目标锁定 · 空目标自动循环 · 队友支援", new("手动技能", ManualActions), Attack, Party, Res),
            ["受击选敌"] = new("游戏自动选择攻击者", Target, Attack),
            ["进本盾姿"] = new("坦克进本自动开启", Enmity, Guard, Pull),
            ["坦克仇恨与移动选敌"] = new("仇恨与目标切换", Stance, Attack, Target),
            ["战斗目标"] = new("普攻 · 无敌 · 视线", Target, RoutePlan, Range),
            ["职能技能自动切换"] = new("共享热键栏换技能", Bar, Res, Stance),
            ["复活统一管理"] = new("即刻咏唱 · 手动与自动", new("跨队复活", AllianceRaise), Assist, Role),
            ["跨小队自动治疗"] = new("治疗 · 驱散 · 复活", Res, Assist, Tank),
            ["坦克无敌治疗"] = new("无敌期间的恢复", Guard, Invuln, Party),
            ["保留坦克无敌"] = new("限制循环自动开无敌", Guard, Tank),
            ["致死保护"] = new("危急时主动保命", Invuln, Tank, Dash),
            ["BossMod 联动"] = new("版本 · 跟随 · 技能射程", Dash, Side, Area),
            ["智能位移避险"] = new("躲避 · 充能 · 应急冲刺", Boss, Cliff, Move),
            ["统一寻路管理"] = new("寻路插件与接近目标", new("视线受阻", BlockedSight), Cliff, Run, new(QuickWorldVisit.Title, WorldVisit)),
            [QuickWorldVisit.Title] = new("传送、旅馆、跨服与旗标", RoutePlan, Bar),
            ["近战自动身位"] = new("侧面与背面", Range, Area, new("身位诊断", MaintenanceHelpTopics.Positional)),
            ["群攻自动站位"] = new("群攻覆盖与落位", Range, Side, Dash),
            ["移动与咏唱协调"] = new("移动时机与施法", Dash, Range, Res),
            ["自动冲刺"] = new("非战斗 · 仅收刀", Join, Dash, RoutePlan),
            ["悬崖保护"] = new("边缘 · 跳跃 · 位移", Dash, RoutePlan, Run),
            ["小地图层级"] = new("地图与其他界面的前后关系", Mouse, Bind),
            ["快捷面板置顶"] = new("快捷面板显示顺序", Mouse, Bar),
            ["职业量谱置底"] = new("量谱显示顺序", Role, Mouse),
            ["国服比价"] = new("悬停报价与品质", new("套装更新", MaintenanceHelpTopics.BestGearset), Health),
            ["收藏柜"] = new("收藏与改造装备", new("投影柜", MaintenanceHelpTopics.Dresser), Health),
            ["投影柜"] = new("投影装备收纳", new("收藏柜", MaintenanceHelpTopics.Cabinet), Health),
            ["点击切职"] = new("职业等级与已保存套装", new("套装更新", MaintenanceHelpTopics.BestGearset), Role),
            ["自动出售"] = new("商店收购价与保留物品", new("国服比价", MaintenanceHelpTopics.MarketHover), new("收藏柜", MaintenanceHelpTopics.Cabinet)),
            ["套装更新"] = new("切换套装与最强装备", new("点击切职", MaintenanceHelpTopics.CharacterGearset), Role, Health),
            ["自动修理"] = new("已装备与兵装库", new("套装更新", MaintenanceHelpTopics.BestGearset), Health),
            ["自动喝药"] = new("战斗和副本条件", Guard, Bar),
            ["内存诊断"] = new("常驻内存与缓存", Frame, Health),
            ["重复功能"] = new("自动检测与恢复", Plugins, Memory),
            ["窗口诊断"] = new("帧耗时与窗口缩放", Memory, Mouse, Host),
            ["身位诊断"] = new("实战记录与复盘", Side, Range),
            ["插件图标"] = new("图标补齐与重读", Plugins, Repos),
            ["插件仓库"] = new("失败重试", Plugins, Icons),
            ["启动与退出"] = new("开屏 · 开发提示 · 退出", Bind, Health),
            ["防挂机登出"] = new("闲置与登出", Health, Bind),
            ["分队号令栏"] = new("自动隐藏号令栏", Hud, Health),
            ["窗口管理"] = new("", Mouse, Frame, Bind),
            ["窗口行为"] = new("", Bind, Frame, Hud),
            ["按键设置"] = new("", Role, Mouse, Hud),
            ["插件汉化"] = new("", Plugins, Host, Health),
            ["插件中心"] = new("", Health, Repos, Icons, Memory),
            ["卫月设置"] = new("", Plugins, Frame, Mouse),
        };
    }

    private bool DrawRelated(string title)
    {
        if (!Guide.Entries.TryGetValue(title, out var info)) return false;
        ImGui.PushID("##related");
        try
        {
            ImGui.TextDisabled("相关");
            foreach (var route in info.Links)
            {
                SameLineIfFits(ImGui.CalcTextSize(route.Label).X + 2 * ImGui.GetStyle().FramePadding.X);
                if (ImGui.SmallButton(route.Label))
                {
                    GoToTopic(route.Topic);
                    return true;
                }
                if (ImGui.IsItemHovered() && Array.Find(ToolLink.All, x => x.Topic == route.Topic) is { } link)
                    ImGui.SetTooltip(link.PathLabel + "\n" + route.Topic.Title);
            }
        }
        finally { ImGui.PopID(); }
        return false;
    }
}
