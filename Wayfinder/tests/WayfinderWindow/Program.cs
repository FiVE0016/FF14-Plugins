using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Dalamud.Bindings.ImGui;

internal static unsafe class Program
{
    // Persist only in memory. Exercising Save must never reach a live profile.
    public class ConfigStore : DispatchProxy
    {
        public object? Saved;
        public int Saves;
        public bool RejectSave;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != "SavePluginConfig") throw new NotSupportedException(method?.Name);
            if (RejectSave) throw new IOException("模拟配置写入失败");
            Saves++;
            Saved = args!.Single();
            return null;
        }
    }

    static void Main(string[] args)
    {
        var home = Environment.GetEnvironmentVariable("DALAMUD_HOME")!;
        var loader = AssemblyLoadContext.Default;
        loader.Resolving += (c, n) => File.Exists(Path.Combine(home, n.Name + ".dll"))
            ? c.LoadFromAssemblyPath(Path.Combine(home, n.Name + ".dll")) : null;
        var dal = loader.LoadFromAssemblyPath(Path.Combine(home, "Dalamud.dll"));
        var assembly = loader.LoadFromAssemblyPath(Path.GetFullPath(args.Single()));
        const BindingFlags all = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
        Type T(string name) => assembly.GetType("Wayfinder." + name, true)!;
        var gate = dal.GetType("Dalamud.Interface.Windowing.WindowSystem", true)!.GetProperty("ShouldInhibitAtkCollisions", all)!;
        var finish = T("WindowCapture").GetMethod("Finish", all)!.CreateDelegate<Func<bool>>();
        var plugin = RuntimeHelpers.GetUninitializedObject(T("Plugin"));
        void Set(string name, object obj) => T("Plugin").GetField(name, all)!.SetValue(plugin, obj);
        // This test bypasses the real plugin constructor. Supply the closed
        // preset editor without pulling the live game's saved configuration.
        var presetType = T("Plugin").GetField("recommended", all)!.FieldType;
        var presetCtor = presetType.GetConstructors(all).Single(c => !c.IsStatic);
        var entryType = presetCtor.GetParameters()[0].ParameterType.GetElementType()!;
        Set("recommended", presetCtor.Invoke([Array.CreateInstance(entryType, 0)]));
        var options = Activator.CreateInstance(T("Settings"))!;
        T("Settings").GetProperty("Diagnostics", all)!.SetValue(options, false);
        var expedition = Activator.CreateInstance(T("Expedition"))!;
        Set("recovery", Activator.CreateInstance(T("RecoveryPolicy"))!);
        Set("acceptance", Activator.CreateInstance(T("AcceptanceWatch"))!);
        // Synthetic quest IDs below 0x10000 never access game sheets.
        Set("reader", Activator.CreateInstance(T("QuestReader"), all, null, [null, null], null)!);
        Set("handIns", Activator.CreateInstance(T("HandInWatch"))!);
        Set("options", options); Set("run", expedition); Set("history", new Queue<string>());
        Set("alias", true);
        Set("filter", ""); Set("journal", Array.CreateInstance(T("QuestEntry"), 0));
        Set("goals", Array.CreateInstance(T("Objective"), 0)); Set("context", "");
        var button = T("Plugin").GetMethod("RunButton", all)!;
        var modes = Enum.GetValues(T("RouteMode"));
        int checks = 0;
        void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
        object Get(string name) => T("Plugin").GetField(name, all)!.GetValue(plugin)!;
        object Read(object setting, string name) => setting.GetType().GetProperty(name, all)!.GetValue(setting)!;
        void Write(object setting, string name, object value) => setting.GetType().GetProperty(name, all)!.SetValue(setting, value);
        void Upgrade(object setting) => T("Settings").GetMethod("Upgrade", all)!.Invoke(setting, null);
        object Copy(object setting) => T("Settings").GetMethod("Copy", all)!.Invoke(setting, null)!;
        Dictionary<string, uint> Colors(object setting) => (Dictionary<string, uint>)Read(setting, "UiColors");
        const string separateRecords = "SeparateRecordsWindow";
        const string recordsLabel = "执行记录使用独立窗口";
        Check(Read(options, separateRecords) is false, "执行记录默认在主窗口打开");
        var standalone = Copy(options);
        Write(standalone, separateRecords, true);
        var upgraded = Copy(standalone);
        Upgrade(upgraded);
        Check(Read(upgraded, separateRecords) is true && Read(options, separateRecords) is false,
            "独立记录偏好可复制、升级且不改动原设置");
        var previous = Copy(options);
        Write(previous, "UiColors", null!);
        Upgrade(previous);
        Check(Colors(previous).Count == 0, "旧设置没有界面配色时保留默认主题");
        Colors(previous).Add("0.Panel", 0);
        var colorsCopy = Copy(previous);
        Colors(colorsCopy)["0.Panel"] = 0x78432156;
        Check(Colors(previous)["0.Panel"] == 0 && Colors(options).Count == 0, "界面配色深拷贝并保留全透明");
        HashSet<uint> Blocked(object settings) => (HashSet<uint>)Read(settings, "QuestBlacklist");
        var migrated = Copy(options);
        Write(migrated, "QuestBlacklist", null!);
        Upgrade(migrated);
        Check(Blocked(migrated).Count == 0, "没有黑名单的旧配置默认不跳过任务");
        Blocked(migrated).UnionWith([0u, 123u, 65536u, 66101u, 0x80010235u, uint.MaxValue]);
        Upgrade(migrated);
        var edited = Copy(migrated);
        Blocked(edited).Add(66102u);
        Check(Blocked(migrated).SetEquals([66101u]) && Blocked(edited).SetEquals([66101u, 66102u]) &&
            Blocked(options).Count == 0, "黑名单只保留有效任务 ID，深拷贝和副本入口互不干扰");
        string[] catalogOptions = ["AllScroll", "MapScroll", "AllSortById", "MapSortById"];
        Check(catalogOptions.All(key => Read(options, key) is false), "两个任务目录默认分页、按等级排序");
        for (int mask = 0; mask < 16; ++mask)
        {
            var prefs = Copy(options);
            bool Enabled(int i) => (mask & (1 << i)) != 0;
            for (int i = 0; i < catalogOptions.Length; ++i) Write(prefs, catalogOptions[i], Enabled(i));
            Upgrade(prefs);
            var saved = Copy(prefs);
            Upgrade(saved);
            Check(catalogOptions.Select((key, i) => Read(saved, key).Equals(Enabled(i))).All(x => x),
                $"两个目录的浏览方式和排序独立保留 {mask}");
        }
        foreach (var advance in new[] { false, true })
        {
            var legacy = Activator.CreateInstance(T("Settings"))!;
            Write(legacy, "Version", 2);
            Write(legacy, "Advance", advance);
            Write(legacy, "SelectOptions", !advance);
            Write(legacy, "Fare", 1);
            Write(legacy, "Flight", false);
            Write(legacy, "Teleport", false);
            Upgrade(legacy);
            Check(Read(legacy, "Version") is int v && v >= 3 &&
                Read(legacy, "Advance").Equals(advance) && Read(legacy, "SelectOptions").Equals(advance),
                $"旧版自动选择继承原对话状态 {advance}");
            Check(catalogOptions.All(key => Read(legacy, key) is false), "旧配置默认分页和按等级排序");
            Check(Read(legacy, separateRecords) is false, "旧配置默认使用主窗口执行记录页");
            Check(Read(legacy, "QuestJobSwitch") is false && Read(legacy, "MapPrerequisites") is false,
                "旧配置默认不自动换职业或跨图追溯");
            Check(Read(legacy, "StartOnAccept") is true, "旧配置默认在接取后连续执行");
            Check(Read(legacy, "SkipOnAccept") is false && Read(legacy, "AdvanceOnAccept") is true, "旧版升级默认正常翻页，不强开跳过");
            Check(Read(legacy, "SkipDialogue") is false && Read(legacy, "SkipCutscenes") is false &&
                Read(legacy, "Fare") is 1 && Read(legacy, "Teleport") is false && Read(legacy, "Flight") is false,
                "旧版不自动开启跳过，原费用和飞行偏好不变");
            Check(Read(legacy, "AutoPayFares") is true, "旧版保留自动付费默认，费用策略不变");
            Check(Read(legacy, "RecoverHudInput") is true, "旧配置默认检查原生界面残留");
            Write(legacy, "RecoverHudInput", false);
            Check(Read(legacy, "AutoHandleScenes") is true && Read(legacy, "KeepRunningWhenHidden") is true,
                "旧版缺少新配置时默认处理剧情，关闭窗口继续执行");
            Check(Read(legacy, "FreeAdvance") is false && Read(legacy, "FreeChoices") is false,
                "旧配置不替玩家接管任务外的日常对话");
            Check(Read(legacy, "ReadingSpeed") is 8, "旧配置未指定阅读速度时默认每秒八字");
            Write(legacy, "AdvanceOnAccept", false);
            Write(legacy, "SkipDialogue", true);
            Check(Read(legacy, "HandleOffer") is true && Read(legacy, "ChooseOnAccept") is false &&
                Read(legacy, "FreeEnabled") is true, "仅开启快速翻页可识别任务和接取对白，不启用接取选项");
            Write(legacy, "SkipDialogue", false);
            Check(Read(legacy, "HandleOffer") is false && Read(legacy, "FreeEnabled") is false,
                "关闭快速翻页后，接取和日常设置恢复各自的范围");
            Write(legacy, "AdvanceOnAccept", true);
            Check(Read(legacy, "ChooseOnAccept").Equals(advance), "正常接取时自动选择仍遵从原选项");
            Write(legacy, "FreeAdvance", !advance);
            Write(legacy, "FreeChoices", advance);
            Write(legacy, "AutoHandleScenes", false);
            Check(Read(legacy, "PluginStopOnly") is false, "默认沿用关窗设置，WASD 只暂让移动");
            Write(legacy, "PluginStopOnly", true);
            Write(legacy, "KeepRunningWhenHidden", false);
            Check(Read(legacy, "ContinueChain") is true, "连续执行默认接取后续");
            Check(Read(legacy, "FollowManualHandIns") is true, "待命时交付默认接续同系列");
            Check(Read(legacy, "AutoEncounter") is true && Read(legacy, "AutoFieldCombat") is true &&
                Read(legacy, "RestoreRotation") is true, "未保存过的三个野外战斗选项默认开启");
            Write(legacy, "AutoEncounter", false);
            Write(legacy, "AutoFieldCombat", advance);
            Write(legacy, "RestoreRotation", !advance);
            Write(legacy, "FollowManualHandIns", false);
            Write(legacy, "ContinueChain", false);
            Write(legacy, "StartOnAccept", false);
            Write(legacy, "SkipOnAccept", true);
            Write(legacy, "AdvanceOnAccept", false);
            Write(legacy, "AutoPayFares", false);
            Write(legacy, "SelectOptions", !advance);
            Write(legacy, "SkipDialogue", !advance);
            Write(legacy, "SkipCutscenes", advance);
            Write(legacy, "AnswerStyle", 2);
            Upgrade(legacy);
            var updated = Copy(legacy);
            Upgrade(updated);
            Check(Read(updated, "AutoHandleScenes") is false && Read(updated, "KeepRunningWhenHidden") is false,
                "关闭自动处理或关窗继续后升级仍保留");
            Check(Read(updated, "PluginStopOnly") is true && Read(updated, "KeepRunningWhenHidden") is false,
                "仅从插件停止独立保留原关窗偏好");
            Check(Read(updated, "AutoEncounter") is false && Read(updated, "AutoFieldCombat").Equals(advance) &&
                Read(updated, "RestoreRotation").Equals(!advance), "野外三个开关可独立保存");
            Check(Read(updated, "FollowManualHandIns") is false, "保留待命时交付的开关");
            Check(Read(updated, "RecoverHudInput") is false, "保留独立关闭界面恢复的选择");
            Check(Read(updated, "ContinueChain") is false, "后续任务开关可单独关闭并保留");
            Check(Read(updated, "StartOnAccept") is false, "关闭接取后启动后升级与复制仍保留");
            Check(Read(updated, "SkipOnAccept") is true && Read(updated, "AdvanceOnAccept") is false, "接取时跳过与正常推进独立保存");
            Check(Read(updated, "SelectOptions").Equals(!advance) && Read(updated, "Advance").Equals(advance) &&
                Read(updated, "SkipDialogue").Equals(!advance) && Read(updated, "SkipCutscenes").Equals(advance) &&
                Read(updated, "AnswerStyle") is 2 && Read(updated, "AutoPayFares") is false, "新版各对话开关与偏好独立持久化");
            Check(Read(updated, "FreeAdvance").Equals(!advance) && Read(updated, "FreeChoices").Equals(advance) &&
                Read(updated, "FreeEnabled") is true, "日常翻页与剧情选项可独立开启并保存");
            Write(updated, "AnswerStyle", advance ? 3 : -1);
            Upgrade(updated);
            Check(Read(updated, "AnswerStyle") is 0 && Read(legacy, "AnswerStyle") is 2,
                "回复偏好越界回退，不修改原对象");
        }
        Upgrade(options);
        foreach (var (speed, expected) in new[] { (int.MinValue, 2), (2, 2), (13, 13), (30, 30), (int.MaxValue, 30) })
        {
            var reading = Copy(options);
            Write(reading, "ReadingSpeed", speed);
            Upgrade(reading);
            Check(Read(Copy(reading), "ReadingSpeed").Equals(expected) && Read(options, "ReadingSpeed") is 8,
                $"阅读速度按范围修正并独立保存 {speed}");
        }
        Check(Read(options, "StartOnAccept") is true && Read(options, "SkipOnAccept") is false,
            "默认自动开始真正新接到的任务，剧情跳过独立控制");
        var mount = Copy(options);
        Check(Read(mount, "MountId") is 0u && Read(mount, "UseRoulette") is false, "默认跟随导航坐骑");
        Write(mount, "UseRoulette", true);
        Upgrade(mount);
        Check(Read(mount, "UseRoulette") is true && Read(mount, "MountId") is 0u, "随机坐骑独立保存");
        Write(mount, "MountId", 236u);
        Upgrade(mount);
        Check(Read(mount, "MountId") is 236u && Read(mount, "UseRoulette") is false &&
            Read(options, "MountId") is 0u, "指定坐骑优先于随机坐骑，独立于原配置");
        var ctx = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io.DisplaySize = new(3440, 1080);
            io.DeltaTime = 1f/60;
            io.IniFilename = null;
            io.Fonts.AddFontDefault();
            io.Fonts.Build();
            var centers = new Vector2[3];
            var popup = false;
            var close = false;
            bool Frame(bool another = false)
            {
                gate.SetValue(null, another);
                ImGui.NewFrame();
                ImGui.SetNextWindowPos(new(5, 5));
                ImGui.SetNextWindowSize(new(3430, 520));
                ImGui.Begin("Wayfinder Test");
                try
                {
                    ImGui.BeginChild("journal", new(450, 300), true);
                    ImGui.BeginChild("inner", new(300, 200));
                    ImGui.Button("hold", new(220, 120));
                    ImGui.EndChild();
                    ImGui.EndChild();
                    for (int i=0; i<3; i++)
                    {
                        if (i > 0) ImGui.SameLine();
                        button.Invoke(plugin, [modes.GetValue(i), 1100f, ImGui.GetFontSize()]);
                        centers[i] = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * .5f;
                    }
                    ImGui.SetNextWindowPos(new(40, 700), ImGuiCond.Always);
                    popup = ImGui.BeginPopup("##pickQuest");
                    if (popup)
                    {
                        ImGui.Dummy(new(180, 120));
                        if (close) ImGui.CloseCurrentPopup();
                        ImGui.EndPopup();
                    }
                    finish();
                    return (bool)gate.GetValue(null)!;
                }
                finally { ImGui.End(); ImGui.EndFrame(); }
            }
            io.AddMousePosEvent(90,90);
            Frame(); Frame();
            Check(Frame() && io.WantCaptureMouse, "列表及嵌套控件");
            io.AddMouseButtonEvent(0, true); Frame();
            io.AddMousePosEvent(2050, 840); Frame();
            Check(Frame(), "拖出窗口后的按住阶段");
            io.AddMouseButtonEvent(0, false); Frame(); Frame();
            Check(!Frame() && Frame(true), "窗口之外和其他插件");
            io.AddMousePosEvent(2400, 470); Frame();
            Check(Frame(), "空白区域");
            foreach (int i in new[] { 0, 1, 2 })
            {
                io.AddMousePosEvent(centers[i].X, centers[i].Y); Frame(); Frame();
                Check(Frame(), "按钮覆盖 "+i);
                io.AddMouseButtonEvent(0,true); Frame();
                io.AddMouseButtonEvent(0,false); Frame();
                Check(popup, "未选任务时打开选择器 "+i);
                io.AddMousePosEvent(120,760); Frame(); Frame();
                Check(Frame() && popup, "面板外的下拉列表 "+i);
                Check(T("Expedition").GetProperty("Active",all)!.GetValue(expedition) is false, "不可自动执行 "+i);
                close = true; Frame(); close = false; Frame(); Frame();
            }
            // Exercise the complete window. Real clicks must change the
            // visible page, rather than merely modifying a private enum.
            Set("saveIssue", ""); Set("mountFilter", ""); Set("hint", ""); Set("lastEvent", "");
            Set("places", new Dictionary<ushort,string>());
            // Use populated catalogues too. Loading text alone does not
            // exercise filters, summaries or the scrollable result rows.
            var book = Activator.CreateInstance(T("QuestCatalog"))!;
            var sample = Array.CreateInstance(T("CatalogQuest"), 2);
            for (int i = 0; i < 2; i++)
                sample.SetValue(Activator.CreateInstance(T("CatalogQuest"), all, null,
                    [(uint)(66101 + i), i == 0 ? "本地样例" : "跨区样例", (ushort)(41 + i), 15, 1000000u,
                    "发放人", Vector3.One, i == 1, false, false, i == 0, "", "支线任务"], null), i);
            Write(book, "Rows", sample);
            Write(book, "Ready", true);
            Write(book, "Version", 1);
            Set("catalog", book);
            Set("catalogOwner", 5UL);
            Set("catalogArea", (ushort)41);
            var filters = T("Plugin").GetNestedType("CatalogFilter", BindingFlags.NonPublic)!;
            Set("allView", Activator.CreateInstance(filters)!);
            Set("mapView", Activator.CreateInstance(filters)!);
            Set("places", new Dictionary<ushort,string> { [41] = "本地地图", [42] = "异地地图" });
            var draw = T("Plugin").GetMethod("Draw", all)!.CreateDelegate<Action>(plugin);
            var command = T("Plugin").GetMethod("Command", all)!.CreateDelegate<Action<string,string>>(plugin);
            var context = ImGui.GetCurrentContext();
            const string title = "###Wayfinder.Main";
            const string recordTitle = "###Wayfinder.Records";
            var guideType = assembly.GetType("LocalToolkit.Styling.StarterGuide", true)!;
            var stepType = guideType.GetNestedType("Step", all)!;
            var steps = Array.CreateInstance(stepType, 1);
            steps.SetValue(Activator.CreateInstance(stepType, all, null, ["第一步", "模拟教程正文", "提示"], null), 0);
            var guide = Activator.CreateInstance(guideType, all, null, ["/wf", "使用说明测试", steps], null)!;
            Set("guide", guide);
            var contents = T("Plugin").GetMethod("Contents", all)!.CreateDelegate<Action<float>>(plugin);
            string Labels(float width)
            {
                ImGui.NewFrame();
                ImGui.SetNextWindowPos(new(1300,50));
                ImGui.SetNextWindowSize(new(width,790));
                ImGui.Begin("Offline page text");
                try
                {
                    ImGuiP.LogToBuffer(0);
                    try
                    {
                        contents(ImGui.GetFontSize());
                        return System.Text.Encoding.UTF8.GetString(context.LogBuffer.Buf.AsSpan());
                    }
                    finally { ImGui.LogFinish(); }
                }
                finally { ImGui.End(); ImGui.EndFrame(); }
            }
            ImGuiWindowPtr Render(float width, float height = 790)
            {
                gate.SetValue(null, false);
                ImGui.NewFrame();
                try
                {
                    if (ImGuiP.FindWindowByName(title).Handle != null)
                    {
                        ImGui.SetWindowPos(title, new Vector2(15, 15), ImGuiCond.Always);
                        ImGui.SetWindowSize(title, new Vector2(width, height), ImGuiCond.Always);
                    }
                    var stacks = (context.StyleVarStack.Size, context.ColorStack.Size);
                    draw();
                    if (stacks != (context.StyleVarStack.Size, context.ColorStack.Size))
                        throw new Exception("切换页面后样式栈泄漏");
                    return ImGuiP.FindWindowByName(title);
                }
                finally { ImGui.EndFrame(); }
            }

            void CheckRecordsPage(float width)
            {
                var frame = Render(width);
                var floating = ImGuiP.FindWindowByName(recordTitle);
                Check(frame.Active && Get("open") is true && Get("page").ToString() == "Records" &&
                    frame.DC.ChildWindows.Size == 1 && frame.DC.ChildWindows[0].ChildId == frame.GetID("##recordsPage") &&
                    Get("recordsOpen") is false && (floating.Handle == null || !floating.Active),
                    $"主窗口实际显示记录列表且无独立窗口 {width}");
            }

            var setSeparate = T("Plugin").GetMethod("SetSeparateRecordsWindow", all)!.CreateDelegate<Action<bool>>(plugin);
            var windowStore = (ConfigStore)DispatchProxy.Create(T("Plugin").GetField("pi", all)!.FieldType, typeof(ConfigStore));
            Set("pi", windowStore);
            var toggleQuest = T("Plugin").GetMethod("SetBlacklisted", all)!.CreateDelegate<Action<uint, bool>>(plugin);
            var isBlocked = T("Plugin").GetMethod("IsBlacklisted", all)!.CreateDelegate<Func<uint, bool>>(plugin);
            var blockedTarget = T("Plugin").GetProperty("HasBlacklistedTarget", all)!;
            var savedBefore = Get("options");
            toggleQuest(0x80010235u, true);
            windowStore.RejectSave = true;
            toggleQuest(66101, true);
            Check(Get("options") == savedBefore && !isBlocked(66101) && windowStore.Saves == 0 &&
                (string)Get("saveIssue") != "", "黑名单排除副本服务，写入失败保留原设置");
            windowStore.RejectSave = false;
            toggleQuest(66101, true);
            toggleQuest(66101, true);
            Check(isBlocked(66101) && windowStore.Saves == 1 && windowStore.Saved == Get("options") &&
                Blocked(savedBefore).Count == 0, "同一任务只保存一次且不改动旧配置");
            var entriesForBatch = Array.CreateInstance(T("QuestEntry"), 2);
            for (uint i = 0; i < 2; ++i)
                entriesForBatch.SetValue(Activator.CreateInstance(T("QuestEntry"), all, null,
                    [66101u + i, "同名任务", (byte)2], null), i);
            Set("chosen", 66101u); Set("chosenOwner", 5UL); Set("journalOwner", 5UL);
            Set("selected", entriesForBatch.GetValue(0)!); Set("journal", entriesForBatch);
            Write(Get("options"), "SkipWeaponQuests", false);
            foreach (var verb in new[] { "start", "step", "lead" })
            {
                command("/wf", verb);
                Check(T("Expedition").GetProperty("Requested", all)!.GetValue(expedition) is false &&
                    ((string)Get("hint")).Contains("黑名单"), $"黑名单不通过 /wf {verb} 启动已接任务");
            }
            Set("dialog", Activator.CreateInstance(T("QuestInteraction"), all, null, [null, null, null], null)!);
            Set("registeredStart", (5UL, 66102u));
            toggleQuest(66102u, true);
            Check(Get("registeredStart").Equals((0UL, 0u)), "移除已登记待启动的黑名单任务");
            toggleQuest(66102u, false);
            Set("deferredFollows", new HashSet<uint>());
            T("Plugin").GetMethod("BeginBatch", all)!.Invoke(plugin, [entriesForBatch, false]);
            var filteredQueue = Get("batch");
            Check(Read(filteredQueue, "Total") is 1 && Read(Read(filteredQueue, "Current"), "Id") is 66102u &&
                blockedTarget.GetValue(plugin) is false, "按编号跳过已接黑名单，不影响同名任务和无关行程");
            Set("batch", null!);
            Set("dialog", null!);
            T("Expedition").GetMethod("Hold", all)!.Invoke(expedition, [66101u, modes.GetValue(0), "待复核"]);
            Check(blockedTarget.GetValue(plugin) is true, "复核中也能识别被屏蔽的任务");
            T("Expedition").GetMethod("Cancel", all)!.Invoke(expedition, ["模拟复核结束"]);
            T("Expedition").GetMethod("Clear", all)!.Invoke(expedition, null);
            command("/wf", "");
            Render(840);
            var acceptedList = Render(840).DC.ChildWindows[0];
            ImGuiP.ActivateItem(ImGuiP.ImHashStr("###blacklist", acceptedList.GetID((void*)66101)));
            Render(840); Render(840);
            Check(!isBlocked(66101) && Get("chosen") is 66101u, "已接任务行按钮移出，不切换所选任务");
            var acceptedDetail = Render(350).DC.ChildWindows[0];
            ImGuiP.ActivateItem(ImGuiP.ImHashStr("###blacklist", acceptedDetail.GetID((void*)66101)));
            Render(350); Render(350);
            Check(isBlocked(66101) && Labels(350).Contains("移出黑名单"), "窄窗已接任务详情可加入黑名单");
            toggleQuest(66101, false);
            Set("chosen", 0u); Set("chosenOwner", 0UL); Set("journalOwner", 0UL);
            Set("selected", null!); Set("journal", Array.CreateInstance(T("QuestEntry"), 0));
            Write(Get("options"), "SkipWeaponQuests", true);
            Set("hint", ""); Set("hintUntil", 0L);
            command("/wf", "");
            io.AddMousePosEvent(-100,-100);
            Render(840);
            var pageCount = ((Array)T("Plugin").GetField("Pages", all)!.GetValue(null)!).Length;
            foreach (var width in new[] { 840f, 350f })
            {
                var wide = width > 600;
                Render(width);
                var root = Render(width);
                Check(root.Handle != null && root.Active && !root.Hidden &&
                    root.DC.ChildWindows.Size == (wide ? 2 : 1), "任务视图宽窄布局 " + width);
                var em = ImGui.GetFontSize();
                var pad = Math.Clamp(width * .027f, em * .7f, em * 1.7f);
                var rail = MathF.Round(Math.Clamp(width * .198f, em * 12.8f, em * 15.8f));
                if (wide)
                {
                    var list = root.DC.ChildWindows[0];
                    var details = root.DC.ChildWindows[1];
                    var inset = Math.Clamp((width - rail) * .027f, em * .7f, em * 1.7f);
                    Check((list.Flags & details.Flags & ImGuiWindowFlags.NoBackground) != 0 &&
                        list.Pos.Y == details.Pos.Y && list.Size.Y == details.Size.Y &&
                        Math.Abs(list.Pos.X + list.Size.X - details.Pos.X) <= 1,
                        "同一任务面板用分隔线衔接两个滚动区域");
                    Check(Math.Abs(list.Pos.X - root.Pos.X - rail - inset) <= 1 &&
                        Math.Abs(details.Pos.X + details.Size.X - root.Pos.X - width + inset) <= 2 &&
                        Math.Abs(list.Pos.Y - root.Pos.Y - 7.02f * em) <= 1, "侧栏和双行标题保留一致边距");
                    var waves = 0;
                    var fades = new HashSet<uint>();
                    foreach (var v in root.DrawList.VtxBuffer.AsSpan())
                    {
                        if (v.Col == 0xD6FFAABF) ++waves;
                        if ((v.Col & 0x00ffffff) == 0x00ffaabf && (v.Col >> 24) is >0 and <210)
                            fades.Add(v.Col >> 24);
                    }
                    Check(waves >= 40 * 5 && fades.Count >= 12, "页标题波纹直接以不同顶点透明度平滑渐入");
                }
                Vector2 Tab(int index)
                {
                    if (!wide)
                        return root.Pos + new Vector2(pad + 4.8f * em, 3.54f * em);
                    var brand = Math.Clamp(root.Size.Y * .117f, 2.6f * em, 5.3f * em);
                    var section = Math.Clamp((root.Size.Y - 25 * em) * .09f, 1.24f * em, 2.14f * em);
                    var slot = Math.Min(Math.Clamp(root.Size.Y * .064f, 2.15f * em, 3.42f * em),
                        (root.Size.Y - brand - 2 * section - 4.95f * em) / pageCount);
                    return root.Pos + new Vector2(rail * .5f,
                        brand + .13f * em + section * (index >= 4 ? 2 : 1) + slot * (index + .5f));
                }
                foreach (var (index, name, marker) in new[]
                    { (1,"All","任务完成情况"), (2,"Map","自动完成当前地图所有任务"),
                        (3,"Blacklist","任务黑名单"), (4,"Settings","自动跳过所有对话"), (5,"Manual","已接任务支持按搜索结果批量执行"),
                        (0,"Quests","下一步") })
                {
                    var point = Tab(index);
                    io.AddMousePosEvent(point.X, point.Y); Render(width); Render(width);
                    Check(gate.GetValue(null) is true && io.WantCaptureMouse, $"页签不穿透 {name} {width}");
                    io.AddMouseButtonEvent(0,true); Render(width);
                    io.AddMouseButtonEvent(0,false); Render(width);
                    root = Render(width);
                    if (!wide)
                    {
                        Check(context.OpenPopupStack.Size == 1, $"窄窗点击下拉导航 {name}");
                        ImGuiWindowPtr menu = context.OpenPopupStack[0].Window;
                        // Two group headings and a separator, as in the wide navigation.
                        var group = index >= 4;
                        float gap = .42f * em;
                        var choice = menu.DC.CursorStartPos + new Vector2(3 * em,
                            (index + (group ? 2 : 1)) * MathF.Floor(em + gap) + (group ? gap : 0) + .5f * em);
                        io.AddMousePosEvent(choice.X, choice.Y); Render(width); Render(width);
                        Check(gate.GetValue(null) is true && io.WantCaptureMouse, $"下拉导航不穿透 {name}");
                        io.AddMouseButtonEvent(0, true); Render(width);
                        io.AddMouseButtonEvent(0, false); Render(width);
                        root = Render(width);
                        Check(context.OpenPopupStack.Size == 0, $"窄窗选中后关闭下拉导航 {name}");
                    }
                    var lastText = Labels(width);
                    Check(Get("page").ToString() == name && lastText.Contains(marker),
                        $"页签切换后实际画出指定内容 {name} {width}");
                    if (name == "All" || name == "Map")
                        Check(lastText.Contains("本地样例") && lastText.Contains("跨区样例") == (name == "All") &&
                            lastText.Contains(name == "Map" ? "0 / 1" : "1 / 2"), $"完成率和地图范围 {name} {width}");
                    if (name == "Settings")
                    {
                        var toggleAt = lastText.IndexOf(recordsLabel, StringComparison.Ordinal);
                        Check(toggleAt > lastText.IndexOf("40 字", StringComparison.Ordinal) &&
                            toggleAt < lastText.IndexOf("推荐预设", StringComparison.Ordinal),
                            $"执行记录模式开关位于阅读速度说明与执行偏好之间 {width}");
                        Check(lastText.Contains("推荐预设") && lastText.Contains("野外战斗循环") &&
                            lastText.Contains("过场或界面隐藏时自动处理") && lastText.Contains("关窗只隐藏") &&
                            lastText.Contains("手动移动时暂时让出控制") && lastText.Contains("/wf stop") &&
                            lastText.Contains("暂时跳过发光武器任务") && lastText.Contains("点击「停止执行」") &&
                            !lastText.Contains("关闭窗口后继续执行") &&
                            lastText.Contains("接取任务后立刻开始做接取的任务") &&
                            lastText.Contains("接取任务后自动跳过一切") && lastText.Contains("自动进行接取阶段的剧情") && lastText.Contains("回复偏好") &&
                            lastText.Contains("自动进行对话") && lastText.Contains("自动跳过所有动画 CG") &&
                            lastText.Contains("自动翻页阅读速度") && lastText.Contains("20 字") && lastText.Contains("40 字") &&
                            lastText.Contains("自动对话翻页") && lastText.Contains("自动选择对话选项") &&
                            lastText.Contains("自动选择选项") && lastText.Contains("传送与换区") &&
                            lastText.Contains("自动处理寻路途中遭遇的敌人") && lastText.Contains("自动完成野外战斗任务") &&
                            lastText.Contains("战斗结束后恢复原有循环设置") && lastText.Contains("坐骑与飞行") &&
                            lastText.Contains("自动恢复热键栏和界面输入"), $"设置页两组控件均可见 {width}");
                    }
                    if (name == "Manual")
                    {
                        Check(lastText.Contains("优先使用 SPARROW") && lastText.Contains("适合的路段可改用探路者") &&
                            lastText.Contains("委托探路者跨区需允许传送和付费。") && lastText.Contains("组队时也可自己传送") && lastText.Contains("跨区结合游戏交通") &&
                            lastText.Contains("手动取消时不切换导航"), $"功能介绍提供导航和停止指引 {width}");
                        command("/wf", "guide");
                        Check(Get("manualTab") is 1 && Get("page").ToString()=="Manual" &&
                            Labels(width).Contains("模拟教程正文"), $"手动重看新手教程 {width}");
                        Set("manualTab", 2);
                        var versions = Labels(width);
                        Check(versions.Contains("执行记录小窗") && versions.Contains("执行记录默认在主窗口显示"),
                            $"更新历史保留小窗说明并解释新的记录默认值 {width}");
                        Set("manualTab", 3);
                        var thanks=Labels(width);
                        Check(thanks.Contains("肥肥皇帝") && thanks.Contains("查看探路者接口文档") &&
                            !thanks.Contains("DACT") && !thanks.Contains("Daily Routines"),
                            $"致谢和推荐分开 {width}");
                        Set("manualTab", 4);
                        var recommendations=Labels(width);
                        Check(recommendations.Contains("DACT") && recommendations.Contains("FFUI") &&
                            recommendations.Contains("WAYFINDER") && recommendations.Contains("AETHER GHOST") &&
                            recommendations.Contains("DREDGEN") && recommendations.Contains("SPARROW") &&
                            recommendations.Contains("Daily Routines") && !recommendations.Contains("快雀"),
                            $"推荐页包含系列插件和 DR 公告 {width}");
                        command("/wf","help");
                        Check(Get("manualTab") is 0, $"使用说明回到功能介绍 {width}");
                    }
                    if (name == "Quests")
                    {
                        Check(lastText.Contains("自动完成列表内所有任务"), $"列表批量执行入口 {width}");
                        Set("selected", Activator.CreateInstance(T("QuestEntry"), all, null, [10u, "目标", (byte)1], null)!);
                        Set("navigationHint", "缺少导航插件模拟提示");
                        Check(Labels(width).Contains("缺少导航插件模拟提示"), $"任务页显示本次目标的缺失提示 {width}");
                        Set("selected", null!);
                        Check(!Labels(width).Contains("缺少导航插件模拟提示"), $"未选任务时不显示旧提示 {width}");
                        Set("navigationHint", null!);
                    }
                    var panes = root.DC.ChildWindows;
                    Check(panes.Size == (wide && name == "Quests" ? 2 : 1) &&
                        (wide ? panes[0].Pos.X >= root.Pos.X + rail : panes[0].Pos.Y > point.Y) && panes[0].Pos.X >= root.Pos.X &&
                        panes[panes.Size - 1].Pos.X + panes[panes.Size - 1].Size.X <= root.Pos.X + root.Size.X + 1,
                        $"页面未溢出或遮盖导航 {name} {width}");
                    io.AddMousePosEvent(panes[0].Pos.X + 12, panes[0].Pos.Y + 15);
                    Render(width); Render(width);
                    Check(gate.GetValue(null) is true && io.WantCaptureMouse, $"内容区不穿透 {name} {width}");
                    Check(T("Expedition").GetProperty("Active", all)!.GetValue(expedition) is false,
                        $"页面切换不触发自动操作 {name} {width}");
                }
                io.AddMousePosEvent(2400,900); Render(width); Render(width);
                Check(gate.GetValue(null) is false, $"窗外正常交还鼠标 {width}");
                var quickButton = root.Pos + (wide ? new Vector2(rail * .5f, root.Size.Y - em * 2.92f) :
                    new Vector2(root.Size.X - pad - 5.33f * em, 1.18f * em));
                void ClickRecordsEntry()
                {
                    io.AddMousePosEvent(quickButton.X, quickButton.Y); Render(width); Render(width);
                    io.AddMouseButtonEvent(0,true); Render(width);
                    io.AddMouseButtonEvent(0,false); Render(width);
                }
                // Previous action checks may have logged a "select a task" reminder.
                ((Queue<string>)Get("history")).Clear();
                Set("displayedRecords", null!);
                ClickRecordsEntry();
                CheckRecordsPage(width);
                Check(Labels(width).Contains("暂无执行记录"), $"无记录时提供空状态 {width}");
                ClickRecordsEntry();
                Check(Get("page").ToString() == "Quests" && Get("open") is true,
                    $"重复点击侧栏或紧凑顶栏返回任务页 {width}");

                setSeparate(true);
                Check(Get("recordsOpen") is false && Read(windowStore.Saved!, separateRecords) is true,
                    $"启用独立模式只保存偏好，不自动弹窗 {width}");
                ClickRecordsEntry();
                Check(Get("recordsOpen") is true && Get("page").ToString()=="Quests" &&
                    ImGuiP.FindWindowByName(recordTitle).Active, $"侧栏或紧凑顶栏打开独立执行记录 {width}");
                command("/wf","quick"); Render(width);
                Check(Get("recordsOpen") is false && Get("open") is true, $"独立关闭记录时任务面板保持可用 {width}");
                setSeparate(false);
            }

            // Smallest supported window, with a real long line and with a batch active.
            // The outer window must never scroll the controls underneath the fixed footer.
            {
                var em = ImGui.GetFontSize();
                var side = 24 * em;
                ImGuiWindowPtr Minimum()
                {
                    Render(side, side);
                    return Render(side, side);
                }
                Set("context", string.Concat(Enumerable.Repeat("任务目标尚未就绪，需要核对地图和区域。", 12)));
                var small = Minimum();
                var pane = small.DC.ChildWindows[0];
                var footerY = small.Pos.Y + small.Size.Y - 2.2f * em;
                Check(pane.Size.Y >= 9 * em && pane.ScrollMax.Y > 0 && !small.ScrollbarY &&
                    pane.Pos.Y + pane.Size.Y + 6 * em <= small.DC.CursorMaxPos.Y &&
                    small.DC.CursorMaxPos.Y < footerY && small.DC.CursorMaxPos.X <= small.Pos.X + small.Size.X,
                    "最小任务窗的长说明可滚动，执行和批量按钮固定在底栏之上");
                Set("context", "");
                var items = Array.CreateInstance(T("QuestEntry"), 1);
                items.SetValue(Activator.CreateInstance(T("QuestEntry"), all, null, [66108u, "离线任务", (byte)1], null), 0);
                Set("batch", Activator.CreateInstance(T("AcceptedBatch"), all, null, [5UL, items, false], null)!);
                foreach (var target in new[] { "Quests", "Settings", "Map", "All" })
                {
                    Set("page", Enum.Parse(Get("page").GetType(), target));
                    small = Minimum();
                    pane = small.DC.ChildWindows[0];
                    Check(pane.Size.Y >= 11 * em && !small.ScrollbarY &&
                        pane.Pos.Y + pane.Size.Y + 2 * em <= small.DC.CursorMaxPos.Y &&
                        small.DC.CursorMaxPos.Y < footerY && Labels(side).Contains("停止执行"),
                        $"最小窗执行状态和停止按钮保留正文空间 {target}");
                    if (target is "All" or "Map")
                    {
                        var rows = pane.DC.ChildWindows[0];
                        Check(rows.Size.Y > 2 * em && rows.DC.CursorMaxPos.Y <= rows.ClipRect.Max.Y + 1,
                            $"最小窗批量执行中仍保留完整目录行 {target}");
                    }
                }
                Set("batch", null!);
                command("/wf", "");
                small = Minimum();
                var search = small.Pos + new Vector2(17, 3.54f) * em;
                io.AddMousePosEvent(search.X, search.Y); Minimum();
                io.AddMouseButtonEvent(0, true); Render(side, side);
                io.AddMouseButtonEvent(0, false); Render(side, side);
                io.AddInputCharacter('2'); Render(side, side);
                Check(Get("filter") as string == "2", "最小窗在页面下拉右侧保留任务搜索");
                io.AddMousePosEvent(-100, -100); Minimum();
                io.AddMouseButtonEvent(0, true); Render(side, side);
                io.AddMouseButtonEvent(0, false); Render(side, side);
                Set("filter", "");
            }
            var pixel = T("Plugin").GetMethod("Pixel", all)!.CreateDelegate<Func<Vector2,Vector2>>();
            Check(pixel(new(31.45f, 22.78f)) == new Vector2(31, 23) &&
                pixel(new(-.76f, .23f)) == new Vector2(-1, 0), "自绘标题按屏幕像素对齐");
            Render(840);
            var topWindow = Render(840);
            Check((topWindow.Flags & ImGuiWindowFlags.NoTitleBar) != 0, "主窗口没有重叠的系统标题栏");
            void TopClick(float offset)
            {
                var em = ImGui.GetFontSize();
                var rail = MathF.Round(Math.Clamp(topWindow.Size.X * .198f, em * 12.8f, em * 15.8f));
                var pad = Math.Clamp((topWindow.Size.X - rail) * .027f, em * .7f, em * 1.7f);
                var target = topWindow.Pos + new Vector2(topWindow.Size.X - pad, 0) +
                    new Vector2(-offset, 1.725f) * em;
                io.AddMousePosEvent(target.X, target.Y); Render(840); Render(840);
                io.AddMouseButtonEvent(0,true); Render(840);
                io.AddMouseButtonEvent(0,false); Render(840);
            }
            TopClick(12);
            io.AddInputCharacter('7'); Render(840);
            Check(Get("filter") as string == "7", "顶栏搜索直接筛选已接任务");
            TopClick(4.105f);
            Check(Get("page").ToString() == "Settings", "顶栏快捷打开设置");
            TopClick(6.655f);
            CheckRecordsPage(840);
            command("/wf", "quick"); Render(840);
            Check(Get("page").ToString() == "Settings" && Get("filter") as string == "7",
                "顶栏时钟与 quick 共享返回目标并保留任务搜索");
            command("/wf", "hide"); Render(840);
            command("/wf", "records"); CheckRecordsPage(840);
            command("/wf", "hide"); Render(840);
            command("/wayfinder", "执行记录"); CheckRecordsPage(840);
            command("/wf", "记录"); Render(840);
            Check(Get("page").ToString() == "Settings" && Get("open") is true,
                "隐藏记录页后可直接重开并返回原设置页");
            setSeparate(true);
            TopClick(6.655f);
            Check(Get("recordsOpen") is true && Get("page").ToString() == "Settings", "记录小窗不替换主窗口页面");
            Render(840);
            var records = ImGuiP.FindWindowByName(recordTitle);
            Check(records.Handle!=null && records.Active && records.DC.ChildWindows.Size==1, "记录作为独立窗口绘制");
            command("/wf","hide"); Render(840);
            Check(!topWindow.Active && records.Active && Get("recordsOpen") is true, "主窗隐藏仍显示记录");
            var recordPane=records.DC.ChildWindows[0];
            io.AddMousePosEvent(recordPane.Pos.X+10,recordPane.Pos.Y+10);
            Render(840);Render(840);
            Check(gate.GetValue(null) is true && io.WantCaptureMouse, "独立记录区域阻止鼠标穿透");
            void ClickRecords()
            {
                var em=ImGui.GetFontSize();
                var p=records.Pos+new Vector2(records.Size.X-2.7f*em,records.TitleBarHeight()+.66f*em+ImGui.GetFrameHeight()*.5f);
                io.AddMousePosEvent(p.X,p.Y); Render(840); Render(840);
                io.AddMouseButtonEvent(0,true); Render(840);
                io.AddMouseButtonEvent(0,false); Render(840); Render(840);
            }
            var storedPos = records.Pos;
            var storedSize = records.Size;
            ClickRecords();
            Check(Get("recordsExpanded") is true && records.Pos==ImGui.GetMainViewport().WorkPos &&
                records.Size==ImGui.GetMainViewport().WorkSize, "执行记录窗口铺满游戏可用区域");
            var listArea=records.DC.ChildWindows[0];
            Check(listArea.Size.X>records.Size.X-2*ImGui.GetFontSize() &&
                listArea.Size.Y>records.Size.Y-6*ImGui.GetFontSize(), "执行记录列表使用全部剩余宽高");
            ClickRecords();
            Check(Get("recordsExpanded") is false && storedPos==records.Pos && storedSize==records.Size, "还原记录窗口尺寸和位置");
            command("/wf","records"); command("/wf","settings"); Render(840);
            Check(Get("recordsOpen") is false && !records.Active && topWindow.Active, "命令可独立关闭记录小窗");
            setSeparate(false);
            TopClick(12);
            io.AddInputCharacter('2'); Render(840);
            Check(Get("page").ToString() == "All" && filters.GetField("Text", all)!.GetValue(Get("allView")) as string == "2" &&
                Get("filter") as string == "7", "在设置页输入转到全部任务检索，保留已接搜索词");
            TopClick(4.105f);
            Set("filter", "");
            Set("allView", Activator.CreateInstance(filters)!);
            command("/wf", "");
            var config = (ConfigStore)DispatchProxy.Create(T("Plugin").GetField("pi", all)!.FieldType, typeof(ConfigStore));
            Set("pi", config);
            {
                var drawPrice = T("Plugin").GetMethod("DeliveryPriceField", all)!.CreateDelegate<Action<float>>(plugin);
                var original = Get("options");
                var testOptions = Copy(original);
                Write(testOptions, "DeliveryPriceCap", 600);
                Write(testOptions, "AutoBuyDelivery", true);
                Set("options", testOptions);
                void PriceFrame()
                {
                    ImGui.NewFrame();
                    ImGui.SetNextWindowPos(new(10, 10));
                    ImGui.SetNextWindowSize(new(550, 220));
                    ImGui.Begin("Price field", ImGuiWindowFlags.NoTitleBar);
                    drawPrice(ImGui.GetFontSize());
                    ImGui.End();
                    ImGui.Render();
                }
                void ClickPrice(bool inside)
                {
                    io.AddMousePosEvent(35, inside ? 25 : 130); PriceFrame(); PriceFrame();
                    io.AddMouseButtonEvent(0, true); PriceFrame();
                    io.AddMouseButtonEvent(0, false); PriceFrame();
                }
                void PriceKey(ImGuiKey key)
                {
                    io.AddKeyEvent(key, true); PriceFrame();
                    io.AddKeyEvent(key, false); PriceFrame();
                }
                void TypePrice(string value)
                {
                    foreach (char ch in value) { io.AddInputCharacter(ch); PriceFrame(); }
                }
                PriceFrame(); PriceFrame();
                ClickPrice(true); TypePrice("10000");
                Check(config.Saves == 0 && Read(Get("options"), "DeliveryPriceCap") is 600 &&
                    Get("deliveryPriceDraft") as string == "10000", "逐位输入只更新草稿，不写配置");
                PriceKey(ImGuiKey.Enter); ClickPrice(false);
                Check(config.Saves == 1 && Read(Get("options"), "DeliveryPriceCap") is 10000, "回车保存一次，移开焦点不重复保存");
                ClickPrice(true); PriceKey(ImGuiKey.Backspace);
                Check(config.Saves == 1 && Read(Get("options"), "AutoBuyDelivery") is true, "临时清空不关闭采购");
                TypePrice("4500"); ClickPrice(false);
                Check(config.Saves == 2 && Read(Get("options"), "DeliveryPriceCap") is 4500 &&
                    Read(Get("options"), "AutoBuyDelivery") is true, "移开焦点提交一次，保留采购开关");
                ClickPrice(true); TypePrice("0"); PriceKey(ImGuiKey.Escape); ClickPrice(false);
                ClickPrice(true); PriceKey(ImGuiKey.Backspace); ClickPrice(false);
                ClickPrice(true); TypePrice("4500"); ClickPrice(false);
                Check(config.Saves == 2 && Read(Get("options"), "AutoBuyDelivery") is true, "取消、留空或原价不保存");
                ClickPrice(true); TypePrice("0"); PriceKey(ImGuiKey.KeypadEnter);
                Check(config.Saves == 3 && Read(Get("options"), "DeliveryPriceCap") is 0 &&
                    Read(Get("options"), "AutoBuyDelivery") is false, "小键盘回车确认零价后才关闭采购");
                Set("options", original);
                config.Saved = null;
            }
            var large = Array.CreateInstance(T("CatalogQuest"), 2304);
            for (int i = 0; i < large.Length; ++i)
                large.SetValue(Activator.CreateInstance(T("CatalogQuest"), all, null,
                    [(uint)(67000 + i), $"任务{i:D4}", (ushort)(i < 2048 ? 41 : 42), 1 + i % 30, 1000000u,
                     i % 3 == 0 ? "发布甲" : "发布乙", Vector3.One, i % 4 == 2, i % 4 == 1, false, i % 4 == 0,
                     "", i % 8 < 4 ? "支线任务" : "职业任务"], null), large.Length - 1 - i);
            Write(book, "Rows", large);
            Write(book, "Version", 2);
            io.AddMousePosEvent(-100, -100);
            foreach (var name in new[] { "All", "Map" })
            {
                Set("page", Enum.Parse(Get("page").GetType(), name));
                var view = Get(name == "All" ? "allView" : "mapView");
                int Field(string key) => (int)filters.GetField(key, all)!.GetValue(view)!;
                void Update(string key, object value) => filters.GetField(key, all)!.SetValue(view, value);
                int count = name == "All" ? large.Length : 2048;
                var byId = Enumerable.Range(0, count).ToArray();
                var byLevel = byId.OrderBy(i => i % 30).ThenBy(i => i).ToArray();
                var id = T("CatalogQuest").GetProperty("Id", all)!;
                int[] Visible() => ((Array)filters.GetField("Visible", all)!.GetValue(view)!).Cast<object>()
                    .Select(q => (int)(uint)id.GetValue(q)! - 67000).ToArray();
                ImGuiWindowPtr Pane(float w = 840, float h = 790) => Render(w, h).DC.ChildWindows[0];
                void Choose(string tag, string choice)
                {
                    ImGuiP.ActivateItem(Pane().GetID(tag));
                    Pane(); Pane();
                    Check(context.OpenPopupStack.Size == 1, $"{name} 打开 {tag}");
                    ImGuiWindowPtr menu = context.OpenPopupStack[0].Window;
                    ImGuiP.ActivateItem(menu.GetID(choice));
                    Pane(); Pane();
                    Check(context.OpenPopupStack.Size == 0 && config.Saved == Get("options"), $"{name} 保存 {choice}");
                }
                int small = 0;
                foreach (var (width, height) in new[] { (312, 312), (350, 540), (840, 790) })
                {
                    Pane(width, height);
                    var frame = Pane(width, height);
                    var rows = frame.DC.ChildWindows[0];
                    Check(!frame.ScrollbarY && !rows.ScrollbarY && rows.ScrollMax.Y == 0 &&
                        rows.DC.CursorMaxPos.Y <= rows.ClipRect.Max.Y + 1 && rows.Scroll.Y == 0,
                        $"{name} 分页不截断 {width} {rows.ScrollMax.Y} {rows.DC.CursorMaxPos.Y - rows.ClipRect.Max.Y}");
                    Check(Field("PerPage") > small, $"{name} 随窗口调整容量 {width}");
                    small = Field("PerPage");
                }
                Check(Visible().SequenceEqual(byLevel), $"{name} 全目录按等级、同级按编号");
                var pane = Pane();
                ImGuiP.ActivateItem(pane.GetID("下一页"));
                Pane();
                Check(Field("Page") == 1, $"{name} 下一页可操作");
                ImGuiP.ActivateItem(pane.GetID("上一页"));
                Pane();
                Check(Field("Page") == 0, $"{name} 上一页可操作");
                Update("Page", -1);
                Pane();
                Check(Field("Page") == 0, $"{name} 页码下限");
                Update("Page", int.MaxValue);
                Pane();
                Check(Field("Page") == (count - 1) / Field("PerPage"), $"{name} 页码上限");
                Choose("##order", "按任务编号");
                Check(Field("Page") == 0 && Read(Get("options"), name + "SortById") is true &&
                    Visible().SequenceEqual(byId), $"{name} 按编号排序并回到首页");
                Update("Page", 1);
                Choose("##display", "连续滚动");
                var other = name == "Map" ? "All" : "Map";
                Check(Read(Get("options"), name + "Scroll") is true && Read(Get("options"), other + "Scroll") is false &&
                    Read(Get("options"), other + "SortById") is false && Field("Page") == 0 && Field("PerPage") == 0,
                    $"{name} 连续滚动取消分页，另一目录设置不变");
                var scroll = Pane().DC.ChildWindows[0];
                Check(scroll.ScrollbarY && scroll.ScrollMax.Y > count * 25 && scroll.Scroll.Y == 0,
                    $"{name} 数千条任务可滚动");
                io.AddMousePosEvent(scroll.Pos.X + 14, scroll.Pos.Y + 20); Pane(); Pane();
                io.AddMouseWheelEvent(0, -1); Pane(); Pane();
                Check(scroll.Scroll.Y > 0, $"{name} 鼠标滚轮滚动");
                ImGuiP.SetScrollY(scroll, scroll.ScrollMax.Y);
                Pane(); Pane();
                Check(Math.Abs(scroll.Scroll.Y - scroll.ScrollMax.Y) <= 1 && Field("Page") == 0 &&
                    scroll.DC.CursorMaxPos.Y <= scroll.ClipRect.Max.Y + 1, $"{name} 滚动到最后一项");
                // Hover the final selectable, checking its actual ImGui ID instead of just scroll range.
                var pitch = scroll.ContentSize.Y / count;
                // In these bindings PushID(int) uses the pointer-sized overload.
                var last = ImGuiP.ImHashStr("###entry", scroll.GetID((void*)(67000 + count - 1)));
                io.AddMousePosEvent(scroll.Pos.X + scroll.Size.X * .65f,
                    scroll.DC.CursorMaxPos.Y - pitch + ImGui.GetFontSize() * .5f);
                Pane(); Pane();
                Check(context.HoveredId == last, $"{name} 实际可指向末条 {count - 1} {context.HoveredId} {last} {pitch}");
                io.AddMousePosEvent(-100, -100);
                Choose("##order", "按等级");
                Check(Visible().SequenceEqual(byLevel) && scroll.Scroll.Y == 0, $"{name} 重新按等级时回到顶部");
                Update("Text", " 发布甲 "); Update("Group", "职业任务"); Update("Status", 2); Update("Dirty", true);
                Pane();
                Check(Visible().SequenceEqual(byLevel.Where(i => i % 3 == 0 && i % 8 == 4)),
                    $"{name} 等级排序下可接、分类、发放人组合筛选");
                Choose("##order", "按任务编号");
                Check(Visible().SequenceEqual(byId.Where(i => i % 3 == 0 && i % 8 == 4)),
                    $"{name} 切换排序保留组合筛选");
                Update("Text", "67012"); Update("Dirty", true);
                var labels = Labels(840);
                Check(Visible().SequenceEqual([12]) && labels.Contains("任务0012") &&
                    !labels.Contains("上一页") && !labels.Contains("下一页"), $"{name} 编号搜索，滚动时无翻页按钮");
                Choose("##display", "分页浏览");
                labels = Labels(840);
                Check(labels.Contains("上一页") && labels.Contains("下一页") && Field("PerPage") > 0 &&
                    Visible().SequenceEqual([12]), $"{name} 回到分页保留筛选和排序");
                Update("Text", "异地地图"); Update("Group", ""); Update("Status", 0); Update("Dirty", true);
                Pane();
                Check(Visible().SequenceEqual(byId.Where(i => i >= 2048)), $"{name} 搜索地图不跨目录");
                Update("Text", "不存在"); Update("Page", 2); Update("Dirty", true);
                Check(Labels(840).Contains("没有符合条件的任务") && Field("Page") == 0 &&
                    Visible().Length == 0, $"{name} 空结果回到首页");
                Update("Text", ""); Update("Dirty", true);
                Choose("##order", "按等级");
                Check(Visible().SequenceEqual(byLevel) && !Pane().DC.ChildWindows[0].ScrollbarY,
                    $"{name} 恢复分页等级排序");
                ImGuiP.ActivateItem(Pane().GetID("统计"));
                Pane(); Pane();
                Check(Labels(840).Contains("重生之境"), $"{name} 统计页按资料片显示完成情况");
                Update("Tab", 2); Update("StatsVersion", -1);
                var reportLabels = Labels(840);
                Check(reportLabels.Contains("职业任务") && reportLabels.Contains("支线任务"),
                    $"{name} 统计页按分类分组");
                if (name == "All")
                {
                    Update("Tab", 1); Update("StatsVersion", -1);
                    reportLabels = Labels(840);
                    Check(reportLabels.Contains("本地地图") && reportLabels.Contains("异地地图"), "统计页按接取地分组");
                }
                Update("Statistics", false);
                Update("Area", (ushort)41); Update("Group", "职业任务"); Update("Status", 2);
                Update("Text", "67012"); Update("Dirty", true);
                Check(Labels(840).Contains("256 / 1,024") && Visible().SequenceEqual([12]),
                    $"{name} 地图分类统计独立于搜索、状态筛选");
                Update("Text", ""); Update("Status", 0); Update("Area", (ushort)0);
                Update("Group", ""); Update("Dirty", true);
                var sub = Pane().DC.ChildWindows[0];
                ImGuiP.ActivateItem(ImGuiP.ImHashStr("###blacklist", sub.GetID((void*)67000)));
                Pane(); Pane();
                Check(isBlocked(67000) && Visible().SequenceEqual(byLevel) && Labels(840).Contains("移出黑名单") &&
                    Get("page").ToString() == name, $"{name} 直接屏蔽未接任务，保留目录和排序");
                Set("page", Enum.Parse(Get("page").GetType(), "Blacklist"));
                Pane(); Pane();
                Check(Labels(840).Contains("任务0000") && Labels(350).Contains("#67000"), $"{name} 黑名单页显示名称和编号");
                var blacklistFilter = Get("blacklistView");
                void BlacklistSearch(string query)
                {
                    filters.GetField("Text", all)!.SetValue(blacklistFilter, query);
                    filters.GetMethod("Restart", all)!.Invoke(blacklistFilter, null);
                    Pane(); Pane();
                }
                BlacklistSearch("找不到的任务");
                Check(Labels(840).Contains("没有符合条件"), $"{name} 黑名单单独按名称过滤");
                BlacklistSearch("#67000");
                var blockedRows = Pane().DC.ChildWindows[0];
                ImGuiP.ActivateItem(ImGuiP.ImHashStr("###blacklist", blockedRows.GetID((void*)67000)));
                Pane(); Pane();
                Check(!isBlocked(67000) && Labels(840).Contains("暂无任务"), $"{name} 黑名单搜索编号后直接移出");
                BlacklistSearch("");
                Set("page", Enum.Parse(Get("page").GetType(), name));
                Pane(); sub = Pane().DC.ChildWindows[0];
                ImGuiP.ActivateItem(ImGuiP.ImHashStr("###entry", sub.GetID((void*)67000)));
                Pane(); Pane();
                var stack = (Stack<uint>)filters.GetField("Details", all)!.GetValue(view)!;
                Check(stack.TryPeek(out var selectedId) && selectedId == 67000 &&
                    Labels(840).Contains("返回列表"), $"{name} 点未接任务进入详情");
                // Supply a deterministic published tree and render the actual controls,
                // without a game connection or sending a movement request.
                var planRows = Array.CreateInstance(T("QuestPlanRow"), 2);
                for (var d = 0; d < 2; d++)
                    planRows.SetValue(Activator.CreateInstance(T("QuestPlanRow"), all, null,
                        [d, (uint)(67000 + 4 * d), d == 0 ? "目标" : "前置甲", "需要全部完成", false, false], null), d);
                var fakePlan = Activator.CreateInstance(T("QuestPlan"), all, null,
                    [planRows, large.GetValue(large.Length - 5), "前置甲", false], null);
                var cache = T("QuestCatalog").GetField("lastPlan", all)!;
                cache.SetValue(book, fakePlan);
                var pathLabels = Labels(840);
                Check(pathLabels.Contains("查看前置任务") && pathLabels.Contains("前往最早可接取的前置任务") &&
                    pathLabels.Contains("自动完成前置并继续目标任务") && pathLabels.Contains("需要全部完成"),
                    $"{name} 前置树与仅带路、自动执行入口");
                Check(Labels(312).Contains("前置甲"), $"{name} 最窄窗口可查看前置");
                cache.SetValue(book, null);
                ImGuiP.ActivateItem(Pane().GetID("返回列表"));
                Pane(); Pane();
                Check(stack.Count == 0 && Visible().SequenceEqual(byLevel), $"{name} 返回保留列表排序");
                var reportType = T("Plugin").GetNestedType("MapResult", BindingFlags.NonPublic)!;
                Set("mapResult", Activator.CreateInstance(reportType, all, null,
                    [5UL, "清图结束", new[] { (67000u, "未满足等级要求") }], null)!);
                Update("Statistics", true); Update("Tab", 3);
                Check(Labels(840).Contains("未满足等级要求"), $"{name} 查阅本角色清图剩余原因");
                Update("Statistics", false); Update("Tab", 0);

                var ordinary = Array.CreateInstance(T("CatalogQuest"), 3);
                var children = Array.CreateInstance(T("CatalogQuest"), 2);
                for (int i = 0; i < 3; i++)
                {
                    var record = large.GetValue(large.Length - i - 1);
                    ordinary.SetValue(record, i);
                    if (i > 0) children.SetValue(record, i - 1);
                }
                var grouped = Array.CreateInstance(T("QuestGroup"), 1);
                grouped.SetValue(Activator.CreateInstance(T("QuestGroup"), all, null,
                    [ordinary.GetValue(0), children], null), 0);
                var project = filters.GetMethod("Project", all)!;
                var emptyServices = Array.CreateInstance(T("CatalogQuest"), 0);
                project.Invoke(view, [ordinary, emptyServices, grouped]);
                Check(Visible().SequenceEqual([0]) && Labels(840).Contains("展开 2 项后续"),
                    $"{name} 折叠组保留入口和后续数量");
                var foldedPane = Pane().DC.ChildWindows[0];
                ImGuiP.ActivateItem(ImGuiP.ImHashStr("###fold", foldedPane.GetID((void*)67000)));
                Pane();
                project.Invoke(view, [ordinary, emptyServices, grouped]);
                Update("Dirty", false);
                Check(Visible().SequenceEqual([0, 1, 2]) && Labels(840).Contains("收起 2 项后续"),
                    $"{name} 点开组逐项显示原任务");
                Update("Text", "67001"); Update("Dirty", true);
                Check(Labels(840).Contains("任务0001") && Visible().SequenceEqual([1]), $"{name} 搜索直接显示组内任务");

                var markerId = 0x80000000u | 10765293u;
                var svc = Activator.CreateInstance(T("CatalogQuest"), all, null,
                    [markerId, "副本解锁 · 异国的诗人", (ushort)41, 0, 1048548u, "异国的诗人",
                     Vector3.One, false, false, false, true, "已确认入口", "副本解锁"], null)!;
                Write(svc, "DutyEventId", 721793u);
                Write(svc, "MarkerConfirmed", true);
                var serviceArray = Array.CreateInstance(T("CatalogQuest"), 1);
                serviceArray.SetValue(svc, 0);
                var dutyChoices = Array.CreateInstance(T("DutyOption"), 1);
                dutyChoices.SetValue(Activator.CreateInstance(T("DutyOption"), all, null,
                    [12u, 833u, 20094u, "艳翼蛇鸟歼殛战", "艳翼蛇鸟歼殛战"], null), 0);
                var offer = Activator.CreateInstance(T("DutyOffer"), all, null, [svc, 721793u, dutyChoices], null)!;
                void SetBook(string key, object val) => book.GetType().GetField(key, all)!.SetValue(book, val);
                SetBook("owner", 5UL);
                SetBook("dutyOwner", 5UL);
                SetBook("dutyRows", serviceArray);
                var lookup = (System.Collections.IDictionary)book.GetType().GetField("dutyById", all)!.GetValue(book)!;
                lookup[markerId] = offer;
                Write(book, "DutyVersion", name == "All" ? 1 : 3);
                Update("Text", "艳翼蛇鸟"); Update("Status", 13); Update("Dirty", true);
                var serviceText = Labels(840);
                Check(serviceText.Contains("异国的诗人") && serviceText.Contains(name == "All" ? "576 / 2,304" : "512 / 2,048") &&
                    !serviceText.Contains("Lv.0"), $"{name} 副本名可搜现场入口，不改变任务完成率");
                var list = Pane().DC.ChildWindows[0];
                ImGuiP.ActivateItem(ImGuiP.ImHashStr("###entry", list.GetID((void*)(int)markerId)));
                Pane(); Pane();
                var settings = Get("options");
                var enabled = (bool)Read(settings, "AutoUnlockDuties");
                Write(settings, "AutoUnlockDuties", false);
                Check(Labels(840).Contains("仅前往解锁地点") && !Labels(840).Contains("前往并解锁副本"),
                    $"{name} 自动解锁关闭时仅可带路");
                Write(settings, "AutoUnlockDuties", true);
                Check(Labels(840).Contains("前往并解锁副本") && Labels(312).Contains("艳翼蛇鸟歼殛战"),
                    $"{name} 现场入口详情与解锁候选");
                Write(settings, "AutoUnlockDuties", enabled);
                lookup.Clear();
                SetBook("dutyRows", emptyServices);
                Write(book, "DutyVersion", name == "All" ? 2 : 4);
                Check(Labels(840).Contains("没有可核实的现场入口"), $"{name} 不沿用失效的标记");
                stack.Clear();
                Update("Status", 0); Update("Text", ""); Update("Dirty", true);
                Pane();
            }
            command("/wf", "");
            foreach (var alias in new[] { "hide", "隐藏" })
            {
                command("/wf", alias);
                Check(Get("open") is false, "命令隐藏 " + alias);
                command("/wf", "");
                Check(Get("open") is true, "命令重新打开 " + alias);
            }
            foreach (var alias in new[] { "settings", "config", "设置" })
            {
                command("/wf", alias);
                Render(840);
                Check(Get("page").ToString() == "Settings" && Get("filter") as string == "" &&
                    Get("open") is true, "命令直达独立设置，不改变任务搜索 " + alias);
                command("/wf", "");
                Check(Get("page").ToString() == "Quests", "普通命令返回任务视图");
            }
            var activeQuest = Activator.CreateInstance(T("QuestEntry"), all, null, [42u, "测试", (byte)1], null)!;
            T("Expedition").GetMethod("Start", all)!.Invoke(expedition,
                [activeQuest, 1UL, (ushort)132, modes.GetValue(0), 1000L, true]);
            var note = T("Plugin").GetMethod("Note", all)!.CreateDelegate<Action<string, uint?, string?>>(plugin);
            for (int i = 0; i < 105; i++) note("步骤" + i, null, null);
            var history = (Queue<string>)Get("history");
            var entries = history.ToArray();
            Check(entries.Length == 100 && entries[0].EndsWith("步骤5", StringComparison.Ordinal) &&
                entries[^1].EndsWith("步骤104", StringComparison.Ordinal), "两种记录视图只保留最近 100 条");
            command("/wf", "records"); Render(840);
            CheckRecordsPage(840);
            var eventsPane = topWindow.DC.ChildWindows[0];
            Check(eventsPane.ScrollMax.Y > 0 && eventsPane.Pos.Y + eventsPane.Size.Y <
                topWindow.Pos.Y + topWindow.Size.Y - 4.2f * ImGui.GetFontSize(),
                "主窗记录列表独立滚动，执行时预留固定停止栏");
            var eventText = Labels(840);
            Check(eventText.Contains("停止执行") && eventText.Contains("步骤104") &&
                eventText.IndexOf("步骤104", StringComparison.Ordinal) < eventText.IndexOf("步骤103", StringComparison.Ordinal),
                "主窗按新到旧展示记录和停止按钮");

            command("/wf", "settings"); Render(840);
            var originalMode = Get("options");
            int modeSaves = config.Saves;
            var modePane = Render(840).DC.ChildWindows[0];
            ImGuiP.ActivateItem(ImGuiP.ImHashStr("##toggle", modePane.GetID(recordsLabel)));
            Render(840); Render(840);
            Check(config.Saves == modeSaves + 1 && config.Saved == Get("options") &&
                Read(originalMode, separateRecords) is false && Read(Get("options"), separateRecords) is true &&
                Get("page").ToString() == "Settings" && !records.Active && Get("recordsOpen") is false &&
                T("Expedition").GetProperty("Active", all)!.GetValue(expedition) is true,
                "任务进行中可操作真实模式开关，只保存一次且不弹窗、不停止任务");
            command("/wf","records"); Render(840); Render(840);
            Check(records.Active && records.DC.ChildWindows[0].ScrollMax.Y>0 &&
                records.DC.ChildWindows[0].Pos.Y+records.DC.ChildWindows[0].Size.Y <
                records.Pos.Y+records.Size.Y-2.1f*ImGui.GetFontSize(), "记录独立滚动，停止栏固定在下方");
            command("/wf","records"); Render(840);
            Check(!records.Active && T("Expedition").GetProperty("Active",all)!.GetValue(expedition) is true,
                "关记录小窗不停止行程");
            command("/wf", "quick"); Render(840);
            var beforeFailure = Get("options");
            config.RejectSave = true;
            try { setSeparate(false); }
            finally { config.RejectSave = false; }
            Render(840);
            Check(beforeFailure == Get("options") && Read(Get("options"), separateRecords) is true &&
                Get("recordsOpen") is true && records.Active && Get("saveIssue") is string { Length: > 0 },
                "保存失败时保留原偏好和已打开的记录窗口");
            setSeparate(false); Render(840);
            Check(config.Saves == modeSaves + 2 && config.Saved == Get("options") &&
                Read(Get("options"), separateRecords) is false && !records.Active && Get("recordsOpen") is false &&
                Get("page").ToString() == "Settings" && Get("saveIssue") as string == "",
                "重试成功后收起记录小窗并留在设置页");
            command("/wf", "records"); CheckRecordsPage(840);
            Check(history.SequenceEqual(entries) && Labels(840).Contains("步骤104") &&
                T("Expedition").GetProperty("Active", all)!.GetValue(expedition) is true,
                "切换显示方式和保存失败均保留完整执行记录与当前行程");
            command("/wf", "settings");
            Render(840);
            var saveColors = T("Plugin").GetMethod("SaveUiColors", all)!
                .CreateDelegate<Action<Dictionary<string, uint>>>(plugin);
            Dictionary<string, uint> palette = new()
            {
                ["0.Window"] = 0xA1234511, ["0.Rail"] = 0xB2678912, ["0.Header"] = 0xC325F213,
                ["0.Panel"] = 0xD45A5614, ["0.Title"] = 0xE5382615, ["0.Accent"] = 0xF6592716,
                ["0.Decoration"] = 0x47935017, ["0.Selected"] = 0x58995018, ["0.Border"] = 0x69980219,
            };
            static bool HasInk(ImGuiWindowPtr window, uint ink)
            {
                foreach (var v in window.DrawList.VtxBuffer.AsSpan())
                    if (v.Col == ink) return true;
                return false;
            }
            var defaultFrame = Render(840);
            Check(HasInk(defaultFrame, 0xF6050403) && HasInk(defaultFrame, 0x5713100E),
                "默认侧栏与顶栏使用黑灰底色");
            var prior = Get("options");
            saveColors(palette);
            Check(config.Saved == Get("options") && Colors(prior).Count == 0 &&
                !ReferenceEquals(Colors(Get("options")), palette) && Colors(Get("options")).Count == palette.Count &&
                T("Expedition").GetProperty("Active",all)!.GetValue(expedition) is true,
                "任务执行中保存自定义配色，新值独立持久化且任务继续");
            var coloredWindow = Render(840);
            foreach (var (key, ink) in palette)
                Check(HasInk(coloredWindow, ink) || HasInk(coloredWindow.DC.ChildWindows[0], ink),
                    "窗口实际呈现自定义颜色和透明度 " + key);
            saveColors([]);
            var resetWindow = Render(840);
            Check(HasInk(resetWindow, 0xF6050403) && !HasInk(resetWindow, palette["0.Rail"]) &&
                Colors(config.Saved!).Count == 0, "清除覆盖后恢复原主题并保存");
            var beforeSpeed = Get("options");
            var speedControl = Render(840).DC.ChildWindows[0].DC.CursorStartPos + new Vector2(8, .55f) * ImGui.GetFontSize();
            var speedSaves = config.Saves;
            int LiveSpeed() => (int)T("Plugin").GetProperty("LiveReadingSpeed", all)!.GetValue(plugin)!;
            io.AddMousePosEvent(speedControl.X, speedControl.Y); Render(840); Render(840);
            io.AddMouseButtonEvent(0, true); Render(840);
            for (int i = 0; i < 5; ++i)
            {
                io.AddMousePosEvent(speedControl.X - i * 6, speedControl.Y); Render(840);
            }
            Check(config.Saves == speedSaves && Read(Get("options"), "ReadingSpeed") is 8 && LiveSpeed() > 8,
                "拖动阅读速度立即预览，不保存中间值");
            io.AddMouseButtonEvent(0, false); Render(840); Render(840);
            Check(config.Saves == ++speedSaves && config.Saved == Get("options") &&
                Read(Get("options"), "ReadingSpeed") is > 8 and <= 30 &&
                Read(beforeSpeed, "ReadingSpeed") is 8 && T("Expedition").GetProperty("Active", all)!.GetValue(expedition) is true,
                "任务执行中可调整自动翻页阅读速度，保存新值且不中断行程");
            void TypeSpeed(string number)
            {
                io.AddMousePosEvent(speedControl.X, speedControl.Y); Render(840); Render(840);
                io.AddKeyEvent(ImGuiKey.ModCtrl, true); Render(840);
                io.AddMouseButtonEvent(0, true); Render(840);
                io.AddMouseButtonEvent(0, false); Render(840);
                io.AddKeyEvent(ImGuiKey.ModCtrl, false); Render(840);
                foreach (var c in number) { io.AddInputCharacter(c); Render(840); Render(840); }
            }
            TypeSpeed("23");
            Check(config.Saves == speedSaves && LiveSpeed() == 23, "阅读速度逐位输入只改变预览");
            io.AddKeyEvent(ImGuiKey.Enter, true); Render(840);
            io.AddKeyEvent(ImGuiKey.Enter, false); Render(840);
            Check(config.Saves == ++speedSaves && Read(Get("options"), "ReadingSpeed") is 23, "阅读速度回车只保存一次");
            TypeSpeed("17");
            io.AddKeyEvent(ImGuiKey.Escape, true); Render(840);
            io.AddKeyEvent(ImGuiKey.Escape, false); Render(840);
            Check(config.Saves == speedSaves && LiveSpeed() == 23, "取消调速恢复原值");
            TypeSpeed("16");
            command("/wf", "hide"); Render(840);
            Check(config.Saves == speedSaves + 1 && Read(Get("options"), "ReadingSpeed") is 16, "隐藏时提交未结束的调速");
            command("/wf", "settings"); Render(840);
            command("/wf", "");
            var isStop = T("Plugin").GetMethod("IsStopCommand", all)!.CreateDelegate<Func<string, string, bool>>();
            Check(isStop("/wayfinder", "stop") && isStop("/wf", " stop ") && isStop("/wf", "STOP") &&
                !isStop("/other", "stop"), "只识别本插件的 stop 子命令");
            foreach (var arg in new[] { "pause", "停止", "stop all", "stop!", "取消", "暂停", "hide", "settings" })
            {
                Check(!isStop("/wf", arg), "拒绝其他停止别名和多余参数 " + arg);
                command("/wf", arg);
                Check(T("Expedition").GetProperty("Active", all)!.GetValue(expedition) is true,
                    "非停止指令保留任务 " + arg);
            }
            command("/wf", "");
            foreach (var width in new[] { 840f, 350f })
            {
                var labels = Labels(width);
                Check(!labels.Contains("[ 隐藏窗口 ]") && labels.Contains("[ 停止执行 ]"),
                    $"执行栏提供停止按钮 {width}");
                command("/wf","help");
                Check(Labels(width).Contains("点击「停止执行」或输入 /wf stop"), $"使用说明提供停止命令 {width}");
                Set("alias", false);
                Check(Labels(width).Contains("点击「停止执行」或输入 /wayfinder stop"), $"短命令被占用时显示全名 {width}");
                Set("alias", true);
                command("/wf", "");
                Render(width);
                var frame = Render(width);
                var em = ImGui.GetFontSize();
                var rail = width > 600 ? MathF.Round(Math.Clamp(width * .198f, em * 12.8f, em * 15.8f)) : 0;
                var pad = Math.Clamp((width - rail) * .027f, em * .7f, em * 1.7f);
                var where = frame.Pos + new Vector2(width - pad - (width > 600 ? 1.275f : 1.01f) * em,
                    (width > 600 ? 1.725f : 1.18f) * em);
                io.AddMousePosEvent(where.X, where.Y); Render(width); Render(width);
                io.AddMouseButtonEvent(0,true); Render(width);
                io.AddMouseButtonEvent(0,false); Render(width);
                Check(Get("open") is false && T("Expedition").GetProperty("Active",all)!.GetValue(expedition) is true,
                    $"标题栏关闭不停止 {width}");
                command("/wf", "");
                Check(Get("open") is true && T("Expedition").GetProperty("Active",all)!.GetValue(expedition) is true,
                    "再次打开行程仍在");
            }
            Console.WriteLine($"PASS WayfinderWindow · {checks} 项，ImGui {ImGui.GetVersion()}");
        }
        finally { ImGui.DestroyContext(ctx); }
    }
}
