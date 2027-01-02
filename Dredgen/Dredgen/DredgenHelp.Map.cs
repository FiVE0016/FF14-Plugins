namespace LocalToolkit;

internal static partial class ToolboxHelp
{
    // Sections can be initialized before this partial file. Keep the map
    // topics and their arrays together so every entry is initialized on use.
    internal static HelpTopic[] MapDetails => MapTopics.All;
    internal static HelpTopic[] MapSettingsDetails => MapTopics.Settings;
    internal static HelpTopic[] MapPreviewDetails => MapTopics.Preview;
    internal static HelpTopic[] MapViewerDetails => MapTopics.Viewer;

    internal static class MapTopics
    {
        internal static readonly HelpTopic Large = new(
            "接管原版大地图", "大型战场使用全矢量绘制，人员、资源和动态标记沿用游戏实时数据。没有高度数据的地图使用深色平面地形。",
            ["用游戏的大地图按键打开。按住暂看原图键查看原版，默认 Alt，可在「快捷键与热键栏」设置。底图不匹配或尚未就绪时自动保留原图。",
             "出生保护区按各场地的实际触发范围投影并半透明染色。前线看本局阵营，水晶冲突和机动战看敌我，归属不明时显示灰色。",
             "关闭后恢复原版大地图。小地图和插件内的全局地图仍可单独使用。"],
            Scope: "仅在有可用地形和原版地图坐标时接管。PvE 沿用游戏原图。");

        internal static readonly HelpTopic LargeFollow = new(
            "大地图跟随镜头", "让接管的大地图、插件全局图和独立全场图随游戏镜头旋转。北针指向实际正北。",
            ["默认北朝上。开启后，角色保持在可见地图中央，地形、据点、人员和撤离方向绕自己旋转。缩放时也保持居中，关闭此项后可自由平移。",
             "原版插旗使用北朝上的坐标。按住回正键（默认 Ctrl）临时恢复原图的朝向与视野位置，或用暂看原图键（默认 Alt）。插旗仍用游戏原有操作。",
             "未取得镜头方向或局外预览时北朝上。小地图仍按自己的朝向设置，水晶冲突独立小雷达不受影响。"]);

        internal static readonly HelpTopic Mini = new(
            "接管原版小地图", "大型战场按原版缩放绘制战术雷达，沿用自定义朝向、配色和形状。水晶冲突独立显示。",
            ["开启本项，再到「战术与地图 → 战术地图」开启「战术地图浮层」和「显示战术浮层」。",
             "水晶冲突独立模式用滚轮或图旁的加减按钮，其他情况用原版按钮。接管期间隐藏独立浮层，关闭后恢复原来的浮层选择。",
             "大型战场跟随原生小地图的实际层级。置底时让出上层游戏窗口和已确认可见的热键图标，透明热键栏空格仍显示地图。"],
            Scope: "仅影响 PvP。若本区域已临时切回原版，可输入 /dredgen tactical 恢复保存的接管选择。");

        internal static readonly HelpTopic CrystalCapture = new(
            "水晶占领圆环", "在水晶冲突大小地图和战术雷达显示水晶周围约 5 米的占领圈。",
            ["无人时为绿色实线，双方争夺时用绿色圆点围成一圈。单方占领用对应的友方或敌方颜色。",
             "优先采用有效的战场人数，缺少数据时按圈内可见的存活角色估算。颜色沿用未占领据点与敌我设置。关闭显示不影响占点位移保护。"]);

        internal static readonly HelpTopic CrystalRoute = new(
            "水晶路线、战术点和终点", "用细线显示整条推进路线，空心菱形为战术点，双框方块为终点。",
            ["路线跟随地图缩放和旋转，颜色沿用事件标记。七张地图按国服历史轨迹绘制，关闭后仍可单独显示占领圈。"]);

        internal static readonly HelpTopic CrystalLayout = new(
            "锁定水晶冲突大地图", "固定大图的位置和大小。锁定后仍可缩放、平移图内视野或关闭大图。",
            ["鼠标移入大图后，点击右上角的锁切换。未锁定时，拖动全图移动窗口，拖动右下角调整大小。松手后保存。",
             "跟随镜头转向和临时回正时保持图内比例。放大后拖动图面只平移视野，双击还原全图。恢复大图位置和大小会重新使用默认布局，保留锁定状态。"]);

