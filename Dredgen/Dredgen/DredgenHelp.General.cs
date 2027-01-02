namespace LocalToolkit;

internal static partial class ToolboxHelp
{
    internal static readonly HelpTopic SearchGuide = new(
        "搜索功能或命令", "在主窗口顶部查找功能、技能、命令或说明中的关键词。",
        ["支持中文、拼音首字母、职业缩写和多个关键词。例如输入「MCH 野火」或「贤者 射程」。按回车打开第一项，点击结果标题也能跳转。",
         "右侧叉号清空搜索，跳转后点击箭头返回结果。也可输入 /dredgen search 关键词。选择职业只会切换设置预览，不会改变实战职业。子选项隐藏时，先检查上级开关。"],
        Commands: ["/dredgen", "/dredgen help", "/dredgen search"]);

    internal static readonly HelpTopic FavoritesGuide = new(
        "我的收藏", "把常用设置放在一起，方便换职业或进入对局后快速调整。",
        ["打开任一问号说明，点击「收藏」。也可以在使用说明或搜索结果里收藏。",
         "点击顶部星标查看收藏。取消收藏只移除快捷入口，原有设置不变。"]);

    internal static readonly HelpTopic Appearance = new(
        "界面透明度", "切换界面主题，调整 DREDGEN 界面配色和各区域的透明度。",
        ["点击齿轮或底部百分比，在狼狱（默认）、熔炉竞技场、智谋中选择主题。点击后立即切换并保存。",
         "点击「界面配色」分别调整各区域的颜色与透明度。主窗口和战斗小窗共用配色，三个主题分别保存。",
         "拖动滑块预览透明度，也可以直接输入 5 到 85 之间的整数。",
         $"数值越大越透明。松开滑块或回车保存，「恢复默认」会将透明度设回 {Configuration.DefaultTransparency}%。"],
        "地图线条、敌我标记和雷达配色在「战术与地图」中单独调整。");

    internal static readonly HelpTopic MouseClickThrough = new(
        "允许鼠标穿透到游戏", "默认关闭。阻止操作 DREDGEN 窗口时误点游戏中的目标和按钮。",
        ["在顶部齿轮打开穿透后，鼠标可以直接操作下层游戏界面。按住穿透操作键可临时操作 DREDGEN，默认 Ctrl。可在「快捷键与热键栏」设置。",
         "输入 /dredgen mouse 可关闭穿透并重新打开设置。"],
        "影响主窗口、战斗小窗和未锁定的雷达拖动区。锁定雷达、地图和纯显示提示保留原有交互方式。",
        ["/dredgen mouse"]);

    internal static readonly HelpTopic QuickPanel = new(
        "战斗小窗", "用独立小窗开启循环、查看当前职业和常用战斗选项。",
        ["点击左下角「战斗小窗」或窄窗口顶部的小窗按钮。关闭主窗口后，小窗仍可使用。",
         "小窗始终跟随实际职业。点击「打开详细设置」回到主窗口，两处共用同一套设置。"],
        Commands: ["/dredgen quick"]);

    internal static readonly HelpTopic CopyToggle = new(
        "复制启动宏", "复制启动自动循环的命令，方便制作热键。",
        ["点击主窗口底部的复制按钮或小窗的「复制宏」，把剪贴板内容粘贴进一个游戏宏。",
         "把宏拖到热键栏。重复按宏不会关闭循环。要停止循环，请关闭自动循环总开关或输入 /dredgen stop。"],
        "启动和停止命令不改保存的设置。", ["/dredgen start", "/dredgen stop"]);

    internal static readonly HelpTopic JobPreview = new(
        "查看职业设置", "预览和编辑其他职业的专属选项，不需要切换游戏中的职业。",
        ["在「职业与技能」的下拉框选择职业。修改会保存到该职业，自动循环仍按实际职业运行。",
         "选择「跟随当前职业」恢复跟随。游戏中更换职业后也会恢复跟随。"]);

