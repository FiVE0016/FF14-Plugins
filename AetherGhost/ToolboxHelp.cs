using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class ToolboxHelp
{
    internal static readonly HelpTopic BossPvpTarget = new(
        "BossMod 联动与版本切换",
        "在「移动与寻路 → BossMod 联动」查看当前版本，或在原版与 Reborn 之间切换。",
        [
            "先完成当前战斗，再切换插件。等待卫月结束卸载并加载另一版本。",
            "PvP 自动选敌保护由 DREDGEN 管理，请在其「选敌 → BossMod 联动」页单独设置。",
        ]);

    internal static readonly HelpTopic BossDutyMovement = new(
        "进本时开启 BMR 自动移动", "默认开启。每次进入 PvE 副本后检查一次，自动移动已开启时保持原状。",
        [
            "仅操作 BossMod Reborn 的自动移动开关，保留跟随选择、移动模式和暂停设置。开启等待首次倒数时，遵循倒数限制。",
            "同一副本内手动关闭、团灭重来、换层或热重载机灵都不会再次开启。关闭此项不改变 BMR 当前状态。",
        ]);

    internal static readonly HelpTopic BossLoginFollow = new(
        "登录后让 BossMod 跟随自己",
        "在 BossMod 识别角色后选择跟随自己（#0），启用内置 AI。自动躲避还需要开启 BossMod 的移动。",
        [
            "原版用 /vbmai follow slot1，Reborn 用 /bmrai on。保留已选队友和之后的手动停用，进入 PvP 时暂缓执行。",
            "关闭此项会停止下次自动跟随。要立即停用 AI，请在 BossMod 跟随下拉框里选「已停用」。",
        ],
        Commands: ["/vbmai follow slot1", "/bmrai on"]);

    internal static readonly HelpTopic TargetPriority = new(
        "手动目标优先",
        "让已接入的自动循环优先对你手动选中的敌人使用攻击技能，或对选中的队友使用治疗技能。",
        [
            "在「PvE 战斗 → 手动目标优先」开启此项。/targetpriority on 和 /targetpriority off 只切换手动目标优先，不改变「不选中目标时自动攻击」的设置。",
            "用鼠标、游戏选敌按键或手柄软选后确认，状态会显示所锁定的对象。手动改选会立即转移锁定。需要时可以点「锁定当前目标」或输入 /targetpriority lock。",
            "锁敌时，可用的单体攻击集中在该敌人。锁队友时，可用的单体治疗集中在该队友。若需同时自动选敌，可开启「选中队友时优先支援并继续攻击」。",
            "已适配的副本脚本可能指定另一个对象。工具箱先尝试直接把对象传给该次技能。如果游戏需要实际选中，工具箱才尝试临时选中，并在该次施放请求返回后恢复你的锁定或空主目标。",
            "Lifestream 传送和 QST 执行任务时可以暂时选中水晶、任务 NPC 或任务目标。活动结束后，同一场景内会恢复之前的手动目标或空选中。换区或换角色时会清除旧目标记录。",
            "锁定的敌人持续脱战或主目标持续丢失时，自动解除锁定。短暂丢失和其他插件借用目标期间会继续保留记录。",
            "按游戏的取消目标键、点「解除锁定」或输入 /targetpriority release 解除锁定。游戏自己的受击选敌开关可以单独设置。",
        ],
        Scope: "适用于已接入的 WrathCombo 和 BossMod PvE 循环。职业、技能、治疗阈值和开打条件由原插件决定。自身技能和范围效果按游戏规则处理。AutoDuty 的部分开怪和交互步骤需要持续选中对象，请留意路线进度。",
        Commands: ["/targetpriority on", "/targetpriority off", "/targetpriority lock", "/targetpriority release", "/targetpriority status"]);

    internal static readonly HelpTopic AttackWithoutTarget = new(
        "不选中目标时自动攻击",
        "目标栏为空时，让已启动的 WrathCombo 或 BossMod 自动循环为攻击技能选择敌人。",
        [
            "在「PvE 战斗 → 手动目标优先」开启此项。即使关闭「启用手动目标优先」，空目标时也能自动选敌。AETHER GHOST 不会替你启动循环。",
            "关闭此项后，AETHER GHOST 不再接管空目标时的选敌。WrathCombo、BossMod 等插件仍可按各自设置选敌和攻击。",
            "选中队友后能否继续攻击由「选中队友时优先支援并继续攻击」控制。「PvE 自动普攻」单独设置，开启后可能在目标栏暂时选中敌人。",
        ],
        Scope: "仅适用于已接入的 PvE 自动循环。旧版升级后，初始值沿用本机原来的手动目标优先设置，之后两个开关独立保存。");

    internal static readonly HelpTopic PartySupport = new(
        "选中队友时优先支援并继续攻击",
        "保留选中的小队成员，攻击技能由 PvE 自动循环另选敌人。选中队友期间「PvE 自动普攻」暂停。",
        [
            "在「PvE 战斗 → 手动目标优先」开启手动目标优先和此项。手动选中一名存活的小队成员，状态栏会显示「队友支援」。",
            "治疗职业按原循环的治疗阈值和技能设置优先治疗该队友。没有合适的治疗时继续攻击。复活、驱散和范围技能保留原目标规则。",
            "其他职业在战斗中会主动尝试可用的单体支援技能，例如干预、原初的勇猛、至黑之夜、极光和苏生之炎。可能消耗魔力、忠义或与自身防御共享的冷却。舞者已有舞伴时不会主动改绑。",
            "队友超出技能距离或被遮挡时跳过该次支援。取消目标或改选敌人恢复原选敌方式。不会替你开启循环或解除收刀暂停。",
        ],
        Scope: "仅适用于已接入的 WrathCombo 和 BossMod PvE 自动循环。新开关默认关闭，不接管手动按键。",
        Commands: ["/targetpriority status"]);

    internal static readonly HelpTopic ReserveRaiseSwiftcast = new(
        "复活统一管理",
        "统一控制 WrathCombo、BossMod 和工具箱跨队复活是否优先用即刻咏唱，保留外部调整。",
        [
            "在「治疗与支援 → 复活统一管理」选择「优先使用即刻」或「不主动用即刻」。只协调已启用的复活功能，保留手动即刻和输出技能。",
            "优先模式下，即刻可用时先用即刻。已有瞬发效果可直接复活。读条仍受移动和职业规则限制，赤魔仍会等待连续咏唱等瞬发效果。",
            "工具箱记录原插件的复活设置。检测到外部调整后，列出插件、选项、影响职业和前后值。共用设置会列出所有适用职业。",
            "外部调整在重载和切换模式后仍然保留。点击对应的「恢复统一」让这一项重新跟随。操作不会改写原插件的设置。",
            "WrathCombo 的「需要 即刻咏唱/连续咏唱」控制是否允许读条。外部开启后尊重这项要求，关闭也需遵守 AETHER GHOST 的「仅瞬发复活」限制。",
        ],
        Scope: "支持 WrathCombo 1.0.4.29 和原版 BossMod 7.5.8.26、7.5.8.29。Reborn 7.5.8.37、7.5.8.39、7.5.8.40 接入复活队列，自动复活由 WrathCombo 或工具箱负责，保留手排时间轴。首次读取建立记录。旧版启用保留即刻的用户自动沿用「不主动用即刻」。");

    internal static readonly HelpTopic InstantRaiseOnly = new(
        "仅瞬发复活",
        "默认开启。接管的手动复活、宏、自动和跨队复活都不会主动开始读条。",
        [
            "优先使用即刻时，先确认倒地目标有效，再按原策略准备即刻。不主动用即刻时，等待已有瞬发效果。",
            "提交前同时检查本人即刻、连续咏唱或三连咏唱的剩余时间和技能实际咏唱时间。剩余不超过 0.65 秒时跳过。仅把自定义咏唱时间设为零不会放行。",
            "天然瞬发的苏生和魔复活仍可直接使用。多变复活II 有 1.3 秒咏唱，仍需瞬发状态。",
            "关闭后恢复原有职业和插件的读条规则。未接管的操作仍由原插件或游戏处理。",
        ]);

    internal static readonly HelpTopic ManualRaise = new(
        "接管手动复活",
        "一次复活操作只会向同一名倒地玩家尝试一次复活。已有即刻或连续咏唱时直接使用。",
        [
            "手选倒地玩家后按本职业的复活键，可用于队外玩家。未指定倒地玩家时尝试选择本队倒地成员，宏只用指定目标。",
            "目标须可选中、在射程和视线内，且没有复活邀请、复活限制或其他玩家正在复活。检查职业、等级、魔力和天使低语的装备与冷却。",
            "优先模式先用即刻，获得真实状态后复查目标，再接一次复活。目标失效、改用其他技能或超时会取消后续动作。关闭「仅瞬发复活」后，保留模式可按原规则站定读条。",
            "关闭此项恢复原手动复活键。独立按即刻键、共享热键栏和非复活技能保持原有用途。",
        ]);

    internal static readonly HelpTopic AutomaticRaise = new(
        "协调自动复活",
        "只协调原本已开启的自动复活。保留 WrathCombo 的选人、职业限制和跨队支援优先级。",
        [
            "先在原插件启用需要的自动复活。AETHER GHOST 检查其选定目标、死亡状态、距离、视线、邀请和其他玩家的复活读条。",
            "即刻后仍需原策略再次选中同一人。收刀暂停、等待倒数、目标消失或有其他动作时停止。赤魔自动复活等待瞬发。",
            "自动复活失败会短暂退避。仅接管复活请求，不清空手动队列。关闭协调可恢复原插件的自动复活规则。",
        ]);

    internal static readonly HelpTopic ManualActions = new(
        "手动技能优先",
        "在 PvE 使用热键栏技能或宏时，让 AETHER GHOST、WrathCombo 和 BossMod 的自动技能短暂让出。手动选谁由「手动目标优先」另行管理。",
        [
            "在「PvE 战斗 → 手动技能优先」调整。默认保护 850 毫秒。手动排队、读条、地面选点与手动复活期间继续保护。原生入口与部分模拟输入共用，输入候选次数不等于物理按键次数。",
            "游戏原有的冷却、距离、视线和目标限制仍生效。不会撤回已经提交的动作，也不清空手动队列。手动连招替换与复活检查保持原设置。",
            "保护期间保留自动躲避和正常移动。保留悬崖保护，自动位移避险、喝药、自动保命等技能也会短暂停让。无法识别来源的输入不强行拦截。",
        ]);

    internal static readonly HelpTopic SeparateManualQueue = new(
        "分开自动技能与手动队列",
        "已识别的 Wrath 自动技能跳过 BMR 手动队列，沿正常技能入口处理。避免自动循环占用手动位置。",
        [
            "默认开启，仅作用于已接入的 PvE 自动技能。手动键、宏、原生队列回放与未确定来源保留原处理。",
            "关闭后让 BMR 按原设置决定入队。此项不删除旧条目，不更改 BMR 自动躲避或寻路。",
        ]);

    internal static readonly HelpTopic ManualInvalidTarget = new(
        "自动技能目标或状态无效时退避",
        "已识别的 Wrath 自动技能遇到「无法指定目标」时，同技能和同目标退避 450 毫秒。",
        [
            "自动提交失败且同时收到「当前状态无法使用」时，同技能和同目标退避 180 毫秒。换目标、换技能和手动重按不受影响。",
            "不会屏蔽游戏提示，也不会通过切换目标强行出手。请求之后目标死亡仍可能收到游戏拒绝。",
        ]);

    internal static readonly HelpTopic ManualBmr = new(
        "BMR 手动技能队列与选人",
        "通过 BossMod Reborn 的临时设置接口分别管理手动技能队列、鼠标悬停目标和智能选人。",
        [
            "默认跟随 BMR。临时关闭手动技能队列会让技能走原生入口。临时关闭鼠标悬停目标可避免指针下对象代替选中目标。",
            "智能选人影响 BMR 的目标补选。每项可独立恢复跟随。停用手动优先、离开 PvE 或卸载 AETHER GHOST 时撤销 AETHER GHOST 的临时值，不改原配置。",
        ]);

    internal static readonly HelpTopic ManualDiagnostics = new(
        "手动技能诊断",
        "核对最近的手动输入、自动选人和本地目标或状态错误。时间相邻只能帮助排查，不能直接认定是某个插件触发。",
        [
            "在卫月日志搜索「手动技能」。提示、技能入口、原生检查与服务器拒绝分开记录，不要叠加计数。",
            "只保留短期操作摘要，不记录姓名、聊天内容或真实目标编号。关闭诊断不会关闭手动优先。",
        ]);

    internal static readonly HelpTopic AutoRaiseDutyOnly = new(
        "仅在副本内自动复活",
        "默认开启。城市、野外等副本外区域不自动拉人，也不为这次自动复活使用即刻咏唱。手动复活与宏照常。",
        [
            "在「治疗与支援 → 复活统一管理」调整。进本后沿用原有的目标、瞬发、倒数和暂停条件。",
            "限制 AETHER GHOST 及已协调的自动复活。关闭统一管理或自动协调后，未接管插件仍由各自的设置控制。",
        ]);

    internal static readonly HelpTopic RaiseChatEnabled = new(
        "复活队友时自动发言",
        "默认关闭。游戏确认本人给小队或团队成员发出复活邀请后，向所选聊天频道提交一句话。",
        [
            "在「治疗与支援 → 复活统一管理」开启。手动、宏和自动复活共用一次回执，单独即刻、失败或复活路人都不发言。",
            "支持白魔法师、学者、占星术士、贤者、召唤师、赤魔法师的职业复活技能。收到邀请后无需等对方起身。",
            "独立于复活接管开关。发言失败不重发，诊断不记录姓名和内容。",
        ]);

    internal static readonly HelpTopic RaiseChatOptions = new(
        "复活发言内容与频道",
        "统一文案可按职业覆盖。24 人本默认用团队频道，其他小队本用小队频道，副本外默认不发言。",
        [
            "展开「发言内容与频道」，选择统一设置或职业。支持 {目标}、{自己}、{职业}、{技能}。本地预览不会发送消息。",
            "改完点击「保存内容」。职业留空保存或点「恢复统一」后重新跟随统一内容。统一设置可以恢复默认文案。",
            "各场景可选择小队、团队、说话或不发言。「说话」对附近玩家公开。频道不可用时跳过，不改当前聊天频道。",
        ]);

    internal static readonly HelpTopic RaiseDiagnostics = new(
        "复活诊断日志",
        "在卫月日志搜索「复活诊断」，查看来源、动作、拦截和失败原因。",
        [
            "手动入口包含未能识别来源的模拟按键。已知的宏、Wrath 自动、AETHER GHOST 跨队及外部队列分别标记。",
            "已提交、请求序号、游戏确认和复活邀请分别记录。邀请发出后仍由对方决定是否接受。",
            "同类重复信息限频，不记录角色姓名。关闭日志后仍可在本页查看最近状态。",
        ]);

    internal static readonly HelpTopic AllianceHealing = new(
        "跨小队自动治疗",
        "优先照顾本队，再为其他小队成员驱散、治疗或复活。",
        [
            "在「治疗与支援 → 跨小队自动治疗」开启总开关。锁定敌人时仍可支援队友，无需切换主目标。手动锁定队友时暂停跨队支援。",
            "本队全员存活且血量都高于 90%，没有待处理的本队治疗、康复或复活时，才会检查外队。",
            "外队依次优先处理致命异常、紧急治疗、复活、普通异常和常规补血。每次施放前都会检查技能距离和视线。",
            "治疗与康复至少需要 4000 MP，复活至少需要 6400 MP。外队血量阈值只影响补血。移动时可用瞬发技能，读条需要站定。",
            "统计按「已提交 / 收到效果」显示。前者记录游戏受理的跨队请求，后者核对施法者、技能和目标，按可用的技能序号匹配。重载后重新计数。",
        ],
        Scope: "默认关闭。仅限白魔、学者、占星、贤者在标准 24 人团队副本战斗中使用，需要开启 WrathCombo 自动治疗。");

    internal static readonly HelpTopic AllianceCleanse = new(
        "跨队自动康复",
        "用「康复」驱散其他小队成员身上可解除的异常状态。",
        [
            "优先处理已识别的致命异常。普通异常排在紧急治疗和复活之后。",
            "即使目标满血也会检查异常状态。关闭此项只停止工具箱的跨队康复，WrathCombo 自身的驱散规则保留。",
        ],
        Scope: "默认开启，需要先启用「跨小队自动治疗」。");

    internal static readonly HelpTopic AllianceRaise = new(
        "跨队自动复活",
        "白魔使用复活，学者使用复生，占星使用生辰，贤者使用复苏。",
        [
            "等待倒地满 2 秒，跳过已有复活效果或正在被其他人复活的队友。至少保留 4000 MP 给本队，当前 MP 低于 6400 时不会跨队复活。",
            "沿用 WrathCombo 的自动复活、复活队外成员和读条限制。即刻咏唱优先级由「复活统一管理」控制。",
            "收到复活效果后计数加一，队友仍需自己接受复活。关闭此项后，WrathCombo 仍可按其自身设置复活外队成员。",
        ],
        Scope: "默认开启，需要先启用「跨小队自动治疗」。");

    internal static readonly HelpTopic AllianceExtraHeals = new(
        "使用更多单体治疗",
        "按职业、同步等级和技能可用情况，为外队成员选择更多单体治疗技能。",
        [
            "优先救助剩余血量百分比最低的可达队友。本队需要治疗时先让本队使用技能和职业资源。",
            "白魔可用再生、天赐祝福、安慰之心、神名。学者可用鼓舞激励之策、生命活性法、显灵之章。",
            "占星可用吉星相位、先天禀赋。贤者可用均衡诊断、灵橡清汁。",
            "显灵之章、均衡诊断只在技能已变换时使用，不会为了跨队治疗主动开启炽天附体或均衡。",
            "关闭此项后仍可使用救疗、医术、福星、诊断等基础单体治疗。康复和复活分别由各自的开关控制。",
        ],
        Scope: "默认开启，需要先启用「跨小队自动治疗」。");

    internal static readonly HelpTopic AllianceHealToFull = new(
        "触发后补至满血",
        "外队成员达到阈值并收到治疗后，即使血量已回到阈值以上，仍可继续补至满血。",
        [
            "每次确认治疗后保留 15 秒续疗时间。满血或倒地后结束，其他成员仍按剩余血量百分比排序。",
            "本队优先、射程、视线和留蓝条件不变。关闭后每次施法都按外队阈值筛选。",
        ],
        Scope: "默认开启，仅影响跨小队自动治疗。");

    internal static readonly HelpTopic AllianceHealingThreshold = new(
        "外队治疗血量阈值",
        "按剩余血量百分比判断外队成员是否需要治疗，不影响本队治疗条件。",
        [
            "在「治疗与支援 → 跨小队自动治疗」拖动滑条，松开后保存。默认 50%，可调范围为 1% 到 100%。",
            "首次治疗只考虑技能可及、血量不超过阈值的外队成员，优先治疗剩余血量百分比最低的一人。设为 100% 也只治疗受伤的成员。",
        ],
        Scope: "仅在开启「跨小队自动治疗」后生效。");

    internal static readonly HelpTopic ManualLock = new(
        "锁定当前目标与解除锁定",
        "手动指定或解除自动循环优先使用的目标。",
        [
            "在可操作的 PvE 场景开启手动目标优先，选中敌人或队友，再点「锁定当前目标」。查看下方状态确认锁定结果。",
            "点「解除锁定」、按游戏的取消目标键或输入 /targetpriority release。解除锁定不会修改两个开关，目标栏清空后的选敌由「不选中目标时自动攻击」控制。",
        ],
        Commands: ["/targetpriority lock", "/targetpriority release", "/targetpriority status"]);

    internal static readonly HelpTopic TargetDeathRelease = new(
        "目标死亡后自动解除锁定",
        "当前锁定的目标死亡时，自动解除手动锁定并清空目标栏。",
        [
            "在「PvE 战斗 → 手动目标优先」里勾选「目标死亡后自动解除锁定」。此项默认关闭，会记住你的选择。",
            "若已开启「不选中目标时自动攻击」，已启动的循环可以继续为攻击技能选敌。另开「PvE 自动普攻」后，战斗中可能暂时选中下一个敌人。",
            "短暂不可选或出范围会保留锁定。主目标持续丢失或锁定的敌人持续脱战，也会解除锁定。",
        ]);

    internal static readonly HelpTopic IncomingAutoTarget = new(
        "受击时自动选中攻击者",
        "控制游戏在没有选中目标时，受敌对技能影响后是否自动选中施放者。",
        [
            "在「PvE 战斗 → 受击选敌」里勾选或取消此项。这里直接读写角色设置中的「遭受敌对性质技能时自动选中目标」。",
            "键鼠和手柄各自保存这个选项。若两种模式都会使用，可以切换操作模式后分别设置。",
        ],
        Scope: "发动敌对技能时的自动选中是角色设置中的独立选项。");

    internal static readonly HelpTopic MovementCast = new(
        "移动与咏唱协调",
        "在「移动与寻路 → 移动与咏唱协调」分别设置何时推迟自动读条、何时为躲避机制中断当前吟唱。",
        [
            "「移动或躲避时推迟自动读条」在施法前检查角色移动和 BossMod 的走位提示。只推迟已识别的自动读条，手动技能和瞬发技能照常起手。/castcoord on 和 off 只控制这一项。",
            "「机制避险优先于吟唱」默认开启，可单独关闭。请在 BossMod Reborn 启用完整自动移动并跟随自己。无需开启推迟自动读条或智能位移避险。",
            "PvE 中，只有确认当前机制危险和躲避时限后，才会判断是否需要打断。来得及就读完，能滑步就滑步。再等就来不及躲避时，会中断普通战斗吟唱，包括你手动开始的吟唱，让原有走位生效。离开危险后恢复正常施法。",
            "若其他插件将读条显示为零秒，AETHER GHOST 会按已发出技能的原生时长估算。每次判定及收到的技能效果记在 AETHER GHOST 配置目录的 cast-escape.csv 中。请求中断不代表服务器已确认取消。",
            "手动走位仍由你控制。普通追敌和跟随不会触发打断。此项不处理道具、传送、交互或特殊动作。未识别的机制仍需手动躲避。",
        ],
        Scope: "移动与咏唱协调、手动目标优先、收刀暂停和危险位移技能拦截共用内置技能接口。若独立版 MovementCastCoordinator 正在运行，工具箱会让出控制。以下命令仅在内置接口已接入时由工具箱提供。PvP 按键选敌与智能位移由 DREDGEN 单独处理。",
        Commands: ["/castcoord status", "/castcoord on", "/castcoord off"]);

    internal static readonly HelpTopic MeleePositionals = new(
        "近战自动身位协调",
        "把 WrathCombo 预测的侧面或背面需求交给 BossMod，在躲避机制和保持攻击距离的同时尽量满足身位。",
        [
            "在 WrathCombo 或 Rotation Solver Reborn 中开启一套近战循环，确认 BossMod 已允许自动移动。无需开启 BossMod 的职业输出循环。",
            "进入「移动与寻路 → 近战自动身位」，勾选「启用近战自动身位协调」，确认下方已勾选当前职业。首次使用时总开关默认关闭。",
            "在 PvE 战斗中选中需要身位的敌人。查看本页状态，确认是否收到预测或正在等待移动条件。RSR 只参考已经核对目标的下一次 GCD。无法确定下一招时等待。",
            "你手动移动、其他插件正在寻路，或工具箱因视线受阻而接近目标时，会暂停身位调整。真北生效、敌人没有身位要求或正在攻击你时，也会暂停。",
        ],
        Scope: "技能仍由 WrathCombo 选择，实际路线由 BossMod 规划。优先避开已识别的机制，身位可能无法满足。请留意未识别的危险，必要时手动走位。");

    internal static readonly HelpTopic MeleePositionalSolo = new(
        "未选中目标时自动跟随唯一敌人的身位",
        "需要先开启近战自动身位。未选中目标时，可跟随 WrathCombo 正在攻击的唯一敌人调整站位，不改变游戏目标。",
        [
            "默认勾选。BossMod 只识别到一个可攻击的敌人、该敌人已进入战斗且 WrathCombo 的身位预测与其一致时才生效。",
            "选中队友、多敌或借用目标期间让出控制。因机制或自动循环丢失目标时，唯一敌人稳定 150 毫秒后会重新检查。手动取消的目标默认跳过，可在下方单独开启。",
            "页面会区分 BossMod 候选、手动取消、WrathCombo 暂无预测和预测目标不一致。只有一个敌人也可能暂时没有需要身位的技能。",
            "游戏数据标为全向或当前无需身位的目标会跳过。地形限制导致侧背不可达时，仍由 BossMod 规划安全路线。",
        ]);

    internal static readonly HelpTopic MeleePositionalIncludeCleared = new(
        "手动取消的目标也参与身位判断",
        "默认关闭。需要开启近战自动身位和「未选中目标时自动跟随唯一敌人的身位」。",
        [
            "开启后，即使你主动取消了目标，只要目标栏为空、该敌人是唯一可攻击的候选且稳定至少 150 毫秒，工具箱就会重新检查 WrathCombo 的身位预测。",
            "只影响身位判断，不会重新选中或锁定敌人。手动移动、选中其他目标、出现多个候选或需要躲避机制时仍会让行。",
            "战斗中可以随时切换。关闭后，本场已手动取消且尚未重新选中的目标会再次被跳过。",
        ]);

    internal static readonly HelpTopic MeleePositionalsInAutoDuty = new(
        "AutoDuty 运行期间协调身位",
        "决定跑本时是否继续把 WrathCombo 的身位预测交给 BossMod。",
        [
            "勾选后，AutoDuty 运行期间也可以协调身位。需要让 BossMod 负责战斗移动。",
            "如果已有其他插件在跑本时安排身位，可以取消勾选。AutoDuty 结束后，仍按总开关和职业选择处理。",
        ]);

    internal static readonly HelpTopic MeleePositionalLead = new(
        "身位调整时机",
        "设置距离身位技能还有几个公共冷却周期（GCD）时开始考虑换位。",
        [
            "默认选「提前 1 个 GCD」，仅在下一次公共冷却技能有身位要求时开始调整。",
            "经常来不及换位时可选提前 2 或 3 个 GCD。实际提前量取决于 WrathCombo 何时能预测到该技能。若换位过早或过于频繁，请调回 1。",
        ]);

    internal static readonly HelpTopic MeleePositionalBuffer = new(
        "身位边界余量",
        "设置 BossMod 在侧面与背面的分界线内侧优先留出多少距离。",
        [
            "默认选 0.5 米。目标稍微转向就丢身位时，可以尝试 1.5 米或 3 米。",
            "想减少来回移动时可以选 0 米。此时允许贴着边界站位，仍会考虑身位要求。",
        ],
        Scope: "余量只影响站位偏好，不能扩大技能攻击距离。");

    internal static readonly HelpTopic MeleePositionalJobs = new(
        "自动身位适用职业",
        "分别选择需要协调身位的近战职业。",
        [
            "默认勾选武僧、龙骑士、忍者、武士、钐镰客和蝰蛇剑士。取消勾选某个职业后，使用该职业时暂停调整。",
            "勾选的职业会优先走位，再由 WrathCombo 判断真北。蝰蛇能走位时推迟强碎灵蛇前的真北，在盘蛇前按实际侧背复核。手动真北和固定起手不变。",
        ]);

    internal static readonly HelpTopic SmartEvade = new(
        "智能位移避险", "按 BMR 的避险路线选择职业位移。近战职业同时开启射程协调时，也可用对敌突进返回近战范围。",
        [
            "在「移动与寻路 → 智能位移避险」开启。需要已适配的 Reborn，启用完整移动、跟随自己并关闭跟随目标。手动移动、读条、选地、排队、击退和强制站位时让行。",
            "只向安全侧移动。确认地形、场地边界、沿途和落点危险，目标位移只用位置稳定的本队成员或当前已交战敌人。方向技沿人物当前朝向判断，不代转镜头。",
            "回近战时，只有本人近期打中过该敌人、BMR 已朝它走、沿途和落点都安全且预计能省至少 0.3 秒，才考虑蛇行等对敌突进。选中队友时只走路。",
            "机工、学者、占星和召唤仅使用紧急冲刺。未知机制、地形变化、延迟或目标突然移动仍可能导致受伤。",
        ]);
    internal static readonly HelpTopic EvadePrefer = new(
        "优先使用位移", "开启后步行来得及时也可使用能更快到达安全侧的位移。本项只调整危险区内的避险时机。",
        ["关闭时只在预警时间明确且步行来不及时尝试避险位移。回近战另按预计节省的时间判断。"]);
    internal static readonly HelpTopic EvadeReserve = new(
        "为避险保留一层充能", "BMR 自动移动可用时，限制 WrathCombo 常规自动循环和回近战突进用光当前等级的多层位移。",
        ["手动技能、固定起手、单层技能与紧急避险可用最后一层。共享充能的交剑也受保护。不会改写其他插件的配置。"]);
    internal static readonly HelpTopic EvadeSprint = new(
        "来不及时允许紧急冲刺", "没有可靠位移且步行来不及时，允许使用战斗冲刺。由 BMR 继续选路。",
        ["在「移动与寻路 → 智能位移避险」设置，独立于同页的「自动冲刺」。不会因为开启优先位移而提前浪费冲刺。"]);
    internal static readonly HelpTopic EvadeLog = new(
        "位移避险诊断日志", "卫月日志中搜索「智能位移避险」。",
        ["记录选择依据、技能、预计位移、提交结果、请求序号与游戏效果。技能回执无法证明避开了伤害。"]);
    internal static readonly HelpTopic CliffJump = new(
        "安全落脚点自动跳跃", "悬崖保护拦住短缺口时，尝试沿移动方向跳到已确认的安全落脚点。",
        ["神龙下层检查九格平台，允许中心与四角之间双向跳跃。空中限制偏离落脚点的危险输入，无法确认落点时保留拦截。",
         "保持朝落脚点移动。未知地形、延迟或强制击退仍可能造成坠落。"]);

    internal static readonly HelpTopic MaintainCombatRange = new(
        "按下一招协调射程与身位",
        "AETHER GHOST 根据下一招的原生射程、侧面或背面要求给出站位偏好，BossMod Reborn 优先处理机制和避险。",
        [
            "默认开启。需要 Reborn 自动移动跟随自己，关闭 Reborn 的跟随目标，避免再次追随任意选中对象。无需开启自动普攻。",
            "单体优先读取 WrathCombo 的下一招，缺失时参考同目标近期攻击和职业主循环射程。投盾等垫招按主连招恢复距离，远程爆发按实际技能计算。",
            "副本内开启自动循环时，首击超距或攻击中断也可接近已交战的敌人。需要明确的循环候选或本人仇恨，并由 BMR 确认可攻击。不会因单纯点选而追随。",
            "近战职业即使已在射程内，也会建议 BMR 从机制允许的位置中优先选近战点。直路危险可绕行，近战圈被封锁时优先避险。选中队友时可按近期本人伤害跟进敌人，不切换目标。",
            "群攻和身位沿用各自开关。手动走位、读条、改选其他敌人和强制机制优先。回近战突进还需开启「智能位移避险」。",
        ],
        Scope: "在「移动与寻路 → BossMod 联动」设置。只提交本帧的移动偏好，不改预设和技能队列。");

    internal static readonly HelpTopic AutoAoePosition = new(
        "群攻自动站位",
        "在 PvE 中，根据 WrathCombo 预计使用的群攻技能，让 BossMod 在安全路线上选择能覆盖更多优先目标的位置。",
        [
            "先启用 WrathCombo 自动循环和 BossMod 自动移动，再到「移动与寻路 → 群攻自动站位」勾选开关。此项默认关闭，支持 AutoDuty 的 Passive 模式。",
            "遇到一群敌人时，可在本页查看站位判断。工具箱会估算以自身为中心的圆形攻击和已适配的扇形、直线攻击能覆盖多少敌人。以目标为中心的溅射攻击不会触发换位。",
            "手动移动、读条或需要躲避机制时，群攻站位会让行。手动锁定后使用单体循环、两名敌人时切换单体循环也会暂停群攻站位。",
        ],
        Scope: "工具箱只向 BossMod 提供站位偏好，不改选敌、施法或移动预设。敌人移动和技能伤害衰减都会影响结果，命中更多敌人不保证总伤害最高。");

    internal static readonly HelpTopic CliffGuard = new(
        "悬崖保护",
        "检查 PvE 副本中的地面移动。即将越过已知外沿或走向探测到的悬空处时停止这次平移。通常只在战斗中生效。",
        [
            "在「移动与寻路 → 悬崖保护」开启总开关。默认只拦截没有检测到手动输入的移动。走向场内和沿边移动仍可进行。",
            "神龙三种难度会按当前台面切换边界。梦幻和幻巧战下层按地图编号检查已碎地板，裂纹格仍可走。完整识别时显示 9/9，未识别到地板时只检查外沿。爬尾、上背和换台离开台面时暂停。各难度单独适配，完整列表见项目说明中的「悬崖保护」。",
            "禁忌城邦玛哈的奥兹玛主场地在开战前也会检查圆环内外缘和三座相连的平台。离开主场地或击败奥兹玛后停止检查。",
            "状态栏会提示当前副本是否受支持。遇到持续试图越界的路线，请暂停对应的自动移动插件或手动调整路线。",
        ],
        Scope: "仅检查经过普通步行接口的输入。绕过这个接口的移动、强制击退、传送、未适配的破洞、断板和阶段缩圈不在保护范围。帧率、延迟和惯性都会影响结果。");

    internal static readonly HelpTopic CliffGuardOutOfCombat = new(
        "非战斗时也生效",
        "开战前和脱战后继续检查已登记边界或可探测的地面，收刀时也生效。默认关闭，需先启用悬崖保护。",
        [
            "只勾选此项时，保护范围延伸到非战斗时的自动地面移动。要检查手动移动或位移技能，请分别勾选对应选项。",
            "未勾选时通常只在战斗中生效。玛哈奥兹玛的主场地仍在开战前保护。",
        ],
        Scope: "仅限已确认的平台。切图、过场、骑乘、死亡和强制改变移动方向时暂停。需要从边缘离开时，可临时关闭保护。");

    internal static readonly HelpTopic CliffGuardProbe = new(
        "探测前方地面和位移落点",
        "默认随悬崖保护启用。在讨伐歼灭战、大型任务等副本中，即使没有登记场地边界，也会检查前方是否有地面。",
        [
            "先确认脚下是实地，再向下探测 6 米。走路会复核前方和侧面。位移技能会复核落点及两侧。",
            "开战前、手动移动、位移技能仍分别受各自开关控制。若副本需要主动跳下高台，可以临时关闭本项。关闭后仍检查已登记的场地边界。",
            "神龙与玛哈奥兹玛使用各自的多层场地规则。缇坦妮雅两种难度在首领离场时仍检查四条边界。",
        ],
        Scope: "无法区分安全落差与致死落差。下方有碰撞地面、强制击退或传送时可能无法拦截。");

    internal static readonly HelpTopic CliffGuardManual = new(
        "同时拦截手动移动",
        "勾选后，键盘、手柄、双鼠标键和自动跑也参与外沿检查。",
        [
            "此选项默认关闭，依赖悬崖保护总开关。手动和插件输入同时出现时，工具箱优先按手动输入处理。",
            "拦截仅针对当前朝外的一步，不锁定人物或视角。需要主动出界时请先关闭此项。",
        ]);

    internal static readonly HelpTopic CliffGuardDash = new(
        "拦截危险位移技能",
        "预测已适配技能的落点。确认落在平台外或神龙梦幻与幻巧战下层已碎格时，拒绝这次技能请求。",
        [
            "开启悬崖保护后可独立勾选，对手动和自动发出的技能请求都生效。无需勾选手动移动保护。",
            "按朝向位移的技能每帧预测落点。危险时暂时禁用，转向或移动至落点安全后解除。按键或排队时检查，实际执行时再检查一次。不会重置冷却。",
            "目标突进和远离目标的后跳按目标位置判断，地面指定技能在选定地点后检查。落点不明确时放行。",
            "状态栏会报告最近被拦截的技能编号。使用独立版移动与咏唱协调时，工具箱的内置技能接口会让出控制。",
        ],
        Scope: "方向受其他插件或技能效果临时调整时，预测可能不准。不会阻止敌人强制位移。仅检查落点，不检查位移途中经过的缺口。");

    internal static readonly HelpTopic CliffDashDirections = new(
        "位移方向判断",
        "选择按朝向位移的技能，再指定它实际会往哪边移动。每个技能单独保存，选回自动即可恢复该技能的默认判断。",
        [
            "自动按技能原方向计算，例如回避跳跃按角色后方 15 米。不会自动读取其他插件的改向设置。",
            "角色前方和后方以角色面朝方向为准。镜头前方指沿镜头看向的方向，镜头后方指朝镜头所在的一侧移动。",
            "若其他插件让回避跳跃朝镜头看向的方向跳，请选镜头前方。选的是最终位移方向，无需再把后跳反转一次。无法读取镜头时按技能原方向判断。",
        ],
        Scope: "只改变落点预测，不控制角色转向。目标突进、远离目标、移动输入和地面指定类技能沿用各自的判断。选错方向可能漏拦或误拦。");

    internal static readonly HelpTopic AdaptRoleActions = new(
        "职能技能自动切换",
        "把职能、复活或盾姿技能拖到普通或十字热键栏，按职业和等级显示同组技能。默认开启。",
        [
            "在「PvE 战斗 → 职能技能自动切换」查看对应表。跨职业共用同一个格子时，请使用游戏已设为共享的栏。独立栏只处理本职业已有的按钮。",
            "例如放入内丹后，切坦克显示退避，切治疗显示营救。没有对应技能、等级不足或青魔法未装备时，显示原生「目标·禁止」图标。它只占位，不执行标记指令。",
            "其他组包括亲疏自行和沉稳咏唱，铁壁、浴血和昏乱，雪仇和醒梦，插言、伤头、即刻咏唱和扫腿，挑衅和伤腿，下踢和伤足。",
            "复活组包括复活、复生、生辰、复苏、赤复活和天使低语。盾姿组包括钢铁信念、守护、深恶痛绝、王室亲卫和强力守护。解除盾姿沿用游戏原生变招。",
            "共 7 组职能技能，复活和盾姿各自单独成组。同组技能的冷却、目标与用途可能不同，请看清图标再按。",
        ],
        Scope: "只有这 9 组会切换技能。其他非本职业技能只显示禁止图标。本职业技能的正常冷却、宏、物品、特殊栏和 PvP 栏保持原样。关闭后恢复仍由 AETHER GHOST 切换的格子。");

    internal static readonly HelpTopic JobGaugesBehindUi = new(
        "职业量谱置底",
        "当职业量谱与其他游戏界面重叠时，尝试让其他界面显示在量谱上方。",
        [
            "在「窗口管理 → 界面层级 → 职业量谱置底」勾选「将职业量谱放在其他游戏界面下方」。首次使用时默认关闭。",
            "切换到有职业量谱的职业，打开一个与量谱重叠的游戏窗口，查看显示顺序和本页状态。需要停止调整时取消勾选。",
        ],
        Scope: "仅调整游戏原生职业量谱。插件绘制的量谱和单独控制显示顺序的特殊界面可能不受影响。");

    internal static readonly HelpTopic MinimapOrder = new(
        "小地图层级", "选择原生小地图与普通游戏窗口重叠时的显示顺序。",
        ["在「窗口管理 → 界面层级 → 小地图层级」选择显示顺序。「原版机制」交还游戏管理。「始终置顶」使小地图覆盖普通界面。「始终置底」让小地图位于普通界面下方，无需等窗口重叠。",
         "不改窗口位置、缩放和焦点。切回原版或卸载时，尝试还原同一个小地图原有的层级和顺序。"],
        Scope: "DREDGEN 的战术小地图和局内雷达直接跟随此选项。置底时自绘地图会为游戏窗口、量谱和可见热键图标留出位置。系统弹窗及卫月插件窗口有各自的显示顺序。");

    internal static readonly HelpTopic QuickPanelOnTop = new(
        "快捷面板置顶",
        "尝试将原生快捷面板放到消息窗口上方。旧版测试期间出现过原因未明的闪退，新方式尚待实机验证，建议暂时保持关闭。",
        [
            "「窗口管理 → 界面层级 → 快捷面板置顶」中的「尝试将快捷面板放在消息窗口上方」默认关闭。可与职业量谱置底分别设置。",
            "使用 /快捷面板 打开原生面板。确认双方层级符合要求后，仅尝试升一层，后续只读复查。取消勾选或卸载时会尝试恢复原层级。",
        ],
        Scope: "只调整快捷面板本体，不抢焦点，不改热键栏和面板设置页。系统弹窗、更高层界面和卫月窗口仍可能遮挡面板。");

    internal static readonly HelpTopic WaitForFirstCountdown = new(
        "等待首次倒数",
        "每次进本后，暂停由 AETHER GHOST 管理的自动操作，直到游戏内首次开怪倒数完整结束。默认关闭。",
        [
            "在「PvE 战斗 → 等待首次倒数」开启此项，并在开关下方查看当前状态。无人发起倒数时会一直暂停，直到关闭此项或离本。",
            "中途取消倒数会继续等待下一次完整倒数。拔刀、选中目标、进入战斗或运行 AutoDuty 都不会提前结束等待。",
            "如需提前开盾姿或施放增益，请同时开启「收刀暂停」和下方的「倒数中拔刀允许非攻击准备」。",
            "倒数完整结束后，自动操作按原设置继续，仍遵循「收刀暂停」等设置。同一副本内团灭后无需再次倒数，重新进本时会重新等待。",
        ],
        Scope: "适用于任何副本，仅管理 AETHER GHOST 主动发起的操作及已接入的自动战斗功能。手动按键、DREDGEN 和未接入的插件不受影响。");

    internal static readonly HelpTopic AllowCountdownPreparation = new(
        "倒数中拔刀允许非攻击准备",
        "首次开怪倒数进行中，允许已拔刀的角色自动开盾姿、冲刺、治疗或施放增益。默认关闭。",
        [
            "同时开启「PvE 战斗 → 等待首次倒数」和「PvE 战斗 → 收刀暂停」，再开启此项。仅拔刀而没有开始游戏倒数时，自动操作仍会暂停。",
            "倒数中收刀或取消倒数，准备动作也会立即暂停。倒数正常结束后，自动操作按原设置继续。",
            "倒数期间仍拦截自动普攻和攻击技能。已接入插件的动作若无法确认属于非攻击准备，也会继续暂停。",
        ],
        Scope: "适用于任何副本中由 AETHER GHOST 管理的自动操作。手动按键、DREDGEN 和未接入的插件不受影响。");

    internal static readonly HelpTopic SheathedMovement = new(
        "同时暂停 BossMod 自动移动", "默认关闭。收刀暂停循环时，仍允许 BossMod 按原设置移动和躲避机制。",
        ["开启后，收刀暂停生效期间也暂停 BossMod 的移动和转向，可能影响自动避险。首次倒数保护独立生效。",
         "不改变 BossMod 预设，不限制任务对话、渡船、大水晶或跨服。"]);

    internal static readonly HelpTopic JoinPartyAttack = new(
        "同小队成员攻击时同步参战", "默认开启。收刀时收到本小队队员对交战敌人的伤害效果，就允许已启用的 PvE 自动循环跟进。",
        ["在「PvE 战斗 → 收刀暂停」设置。最近五秒内的伤害有效，连续攻击会延长。只认当前队员，不认自己、友方其他小队、选中目标或治疗。",
         "目标死亡、换区、骑乘和倒数等待时不触发。不会强行改目标或开启已关闭的循环，攻击范围由当前循环决定。"]);

    internal static readonly HelpTopic SheathedAutomation = new(
        "收刀时暂停自动操作",
        "收刀时暂停已适配的 PvE 自动循环和战斗选敌。不会阻止任务对话、渡船、大水晶或跨服。",
        [
            "进入「PvE 战斗 → 收刀暂停」，勾选「收刀时暂停自动循环」。BossMod 自动移动可以单独设置。拔刀后按各插件的原设置继续。默认开启的「同小队成员攻击时同步参战」允许收刀时跟进本队攻击。手动移动、选敌、拔刀和放技能照常。",
            "开启手动目标优先后，手动锁定有效敌人可暂时解除收刀暂停。何时开始攻击由原循环的设置决定。",
            "用 AutoDuty 跑副本、等待进本、循环刷本，或用它的「移动／寻路」去兵营、旅馆、地图旗标等地点时，会跳过收刀暂停。",
            "QST（Questionable）执行任务，或 SPARROW、MappingTheRealm、vnavmesh、Navex 正在算路或移动时，跳过收刀暂停。活动结束后按当前拔刀状态重新判断。仅加载插件或打开窗口时仍会正常检查武器。",
            "游戏自动收刀也会触发这项功能。「PvE 战斗」页会显示当前是收刀暂停，还是有任务或路线在运行。",
            "同场复活后立即让出机制走位。「生还」期间暂缓自动循环，必要的避险位移仍可使用。保护结束后，若阵亡前已放行且仍在战斗，起身时的收刀不会卡住原循环。再次拔刀后恢复通常规则。",
            "「等待首次倒数」独立生效。以上操作即使能跳过收刀暂停，也不能结束倒数等待。",
        ],
        Scope: "适用于已接入的 BossMod 和 WrathCombo PvE 自动操作。活动例外取决于能否读到对应插件的运行状态。已提交给游戏的动作仍会结算。");

    internal static readonly HelpTopic WrathTankTarget = new(
        "坦克仇恨与移动选敌",
        "盾姿开启后，移动或站定时都能优先补仇恨。",
        [
            "在「PvE 战斗 → 坦克仇恨与移动选敌」启用开关。盾姿开启时，优先接手仇恨明确在非坦队友身上的敌人，再选能打到的未参战怪。",
            "多坦队伍会核对敌视榜。其他坦克已持有的怪和归属不明的怪按普通输出处理。跑动时会补打自己正在拉、近期被队友集中攻击的怪。",
            "已进入战斗时，远程技能够得着更需要补仇恨的目标，可以替代一次近战公共冷却技能。停稳且无仇恨需要补时，恢复选最近的可攻击敌人。",
            "手动锁定和任务临时目标仍优先。关闭此开关后，WrathCombo 会立即继续使用原有的选敌偏好。",
        ],
        Scope: "适用于 PvE 坦克和已接入的 WrathCombo 自动敌对目标技能。自身中心和地面选点技能沿用原有规则。");

    internal static readonly HelpTopic PveAutoAttack = new(
        "PvE 自动普攻",
        "进入 PvE 战斗后，尝试对普攻射程内的敌人开启普通攻击。开关下方显示已确认的普攻次数和伤害。",
        [
            "在「PvE 战斗 → 战斗目标」开启此项。目标栏为空时，优先选中自动循环正在攻击的敌人。若它不在普攻范围内或无法确认，则从射程内已参战的敌人中选择。暂选的敌人会显示在目标栏。",
            "手动选中敌人后只对它尝试普攻，超出射程时等待。选中队友、其他友方或互动对象时暂停，目标栏保留你的选择。",
            "手动清空目标后等待 2 秒再选敌。脱战或关闭开关时，只清除本功能暂选的目标。",
        ],
        Scope: "默认关闭。遵循收刀暂停和锁血目标设置，PvP 中不运行。");

    internal static readonly HelpTopic InvincibleTarget = new(
        "处理无敌目标",
        "让自动循环改打可攻击的目标，或等无敌结束后继续。",
        [
            "自动选敌会跳过明确无敌的目标。手动锁定的敌人无敌，或当前所有候选敌人都明确无敌时，自动循环会暂停。无敌解除后自动恢复。",
            "适用于已适配的 WrathCombo 和 BossMod 自动循环，使用 WrathCombo 已装版本的无敌判定。游戏手动技能仍照常。",
        ]);

    internal static readonly HelpTopic HpFloor = new(
        "跳过零血和锁血怪物",
        "PvE 自动循环改打其他敌人。只剩锁血怪物时停手，仍可治疗队友。",
        [
            "零血和达到已知锁血线的特定敌人立即跳过。其他敌人需要多次被玩家命中，实际血量仍保持不变。只剩 1 点血时会更快确认。满血、带护盾的敌人和木人不做锁血推断。",
            "确认后解除该怪物的攻击锁定。血量变化、转场或脱战后重判。15 秒无人命中会放行正常循环复查。群攻打其他敌人时仍可能波及它。",
            "仅在 WrathCombo 自动循环运行、坦克开盾姿且确认非坦队友持续持有仇恨时，尝试用「挑衅」接回锁血怪。仇恨不明或另一坦克拉稳时不会抢怪。",
        ]);

    internal static readonly HelpTopic WorldVisit = new(
        QuickWorldVisit.Title,
        "按地区传送、回住宅或旅馆、去军营或交军票，也能跨服、回原服和前往旗标。",
        [
            "点击侧栏底部的「轨道转移」、窄窗口顶部的地球图标，或输入 /agtravel 打开旅行页。可搜索、收藏已解锁的大水晶，按当前报价传送。组队时也可自己传送，队友可以接受或忽略游戏邀请。不许付款时会拦截收费传送。",
            "在传送页按地区筛选大水晶，也能直达个人房屋、部队房屋和个人公寓。住宅只显示当前角色可用的报价。跨服页按原大区分组，服名与访问资格以游戏列表为准。",
            "在「按址前往」选择服务器、主城与住宅区，填写区号（1–30）和房号（1–60）。例如 /agtravel house 太阳海岸 海都 1 31。地面骑乘时先下马，需要时先跨服，再经主城大水晶和住宅区小水晶前往门外。飞行中请先着陆，需已解锁相应传送。不会进屋。",
            "「按址前往」的地址表单下方是「收藏与备注」和「历史记录」。点行内「前往」直接出发，点地址文字只回填。两份列表都能直接收藏、取消收藏和编辑备注，点击「备注」后核对门牌再保存。收藏不限条数，可按备注、服务器、住宅区或门牌查找。历史上限按角色设置，默认 10 条，调低时先确认要移除的记录。清空历史不影响收藏和备注。取消收藏保留备注，编辑时留空保存可删除备注。",
            "在「大国防联军」选择主城。前往所属军团的兵营时会尝试进门，其他军团停在门口。交军票只到人事负责人旁，不提交装备。",
            "回旅馆可自动选择或指定目的地。优先由 SPARROW 带路至前台，寻路失败或不可用时可改用探路者。AETHER GHOST 核实接待员和菜单后办理入住。",
            "输入 /agworld 打开跨服。优先使用 SPARROW 和游戏原生选服界面。自动模式在三大主城优先使用本城大水晶，其他区域默认前往海都。SPARROW 可通过已核实的免费出口步行换区。跨区沿用旗标费用设置，允许付费时可能消耗普通传送费。",
            "点击「收藏」后，可在「快捷键与热键栏 → 热键栏」把专属跨服按钮拖至空位。回原服按当前角色的原始服务器判断。只会复用相同宏或经本页授权创建个人宏。",
            "AETHER GHOST 读取游戏原生服务器列表，只选择本次目标。若已直接排队就等待游戏反馈，不再点击。战斗、手动移动、取消键或新的手动技能会让 AETHER GHOST 停止。游戏受理后可能仍会继续排队，取消排队请用原生界面。",
        ],
        Commands: ["/agtravel", "/agtravel house", "/agtravel tp 水晶名", "/agtravel inn", "/agtravel flag", "/agtravel stop", "/windowfix travel", "/windowfix world", "/agworld 太阳海岸", "/agworld home", "/agworld stop"]);

    internal static readonly HelpTopic Navigation = new(
        "统一寻路管理",
        "查看探路者、SPARROW、MappingTheRealm（MTR）、vnavmesh 和 Navex 的状态，为工具箱的视线接近选择引擎。",
        [
            "前往旗标可从「快捷键与热键栏」拖出。面板、热键栏和 /agflag 共用一个开关，再按一次可停止行程和待恢复的路线。手动移动后自动续行。",
            "使用 SPARROW 时，根据风脉解锁和当前飞行权限自动起飞，近距离也适用。确认可落脚后自动降落，可选抵达后下马。已潜水时仅前往同区同层旗标。",
            "已骑乘时沿用当前坐骑。可指定已解锁坐骑或使用坐骑轮盘。只能走地面时，超过 35 米才自动骑乘。",
            "同城和同一住宅小区内会比较直达与免费传送网。旗标没有小区号，先进入目标小区，再前往主区或扩建区。",
            "最短耗时优先快，最低费用优先省钱，两者都可能自动消耗金币。不许付款时只走免费路线，AETHER GHOST 可使用零报价的普通大水晶。",
            "组队不影响大水晶传送。需要更换服务器时，组队期间使用游戏原生跨界菜单，避免探路者自动退队。",
            "自动接近优先 SPARROW，其次是 Navex、vnavmesh 和 MTR。也可限定为仅使用 MTR 或 vnavmesh。普通旗标路线优先使用 SPARROW 和游戏交通，寻路失败或不可用时可改用探路者。禁止付款时不调用探路者。",
            "切换引擎前先确认原路线已释放。其他路线正在运行、暂停或状态不明时，自动接近和身位、群攻站位建议会让行。",
            "不接管第三方插件的路线。手动移动或点击停止会结束本次接近，仅取消能确认属于工具箱的路径。",
        ],
        Scope: "引擎选择只影响 PvE 视线接近。SPARROW 可步行换区，AETHER GHOST 可按费用设置传送到目标区域或相连区域的普通大水晶。",
        Commands: ["/agflag", "/agflag stop"]);

    internal static readonly HelpTopic BlockedSight = new(
        "视线受阻时自动接近",
        "自动攻击因视线受阻而中断时，沿已检查的地面路径短距离接近敌人，单次最多 10 米。",
        [
            "需要兼容的 WrathCombo 判断视线。可在「移动与寻路 → 统一寻路管理」选择自动模式、仅 MTR 或仅 vnavmesh。允许换目标时优先改打可及目标。仅超出射程不会触发追击。",
            "恢复可攻击、手动移动、目标变化或超时时结束本次接近。AutoDuty、QST、Lifestream、BossMod AI 或已有导航正在控制移动时，工具箱会让行。",
        ]);

    internal static readonly HelpTopic SingleTarget = new(
        "锁定敌人时使用单体循环",
        "让 WrathCombo 在手动锁定敌人期间按单体循环选技能。",
        [
            "先开启「手动目标优先」，再勾选「让 WrathCombo 对锁定目标使用单体循环」。",
            "锁定可攻击的敌人后生效。解除锁定、暂停自动操作或任务借用目标时，该规则暂停。",
        ],
        Scope: "只影响 WrathCombo 的循环选择。单体循环中仍可能包含带范围伤害的技能。");

    internal static readonly HelpTopic TwoEnemies = new(
        "两只敌人时切单体",
        "WrathCombo 自动选敌时，连续 5 秒只有相同的两只有效敌人，才按所选规则改用单体循环。",
        [
            "在「PvE 战斗 → 战斗目标」选择距离最近或剩余 HP 最少的敌人。选「关闭」可停用。",
            "手动锁定和任务临时目标优先。候选变化会重新计时。坦克还需确认两只都在攻击自己，且自己持有最高仇恨。",
        ]);

    internal static readonly HelpTopic TankStance = new(
        "进本自动开盾姿",
        "进入 PvE 副本后，尝试开启当前坦克职业的盾姿。",
        [
            "在「PvE 战斗 → 进本盾姿」勾选进本自动开盾姿。使用坦克职业进本，待过图和剧情结束后检查盾姿。",
            "确认已开盾姿后，同一角色、区域和盾姿技能下不会持续补开。需要换坦时仍可手动关闭。",
        ]);

    internal static readonly HelpTopic Sprint = new(
        "PvE 自动冲刺",
        "仅在非战斗状态下移动时自动使用可用的冲刺。",
        [
            "在「移动与寻路 → 自动冲刺」开启非战斗冲刺。技能排队、动作锁定或施法期间会等待。",
            "站着不动或战斗中会保留冲刺。持续移动时，冷却结束后也会自动使用。",
        ]);

    internal static readonly HelpTopic SheathedSprint = new(
        "仅在收刀状态下自动冲刺",
        "限制自动冲刺的施放时机，拔出武器时保留冲刺。",
        [
            "先开启 PvE 自动冲刺，再勾选此项。此时还需收刀，非战斗时移动才会触发。",
            "此限制与「收刀暂停」独立，也不会限制手动使用冲刺。",
        ]);

    internal static readonly HelpTopic TankHealing = new(
        "坦克无敌治疗",
        "为战士、暗骑、绝枪分别设置无敌剩余几秒时恢复自动单体治疗。",
        [
            "在「治疗与支援 → 坦克无敌治疗」设置，范围 0 至 10 秒，精度 0.1 秒。调大可提早允许治疗，0 秒等状态结束。仍需符合原循环的血量、射程和技能条件。",
            "暗骑分三个阶段。默认等「行尸走肉」触发或结束，再按「死而不僵」或「出死入生」各自的倒计时判断。",
            "提前救援只影响「死而不僵」。体力不超过 25% 且剩余不超过 6 秒，或最后 2.5 秒仍未解除时允许提前治疗。无法保证治疗量足够。",
            "协调 WrathCombo、BossMod 的常规单体选人，以及工具箱跨队治疗。群疗、手动治疗、独立预防性技能和骑士的原规则保留。",
        ],
        Scope: "仅 PvE。白魔、学者、占星和贤者共用。");

    internal static readonly HelpTopic LethalGuard = new(
        "致死保护",
        "四坦在预计下一击达到当前体力和护盾总量时，尝试对自己使用无敌。",
        [
            "在「治疗与支援 → 致死保护」开启。只在本场战斗内记录本人受到的单击伤害。同一敌人对你再次读同一招时，在最后 1.4 秒内判断。连续三次节奏稳定的普攻也会预判。",
            "单次死刑保底默认关闭。开启后，若没有伤害样本且 BossMod 预报你将承受单次死刑，当前体力加护盾低于或等于阈值时尝试开无敌。",
            "四坦共用阈值，可设为最大体力的 1%～100%，默认 35%。例如设为 40%，剩余体力 30% 加护盾 10% 刚好触发保底。",
            "主动技能、动画锁、技能队列、冷却和收刀暂停仍受尊重。不会取消操作或切换目标。已有无敌状态时不重复施放。",
            "伤害浮动、减伤变化、临时转火、瞬发或机制强制死亡都可能导致误判。已受理仅表示提交成功。",
        ],
        Scope: "仅 PvE 的骑士、战士、暗黑骑士、绝枪战士。可与「保留坦克无敌」同时开启。");

    internal static readonly HelpTopic ReserveInvulnerability = new(
        "保留坦克无敌",
        "限制 WrathCombo 和 BossMod 使用四种坦克无敌，保留手动施放。",
        [
            "在「治疗与支援 → 保留坦克无敌」勾选开关，查看 WrathCombo 和 BossMod 各自的接入状态。",
            "工具箱的「致死保护」独立生效。需要完全手动控制无敌时，请同时关闭致死保护。",
        ],
        Scope: "未接入的其他插件按各自设置运行。");

    internal static readonly (string Title, HelpTopic[] Topics)[] Sections =
    [
        ("多屏窗口管理",
        [
            WindowHelpTopics.Grouping,
            WindowHelpTopics.CandidateControls,
            WindowHelpTopics.AddToGroup,
            WindowHelpTopics.GroupName,
            WindowHelpTopics.Favorites,
            WindowHelpTopics.MemberOwner,
            WindowHelpTopics.RemoveMember,
            WindowHelpTopics.GroupControls,
            WindowHelpTopics.FoldGroup,
            WindowHelpTopics.RecoverGroup,
            WindowHelpTopics.ReleaseGroups,
            WindowHelpTopics.ConfirmGroupClose,
            WindowHelpTopics.HideToCorner,
            WindowHelpTopics.ExpandCorner,
            WindowHelpTopics.CornerButtonHoverOnly,
            WindowHelpTopics.Ordering,
            WindowHelpTopics.ToggleAll,
        ]),
        ("窗口行为与诊断",
        [
            WindowHelpTopics.MouseClickThrough,
            WindowHelpTopics.DutyFinder,
            WindowHelpTopics.ShiftDock,
            WindowHelpTopics.MultiMonitorPerformance,
            WindowHelpTopics.SeparateViewports,
            WindowHelpTopics.ResizeEdges,
            WindowHelpTopics.MonitorSync,
            WindowHelpTopics.ResizeGroup,
            WindowHelpTopics.SnapEdges,
            WindowHelpTopics.SnapRange,
            WindowHelpTopics.ResizeFeedback,
            WindowHelpTopics.LiveStats,
            WindowHelpTopics.FrameStats,
            WindowHelpTopics.MonitorRefresh,
            WindowHelpTopics.ResizeTrace,
        ]),
        ("战斗 · 选敌与循环",
        [
            IncomingAutoTarget, MovementCast, SheathedAutomation, SheathedMovement, JoinPartyAttack, WaitForFirstCountdown, AllowCountdownPreparation, Navigation,
            TargetPriority, AttackWithoutTarget, PartySupport, ManualLock, TargetDeathRelease, SingleTarget, TwoEnemies,
        ]),
        ("战斗 · 手动技能优先", [ManualActions, SeparateManualQueue, ManualInvalidTarget, ManualBmr, ManualDiagnostics]),
        ("战斗 · 复活统一管理", [ReserveRaiseSwiftcast, InstantRaiseOnly, ManualRaise, AutomaticRaise, AutoRaiseDutyOnly, RaiseChatEnabled, RaiseChatOptions, RaiseDiagnostics]),
        ("战斗 · 跨小队自动治疗",
        [
            AllianceHealing, AllianceCleanse, AllianceRaise, AllianceExtraHeals, AllianceHealingThreshold, AllianceHealToFull,
        ]),
        ("战斗 · BossMod 联动", [BossPvpTarget, BossLoginFollow, BossDutyMovement, MaintainCombatRange, SmartEvade, EvadePrefer, EvadeReserve, EvadeSprint, EvadeLog]),
        ("战斗 · 近战自动身位",
        [
            MeleePositionals, MeleePositionalSolo, MeleePositionalIncludeCleared, MeleePositionalsInAutoDuty,
            MeleePositionalLead, MeleePositionalBuffer, MeleePositionalJobs,
        ]),
        ("战斗 · 群攻自动站位", [AutoAoePosition]),
        ("战斗 · 悬崖保护", [CliffGuard, CliffGuardOutOfCombat, CliffGuardProbe, CliffGuardManual, CliffJump, CliffGuardDash, CliffDashDirections]),
        ("战斗 · 界面显示", [JobGaugesBehindUi, MinimapOrder, QuickPanelOnTop]),
        ("战斗 · 职能技能自动切换", [AdaptRoleActions]),
        ("战斗 · 坦克无敌治疗", [TankHealing]),
        ("战斗 · 致死保护", [LethalGuard]),
        ("战斗 · 坦克与战斗目标",
        [
            WrathTankTarget, TankStance, Sprint, SheathedSprint, ReserveInvulnerability, PveAutoAttack, InvincibleTarget, HpFloor, BlockedSight,
        ]),
        (InputSettingsPage.Title, [InputSettingsPage.Keys, InputSettingsPage.Hotbar]),
        (QuickWorldVisit.Title, [WorldVisit]),
        ("道具与收纳",
        [
            MaintenanceHelpTopics.MarketHover, MaintenanceHelpTopics.MarketSplitQuality,
            MaintenanceHelpTopics.Potions, MaintenanceHelpTopics.PotionDutyOnly, MaintenanceHelpTopics.PotionCombatOnly,
            MaintenanceHelpTopics.CharacterGearset, MaintenanceHelpTopics.BestGearset, MaintenanceHelpTopics.Repair,
            MaintenanceHelpTopics.VendorSale, MaintenanceHelpTopics.Dresser,
            MaintenanceHelpTopics.Cabinet, MaintenanceHelpTopics.CabinetModified,
        ]),
        ("插件汉化", [MaintenanceHelpTopics.Translations, .. MaintenanceHelpTopics.TranslationOptions.Values]),
        ("插件中心", [MaintenanceHelpTopics.PluginCenter, MaintenanceHelpTopics.Launcher]),
        ("卫月设置", [MaintenanceHelpTopics.HostSettings]),
        ("维护 · 重复功能", [MaintenanceHelpTopics.Overlaps]),
        ("维护 · 内存诊断", [MemoryHelpTopics.Diagnostics]),
        ("维护 · 启动、退出与闲置", [MaintenanceHelpTopics.Session, MaintenanceHelpTopics.ExitCountdown,
            MaintenanceHelpTopics.DeveloperModeNotice, MaintenanceHelpTopics.Idle]),
        ("维护 · 插件图标与仓库",
        [
            MaintenanceHelpTopics.IconsAuto, MaintenanceHelpTopics.IconsFill, MaintenanceHelpTopics.IconsReload,
            MaintenanceHelpTopics.RepoAuto, MaintenanceHelpTopics.RepoRetry,
        ]),
        ("维护 · 分队号令栏与身位诊断", [MaintenanceHelpTopics.Squadron, MaintenanceHelpTopics.Positional]),
    ];

    // ToolLink.All is built from Sections. Wait until the first manual visit before indexing it.
    private static (string Title, ToolLink[] Links)[]? manualSections;
    private static (string Title, ToolLink[] Links)[] ManualSections => manualSections ??= CreateManualSections();

    private static (string Title, ToolLink[] Links)[] CreateManualSections()
    {
        var comparer = Comparer<string>.Create(PinyinOrder.Compare);
        return ToolLink.All.GroupBy(link => WinMan.WindowManagerModule.MenuTitle(link.Page))
            .OrderBy(group => group.Key, comparer)
            .Select(group => (group.Key, group.OrderBy(link => link.Header ?? "", comparer)
                .ThenBy(link => link.Topic.Title, comparer).ToArray()))
            .ToArray();
    }

    internal static void DrawManual()
    {
        var visible = ImGui.BeginChild("##ToolboxManual", Vector2.Zero, false);
        try
        {
            if (!visible)
                return;

            ImGui.TextUnformatted($"AETHER GHOST  {typeof(Plugin).Assembly.GetName().Version}");
            ImGui.TextColored(ToolboxUi.Accent, "把常用插件窗口放进同一组");
            ImGui.TextWrapped("先打开插件窗口。在「窗口与组合」点「托管此窗口／选项卡组」，其他窗口选「加入已有组合」。点页签切换，拖动页签排序。游戏原生界面和弹出菜单无法托管。");
            ImGui.TextWrapped("在「行为设置」开启「最大化或全屏时隐藏到屏幕角落」。组合最大化或无边框全屏后，点击角落的半透明三角形收起这一组，再点原处展开。默认在右上角，颜色和透明度都能在「行为设置」中调整。");
            ImGui.TextWrapped("用 /windowfix toggleall 切换整个卫月界面的显示。若连三角形也看不到，可输入 /windowfix showall 恢复。");
            if (ImGui.Button("窗口与组合")) ToolboxUi.OpenTopic?.Invoke(WindowHelpTopics.Grouping);
            SameLineIfFits(ImGui.CalcTextSize("设置角落三角形").X + 2 * ImGui.GetStyle().FramePadding.X);
            if (ImGui.Button("设置角落三角形")) ToolboxUi.OpenTopic?.Invoke(WindowHelpTopics.HideToCorner);
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.TextWrapped("按设置页查找功能，展开说明后可点「前往设置」。上方可搜功能、职业、命令或拼音首字母，如输入 FH 查找复活。");
            ImGui.TextWrapped("点设置旁的「?」查看说明或收藏。用 /windowfix 打开 AETHER GHOST，用 /dredgen 打开 DREDGEN。");
            if (ImGui.TreeNode("我的收藏与界面外观"))
            {
                try
                {
                    ImGui.TextWrapped("首次打开进入「我的收藏」。以前保存过常用功能时，可展开「自定义快捷项」查看或编辑。点击标题进入设置，右侧开关直接切换功能。");
                    ImGui.TextWrapped("用顶部齿轮打开「外观」，可预览或关闭欢迎页，调整透明度和角色名显示。");
                    ImGui.TextWrapped("窗口组合、装备收纳和维护可单独使用。汉化与战斗协作需要对应插件已加载，实际接入状态请看各页提示。");
                }
                finally { ImGui.TreePop(); }
            }
            ImGui.Spacing();
            foreach (var (title, links) in ManualSections)
            {
                if (!ImGui.CollapsingHeader(title))
                    continue;

                ImGui.PushID(title);
                try
                {
                    for (var i = 0; i < links.Length; i++)
                    {
                        var link = links[i];
                        if (link.Header is { } header && (i == 0 || links[i - 1].Header != header))
                        {
                            ImGui.Spacing();
                            // A single article with the same title needs no repeated heading.
                            if (header != link.Topic.Title || (i + 1 < links.Length && links[i + 1].Header == header))
                                ImGui.TextColored(ToolboxUi.Accent, header);
                        }
                        DrawManualEntry(link);
                    }
                }
                finally { ImGui.PopID(); }
            }
        }
        finally { ImGui.EndChild(); }
    }

    private static void DrawManualEntry(ToolLink link)
    {
        var topic = link.Topic;
        if (!ImGui.TreeNode(topic.Title))
            return;
        try
        {
#if !DREDGEN
            // TreeNode scopes this button to its topic inside the current page.
            if (ImGui.SmallButton("前往设置"))
                ToolboxUi.OpenTopic?.Invoke(topic);
            var path = link.PathLabel;
            SameLineIfFits(ImGui.CalcTextSize(path).X);
            ImGui.TextWrapped(path);
            ImGui.Separator();
#endif
            DrawTopic(topic);
        }
        finally { ImGui.TreePop(); }
    }
}