        internal static readonly HelpTopic Crystal = new(
            "水晶冲突独立小地图", "在局外记住小地图的位置和大小。进入水晶冲突后独立绘制，无需原版小地图窗口。",
            ["需要先开启小地图接管。没有可用布局时暂放右上角，离开水晶冲突后自动记住可见的原版位置。",
             "单击小地图展开战术大地图，默认在左上角。再点一次或点击大图右上角关闭。图内滚轮缩放，放大后拖动平移，双击还原全图。",
             "AETHER GHOST「小地图层级」在局内也可切换置顶、置底或原版。未接入 AETHER GHOST 时沿用局外记录。卫月插件窗口有独立的显示顺序。",
             "小地图旁的加减按钮只改变水晶冲突视野。鼠标穿透开启时按住穿透操作键（默认 Ctrl）操作。关闭此项可改回跟随原版。",
             "按住暂看原图键（默认 Alt）或切回原版会收起独立图。若游戏隐藏原图，此时可能没有小地图。"]);

        internal static readonly HelpTopic SwitchButton = new(
            "小地图旁显示切换键", "在大型战场点击加减键之间的双向箭头，在原版和 DREDGEN 地图之间切换。原版模式下仍可点同一个按钮返回。",
            ["只切换本区域，离场时自动恢复，不改写接管开关。水晶冲突中即使没有原版小地图，返回键也会留在记住的位置。",
             "按钮为红色时使用 DREDGEN，金色时使用原图。开启鼠标穿透后按住穿透操作键（默认 Ctrl）点击。普通窗口遮住按钮时先移开窗口。"]);

        internal static readonly HelpTopic CrystalWheel = new(
            "悬停滚轮缩放", "鼠标移到水晶冲突独立小地图内，上滚放大，下滚缩小。按当前角色居中。",
            ["不改变局外布局、原版地图或其他 PvP 场地的缩放。滚轮与加减按钮共用同一档位，半径会保存。",
             "开启鼠标穿透时按住穿透操作键（默认 Ctrl）再滚动。圆形小地图四角和被其他窗口遮住的部分不响应。"]);

        internal static readonly HelpTopic FieldDiagnostics = new(
            "记录前线位置诊断", "在卫月日志中分别记录前线战场位置槽、原生发布点和已加载敌方的匹配数量。",
            ["在纷争前线每秒采样，每 30 秒汇报一次，离场汇总峰值。搜索「前线位置」「战场标记」「标记绘制」查看。切回原图仍可采样。",
             "48 是槽位上限。未确认的位置不会计作敌人。只记录汇总数字，不保存名字、角色编号或坐标。",
             "关闭诊断不影响标记绘制。版本或场地未通过检查时跳过本次采样。"]);

        internal static readonly HelpTopic FieldMarkers = new(
            "显示战场标记与远处人员", "显示各地图的出生保护区，以及大型战场的人员、资源点和实时标记。",
            ["合并游戏大小地图、战场事件和同盟名单。纷争前线另读最多 48 个位置。关掉大地图后停用其旧标记。",
             "保护区按地图缩放和旋转。机关大殿为方形，其他已核实的范围为圆形。地图只表示水平范围，实际无敌受高度及离区后的保护时间影响。",
             "远处人员用空心标记，阵营尚未判定时用灰色。附近已加载角色仍用战术标记。",
             "地图位置不参与自动选敌、战术告警或伤害预测。游戏未提供的敌人位置不作推算。"]);

        internal static readonly HelpTopic SiteScale = new(
            "据点线宽与节点大小", "调整资源圆环和踩点标记的大小。实测坐标和人员标记大小保持不变。",
            ["默认 60%，可调 35%～100%。刷新点用极小的绿色圆点圈表示。大冰圈比小冰圈大，两者都用中立色，默认绿色。实线表示剩余血量，圆点表示已消耗的部分。冰圈内的问号表示尚无可靠血量。",
             "据点从正上方顺时针显示。阵营色实线表示已占进度，未占部分用圆点表示，默认为绿色。可核实时，圈下显示已占时长。没有可靠总时长时不估算占比。"]);

        internal static readonly HelpTopic ControlAreas = new(
            "显示实际踩点位置", "沃刻其特按国服实测坐标标出踩点。圆环用阵营色实线表示已占节点，绿色圆点表示未占节点。",
            ["B、A、S 级分别有 3、4、5 个节点，每个节点占一段。只有确认占领才显示阵营色。整处据点被占领后改为显示已占时长进度。",
             "周边遗迹群的阵地放大后可见 8 米范围刻度。关闭此项只隐藏实测踩点和刻度，保留资源圆环。"]);