    internal static readonly HelpTopic MountCurrent = new(
        "使用当前骑乘的坐骑", "把当前骑乘的坐骑记为自动上坐骑时的首选。",
        ["先开启「可骑乘地图自动上坐骑」，骑上想使用的坐骑，再点此按钮。",
         "确认「首选坐骑」的名称已经改变。未骑乘时按钮不可用，仍可查看说明。"]);

    internal static readonly HelpTopic MountRandom = new(
        "改用随机坐骑", "清除指定坐骑，恢复自动骑乘时的随机选择。",
        ["开启「可骑乘地图自动上坐骑」后点击此项。要重新指定，请骑上所需坐骑再保存。",
         "更改偏好不会立刻召唤坐骑。地图限制和附近敌人的距离检查仍然生效。"]);

    internal static readonly HelpTopic MapHotbarHelp = new(
        "地图切换热键", "在原版地图和已设置的 DREDGEN 战术地图之间切换。",
        ["在「战术与地图 → 地图接管」打开已有的地图切换宏，也可以在个人宏空位创建。战斗或过场中请稍后再试。",
         "把游戏宏窗口中的图标拖到普通或十字热键栏。金色卷轴表示原版，交叉双剑表示 DREDGEN。",
         "手动制作时点「复制地图切换命令」，在空白宏中仅粘贴这一行。不要添加图标命令。"],
        "切换不会重写大小地图的接管偏好。按住暂看原图键也能临时查看原版，默认 Alt。", [MapButtonSlots.Command, "/dredgen mapbutton"]);

    internal static readonly HelpTopic ReportReject = new(
        "拒绝与未确认明细", "逐个技能核对尝试后没有获得游戏确认的原因。",
        ["宽窗口直接查看明细列，窄窗口展开同名条目。本地拒绝表示本次提交没有通过本地检查。",
         "游戏拒绝需有明确的拒绝事件。取消读条或回执缺失可能被列为未确认，不能据此认定被拒绝。"]);

    internal static readonly HelpTopic ReportGuard = new(
        "高威力技能与防御", "查看高威力技能的伤害回执是否与观察到的防御时段重叠。",
        ["先区分自动提交、手动和其他来源，再检查相应技能的命中与防御重叠记录。",
         "统计按观察到的状态估算时段，不能仅凭重叠判断实际减伤量。"]);

    internal static readonly HelpTopic ReportTiming = new(
        "伤害结算时间", "比较技能请求发出后，游戏确认、首段伤害回执和目标效果确认的时间。",
        ["对照同一技能的样本数与时间，辨别延迟发生在哪一段。",
         "目标确认和伤害回执均不能单独证明实际扣血时间或扣血量。"]);

    internal static readonly HelpTopic ReportEvidence = new(
        "敌方保护与极限槽诊断", "查看敌方已观察到的动作、保护状态和极限槽候选样本。",
        ["冷却依据观察到的技能使用估算。未观察到动作时，可用性仍然未知。",
         "水晶冲突的敌方极限槽候选只用于校对。纷争前线的逐敌槽量按未知处理。"]);

    internal static readonly HelpTopic ReportRotation = new(
        "循环等待与技能推荐", "核对循环在哪一步等待，以及当时推荐了什么技能。",
        ["检查高频等待原因，再回到技能表对照提交和确认次数。",
         "同一次停顿可能被检查多次。出现推荐或图标变化不能证明游戏已施放技能。"]);

    internal static readonly HelpTopic ReportElixir = new(
        "军用圣灵药判断", "了解需要恢复时，安全站定时间和移动等条件对喝药的影响。",
        ["先看最长连续安全站定时间，再对照各项条件被检查的次数。",
         "一段移动会被多次检查。实际成功施放次数以技能表的游戏确认为准。"]);

    internal static readonly HelpTopic[] ReportDetails =
        [ReportReject, ReportGuard, ReportTiming, ReportEvidence, ReportRotation, ReportElixir];
}