        internal static readonly HelpTopic ShowFootprint = new(
            "显示小地图视野边界", "在大地图和全局图上标出以自己为中心的小地图范围。",
            ["跟随小地图缩放和形状。关闭后隐藏外框与镜头指示，保留技能射程、人物朝向和距离判断。"]);

        internal static readonly HelpTopic CrystalRange = new(
            "水晶冲突视野半径", "独立设置地图中心到边缘的距离。数值越小，地形放得越大。",
            ["使用加减按钮或输入 1～1000 米，默认 39 米。大地图视野圈和「随小地图缩放」选项同步变化。",
             "独立图不使用原版缩放读数。其他模式的缩放和备用范围保持原设置。"]);

        internal static readonly HelpTopic Circle = new(
            "圆形小地图", "按圆形范围裁切接管后的小地图，四角留空。",
            ["点击「圆形」，在战术地图页的小地图预览中查看效果。",
             "通过小地图旁的加减按钮调整显示半径。切换形状会保留当前缩放。"]);

        internal static readonly HelpTopic Square = new(
            "方形小地图", "保留小地图四角的地形和角色，便于观察斜向来人。",
            ["点击「方形」，地图中心到四边的距离沿用原来的半径。",
             "角落里的角色可能比显示半径更远。判断技能距离时以射程圈和游戏判定为准。"]);

        internal static readonly HelpTopic Side = new(
            "小地图信息栏位置", "指定人数、敌方技能与警示信息从小地图的哪一侧向外排列。",
            ["在「信息栏位置」选择上、下、左、右，人数栏靠近地图，后续信息向外追加。",
             "选择「自动」恢复紧凑布局。空间不足时可能折行或临时换边。"]);

        internal static readonly HelpTopic Gap = new(
            "小地图信息栏间距", "为小地图与第一条信息之间留出额外空间，避开罗盘或其他界面。",
            ["拖动滑条，或在右侧输入 0～300 像素并回车。设为 0 可去掉额外间距。",
             "若实际间距小于设置值，请改选空间较宽的一侧。靠近屏幕边缘时会自动压缩间距。"]);

        internal static readonly HelpTopic Range = new(
            "备用小地图范围", "设置预览和暂时读不到原版小地图缩放时使用的半径。",
            ["输入 1～1000 米，默认 100 米。已选择「随小地图缩放」的功能也会暂用这个值。",
             "读到原版缩放后自动采用实测半径。对局中请用原版加减按钮调整实际视野。"]);

        internal static readonly HelpTopic Contours = new(
            "地图等高线", "用白线表示地形的高度变化，线越密的区域通常越陡。",
            ["开启后放大全局地图查看坡道，调整「等高距」改变线条疏密。",
             "关闭后仍可单独显示下层虚线、边界线和悬崖线。平面底图没有高度数据。"]);

        internal static readonly HelpTopic Lower = new(
            "地图下层虚线", "用虚线区分俯视图中被上层地形遮住的轮廓。",
            ["在有多层地形的场地开启，再放大桥梁或平台附近。",
             "缩得较小时会隐藏下层细节。若线条难以辨认，可调整「普通等高线」线宽。"]);

        internal static readonly HelpTopic Boundary = new(
            "地图边界线", "显示静态地形数据中的边缘轮廓，帮助辨认场地形状。",
            ["开启后可单独调整「边界线宽」。想看清轮廓时，可先关闭等高线。",
             "实际通路和临时障碍物请以当前场景为准。"]);

        internal static readonly HelpTopic Cliff = new(
            "地图悬崖线", "标出静态地形中的落差边缘，方便观察平台和断面。",
            ["开启后放大目标区域，调整「悬崖线宽」以区别于普通边界。",
             "本项只控制地图显示，不会阻止角色移动或坠落。"]);

        internal static readonly HelpTopic Interval = new(
            "地图等高距", "调节相邻等高线代表的基础高度差。",
            ["输入 1～10 米。数值小便于观察细微起伏，数值大能减少密集线条。",
             "缩小地图时会自动增大间隔。全局地图底部会显示当前实际等高距。"]);

        private static HelpTopic Width(string title, string purpose, string layer, string initial) => new(
            title, purpose,
            [$"先开启「{layer}」，再拖动滑条或在右侧输入 0.5～4.0 像素，默认 {initial} 像素。",
             "松开滑条或按回车保存。线宽按屏幕像素计算，小于 1 像素时会降低不透明度。"]);

        internal static readonly HelpTopic MinorWidth = Width(
            "普通等高线宽度", "调整普通等高线和下层虚线的粗细。地形过密时可适当调细。", "等高线", "0.8");
        internal static readonly HelpTopic MajorWidth = Width(
            "主等高线宽度", "每隔五个当前等高距显示一条主线。可略微加粗，方便估算高度变化。", "等高线", "1.3");
        internal static readonly HelpTopic BoundaryWidth = Width(
            "地图边界线宽", "单独调整地形边界的粗细，便于从密集的等高线中辨认场地轮廓。", "边界线", "1.5");
        internal static readonly HelpTopic CliffWidth = Width(
            "地图悬崖线宽", "单独调整落差边缘的粗细。想突出平台边缘时，可设得比边界线更粗。", "悬崖线", "2.0");

        internal static readonly HelpTopic Reset = new(
            "恢复地图默认值", "一次重置地图接管、小地图和地形显示设置。",
            ["点击后立即恢复大、小地图接管，选用圆形小地图、100 米备用半径、自动信息栏和 0 像素额外间距。",
             "同时开启四种地形线条，恢复 1 米基础等高距和默认线宽。雷达配色、音效与自动循环设置会保留。"]);

        internal static readonly HelpTopic Scene = new(
            "地图模拟场景", "用模拟角色检查小地图或独立浮层的布局与配色。",
            ["在「模拟场景」里切换仅友方、敌人在射程外、敌人进入射程或撤退提示。",
             "查看撤退箭头时需开启撤退提示。模拟场景不会提交技能、选中玩家或播放提示音。"]);

        internal static readonly HelpTopic OpenViewer = new(
            "打开全局地图", "从战术地图预览进入插件内的全局地图。",
            ["点击按钮或输入 /dredgen map。局外可在左上角选择场地预览地形。",
             "进入支持的 PvP 场地后自动显示当前地图。此操作不会改变大、小地图的接管选择。"]);

        internal static readonly HelpTopic OpenSettings = new(
            "全局地图设置", "在查看地图时直接调整地图接管、小地图信息栏与地形线条。",
            ["点击「地图设置」打开浮窗，修改后点击窗外返回。",
             "这里和「战术与地图 → 地图接管」共用设置。在预览中调整也会保存。"]);

        internal static readonly HelpTopic ResetView = new(
            "全局地图恢复全图", "将视野移回场地中心，恢复 1 倍缩放并关闭角色跟随。",
            ["点击「全图」或在地图上双击鼠标左键。切换场地时也会自动恢复全图。",
             "镜头跟随开启时还原为 1 倍并保持角色居中。保留地图接管、图层与线宽设置。"]);

        internal static readonly HelpTopic ZoomOut = new(
            "缩小全局地图", "扩大当前可见范围，便于观察角色分布。",
            ["点击减号或在地图上向下滚动滚轮，最小为 1 倍。",
             "关闭「大地图跟随镜头」后，点击「全图」可回到场地中心。"]);

        internal static readonly HelpTopic ZoomIn = new(
            "放大全局地图", "查看局部地形和重叠的角色标记。",
            ["点击加号或在地图上向上滚动滚轮，最高为 50 倍。关闭跟随后滚轮围绕鼠标位置缩放。",
             "放大后按住鼠标左键拖动地图。悬停在已加载的角色标记上可查看距离和高差。"]);

        internal static readonly HelpTopic Follow = new(
            "全局地图跟随角色", "对局中让地图视野中心随自己移动。",
            ["进入 PvP 后勾选「跟随」，视野会以自己为中心，缩放至少调整到 2 倍。",
             "开启「大地图跟随镜头」时自动居中。关闭镜头跟随后可取消勾选或在放大后拖动地图自由查看。此选项不控制角色。"]);

        internal static readonly HelpTopic[] Settings =
        [
            Large, LargeFollow, Mini, SwitchButton, CrystalLayout, Crystal, CrystalWheel, CrystalRange, CrystalCapture, CrystalRoute, FieldDiagnostics, FieldMarkers, SiteScale, ControlAreas, ShowFootprint, Circle, Square, Side, Gap, Range, Contours, Lower, Boundary, Cliff, Interval,
            MinorWidth, MajorWidth, BoundaryWidth, CliffWidth, Reset,
        ];
        internal static readonly HelpTopic[] Preview = [Scene, OpenViewer];
        internal static readonly HelpTopic[] Viewer = [OpenSettings, ResetView, ZoomOut, ZoomIn, Follow];
        internal static readonly HelpTopic[] All = [.. Settings, .. Preview, .. Viewer];
    }
}
