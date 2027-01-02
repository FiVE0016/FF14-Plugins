using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;
using Lumina.Excel.Sheets;

namespace Wayfinder;

public sealed partial class Plugin
{
    private static Vector4 Gold => SuiteColors.Title;
    private static Vector4 Teal => UiPaint.Color(UiPart.Accent, new(.54f, .84f, .89f, 1));
    private static Vector4 Violet => WindowColors.Accent;
    private static Vector4 Quiet => SuiteColors.Muted;
    private static Vector4 Warning => UiPaint.Color(UiPart.Text, new(1, .68f, .51f, 1));
    private static string ModeName(RouteMode m) => m switch
    { RouteMode.Continuous => "连续执行", RouteMode.OneStep => "单步执行", _ => "仅带路" };
    private static string Kind(GoalKind k) => k switch
    {
        GoalKind.Talk => "对话", GoalKind.Interact => "调查", GoalKind.TurnIn => "交付",
        GoalKind.Fight => "战斗", GoalKind.Visit => "到达", GoalKind.Emote => "情感动作", GoalKind.Special => "特殊", _ => "待确认",
    };
    private static string Stage(Journey j) => j switch
    {
        Journey.Travelling => "寻路中", Journey.Verifying => "核对进度", Journey.Planning => "规划中",
        Journey.Recovering => "自动恢复中", Journey.WaitingForUi => "等待界面恢复", Journey.Complete => "已完成", Journey.Paused => "已暂停", _ => "仅分析",
    };

    private string Region(ushort id)
    {
        if (id == 0) return "未知区域";
        if (places.TryGetValue(id, out var region)) return region;
        var text = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(id)?.PlaceName.ValueNullable?.Name.ToString();
        return places[id] = string.IsNullOrWhiteSpace(text) ? $"区域 {id}" : text;
    }

    private static void Help(string text) => SuiteUi.Help(text);

    private static void WrappedTip(string text)
    {
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(20 * ImGui.GetFontSize());
        try { ImGui.TextUnformatted(text); }
        finally { ImGui.PopTextWrapPos(); ImGui.EndTooltip(); }
    }

    private UiColorEditor? colorEditor;
    private bool captured;
    private long hintUntil;
    private string hint = "";


    private void Draw()
    {
        if (disposed) return;
        if (options.Diagnostics) SampleHotbarOverlay();
        CaptureTyping(ImGui.GetIO().WantTextInput);
        if (guide?.TryAutoOpen() == true) OpenGuide();
        drewDeliveryPrice = false;
        readingSpeedActive = false;
        if (!open && !recordsOpen)
        {
            CommitReadingSpeed();
            if (deliveryPriceDraft != null) CommitDeliveryPrice();
            if (Executing || dialog?.Accepting == true || options.FreeEnabled) dialog?.CaptureMouse(ImGui.GetIO().WantCaptureMouse);
            return;
        }
        var em = ImGui.GetFontSize();
        using var appearance = new UiPaint.Scope(options.UiColors, 0, colorEditor);
        using var palette = new SuiteColors.Palette(WindowColors);
        using var style = new SuiteUi.Style(em);
        try
        {
            var owned = false;
            if (open)
            {
                ImGui.SetNextWindowSize(new Vector2(68 * em, 43 * em), ImGuiCond.FirstUseEver);
                ImGui.SetNextWindowSizeConstraints(new Vector2(24 * em, 24 * em), new Vector2(10000));
                var visible = ImGui.Begin("WAYFINDER###Wayfinder.Main", ref open, ImGuiWindowFlags.NoCollapse |
                    CatalogFixed | ImGuiWindowFlags.NoTitleBar);
                try { if (visible) Contents(em); }
                finally { owned = FinishWindow(); }
                if (!open) HideWindow();
            }
            if (recordsOpen)
            {
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(.73f * em));
                try { owned |= DrawRecords(em); }
                finally { ImGui.PopStyleVar(); }
            }
            dialog?.CaptureMouse(owned || ImGui.GetIO().WantCaptureMouse);
            if (owned && !captured)
            {
                captured = true;
                if (options.Diagnostics) log.Information("[WAYFINDER] 已首次接管窗口鼠标，阻止本帧点击传到游戏界面。");
            }
        }
        catch (Exception error)
        {
            open = recordsOpen = false;
            log.Warning("[WAYFINDER] 显示异常，已隐藏窗口并保留执行进度。{Type}", error.GetType().Name);
            return;
        }
        finally
        {
            // Switching pages or closing the settings window can skip the input's deactivation frame.
            if (!readingSpeedActive || !open || page != View.Settings) CommitReadingSpeed();
            if (deliveryPriceDraft != null && (!drewDeliveryPrice || !open || page != View.Settings))
                CommitDeliveryPrice();
        }
    }

    private static bool FinishWindow()
    {
        try { return WindowCapture.Finish(); }
        finally { ImGui.End(); }
    }

    private void HideWindow()
    {
        open = false;
        if (page == View.Manual && manualTab == 1) page = View.Quests;
        if (Executing) Note($"已隐藏窗口，任务继续。输入 {ChatCommand} 重新打开，{ChatCommand} stop 停止。");
    }

    private void PageBody(float em, float width, float height)
    {
        var wide = width > 36 * em;
        var start = ImGui.GetCursorScreenPos().Y;
        if (MapActive || BatchActive) QueueLine(width);
        // Anchor the controls to the panel, independently of the scroll panes.
        // One line of status, two action rows when idle, just Stop when running.
        var gap = ImGui.GetStyle().ItemSpacing;
        var reserve = Executing || page == View.Map ? 2.1f * em + gap.Y :
            page == View.Quests ? ImGui.GetTextLineHeight() + 4.15f * em + 3 * gap.Y : 0;
        var h = MathF.Max(1, MathF.Floor(start + height - ImGui.GetCursorScreenPos().Y - reserve));
        if (page != View.Quests)
        {
            ImGui.BeginChild(page switch
            {
                View.Settings => "##settings", View.All => "##allQuests",
                View.Blacklist => "##blacklist",
                View.Map => "##mapQuests", View.Records => "##recordsPage", _ => "##manual"
            }, new Vector2(width,h), true, page is View.Settings or View.Records ? ImGuiWindowFlags.None : CatalogFixed);
            try
            {
                if (page == View.Manual) GuideTabs.Draw(ref manualTab, guide, Features, ReleaseHistory);
                else if (page == View.Settings) SettingsPage(em);
                else if (page == View.Blacklist) BlacklistPage(em);
                else if (page == View.Records) EventList();
                else if (page is View.Map or View.All) CatalogPage(page == View.Map, em);
            }
            finally { ImGui.EndChild(); }
            if (Executing) StopButton(em, width);
            else if (page == View.Map) MapButton(em, width);
            return;
        }
        // Both panes scroll independently inside one shared panel. Draw the
        // panel once so translucent custom colors never stack at the divider.
        const ImGuiWindowFlags pane = ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoBackground;
        var listWidth = wide ? MathF.Round(Math.Clamp(width * .25f, 15 * em, 25 * em)) : 0;
        if (wide)
        {
            var draw = ImGui.GetWindowDrawList();
            var a = ImGui.GetCursorScreenPos();
            // Match the pixel origin of the adjacent ImGui child windows.
            a.Y = MathF.Floor(a.Y);
            var b = a + new Vector2(width, h);
            var rounding = ImGui.GetStyle().ChildRounding;
            draw.AddRectFilled(a, b, ImGui.GetColorU32(ImGuiCol.ChildBg), rounding);
            draw.AddRect(a, b, RuleInk, rounding);
            draw.AddLine(new(a.X + listWidth, a.Y + .9f * em), new(a.X + listWidth, b.Y - .9f * em), RuleInk);
            ImGui.BeginChild("##journey", new Vector2(listWidth, h), false, pane);
            try { Journal(false); } finally { ImGui.EndChild(); }
            ImGui.SameLine(0, 0);
        }
        ImGui.BeginChild("##details", new Vector2(width - listWidth, h), !wide, wide ? pane : ImGuiWindowFlags.None);
        try
        {
            if (!wide)
            {
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##quest", selected?.Name ?? "选择已接任务"))
                {
                    try { Journal(); } finally { ImGui.EndCombo(); }
                }
            }
            ImGui.PushTextWrapPos(0);
            try { Details(); }
            finally { ImGui.PopTextWrapPos(); }
        }
        finally { ImGui.EndChild(); }
        if (Executing) StopButton(em, width);
        else
        {
            StatusLine(Footer(wide), width, selected == null || context != "" ? Gold : Quiet);
            var cell = MathF.Floor((width - 2 * gap.X) / 3);
            ImGui.BeginDisabled(selected != null && IsBlacklisted(selected.Id));
            try
            {
                RunButton(RouteMode.Lead, cell, em);
                ImGui.SameLine();
                RunButton(RouteMode.OneStep, cell, em);
                ImGui.SameLine();
                ImGui.PushStyleColor(ImGuiCol.Button, WindowColors.Selected);
                try { RunButton(RouteMode.Continuous, width - 2 * (cell + gap.X), em); }
                finally { ImGui.PopStyleColor(); }
            }
            finally { ImGui.EndDisabled(); }

            ImGui.BeginDisabled(!journal.Any(q => Matches(q) && !IsBlacklisted(q.Id)));
            try
            {
                if (ImGui.Button("自动完成列表内所有任务", new Vector2(width, 2.05f * em))) StartBatch();
            }
            finally { ImGui.EndDisabled(); }
            if (ImGui.IsItemHovered()) WrappedTip("按当前搜索结果依次连续执行，跳过黑名单任务。沿用传送、费用与交付设置。暂时做不了的保留在日志里。");
            ImGui.SetNextWindowSizeConstraints(new Vector2(15 * em, 5 * em), new Vector2(23 * em, 17 * em));
            if (ImGui.BeginPopup("##pickQuest"))
            {
                try
                {
                    ImGui.TextColored(Teal, "选好任务后，再点执行");
                    Journal();
                }
                finally { ImGui.EndPopup(); }
            }
        }
    }

    private static void StatusLine(string text, float width, Vector4 ink)
    {
        var split = text.IndexOf('\n');
        var line = split < 0 ? text : text[..split];
        if (ImGui.CalcTextSize(line).X > width)
        {
            var end = Math.Clamp((int)(width / ImGui.GetFontSize()), 1, line.Length);
            while (end > 0 && ImGui.CalcTextSize(line[..end] + "…").X > width) --end;
            if (end > 0 && char.IsHighSurrogate(line[end - 1])) --end;
            line = line[..end] + "…";
        }
        ImGui.TextColored(ink, line);
        if (ImGui.IsItemHovered()) WrappedTip(text);
    }

    private string Footer(bool wide)
    {
        if (recovery.Pending) return recovery.Reason;
        if (hintUntil > Environment.TickCount64) return hint;
        if (selected == null)
        {
            if (journal.Length == 0) return context != "" ? context : "暂无可选的已接任务。";
            return wide ? "先在左侧选择任务，或点击下方按钮选任务。" : "点击下方按钮选择任务。";
        }
        if (context.Length != 0) return context;
        if (run.Active) return run.Status;
        if (IsBlacklisted(selected.Id)) return BlacklistHint;
        if (SkipWeapon(selected.Id)) return WeaponHint;
        if (run.ForMode(RouteMode.Continuous, goals, zone, position) == null)
            return "可以启动，自动接续剧情并查找目标。";
        return $"已选 · {selected.Name}    {run.Status}";
    }

    private void RunButton(RouteMode mode, float width, float em)
    {
        if (ImGui.Button(ModeName(mode), new Vector2(width, 2.1f * em)))
        {
            if (selected == null || chosen == 0 || !Matches(selected))
            {
                ImGui.OpenPopup("##pickQuest");
                Note("请先选择任务，选择后需再次点击执行。");
                return;
            }
            hintUntil = 0;
            Start(mode);
            if (!run.Active && hintUntil==0)
            {
                hint = run.Status;
                hintUntil = Environment.TickCount64 + 5000;
            }
        }
        if (!ImGui.IsItemHovered()) return;
        var message = selected == null ? "打开任务选择。选择本身不会启动行程。" :
            context != "" ? context :
            mode == RouteMode.Lead && run.ForMode(mode, goals, zone, position) == null ?
                run.Reason(mode, goals, zone, position) :
            mode switch
            {
                RouteMode.Lead => "只到达目标附近，不点击对象。进入触发区可能推进任务。",
                RouteMode.OneStep => "确认一次任务进度变化后停止。",
                _ => "逐步执行当前任务。只有地点可信时先到标记处，等进度更新后继续。",
            };
        WrappedTip(message);
    }

    private void Journal(bool search = true)
    {
        Section("已接任务", "只读取当前角色已接取的普通任务。选择任务只更新预览，不会启动角色。执行期间先停止再切换。");
        var count = 0;
        if (search)
        {
            ImGui.BeginDisabled(Executing);
            try
            {
                var term = filter;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputTextWithHint("##filter", "任务名或编号", ref term, 96)) Filter(term);
            }
            finally { ImGui.EndDisabled(); }
        }
        foreach (var q in journal)
        {
            if (!Matches(q)) continue;
            count++;
            ImGui.PushID((int)q.Id);
            try
            {
                ImGui.BeginDisabled(Executing);
                try
                {
                    var label = SkipWeapon(q.Id) ? q.Name + "  ·  已跳过" : q.Name;
                    if (ImGui.Selectable(label, chosen == q.Id, ImGuiSelectableFlags.None, BlacklistRowSize(ImGui.GetFontSize() * 1.37f))) Select(q.Id);
                    if (chosen == q.Id)
                    {
                        var min = ImGui.GetItemRectMin();
                        var max = ImGui.GetItemRectMax();
                        ImGui.GetWindowDrawList().AddLine(min, new(min.X, max.Y), AccentInk, 3);
                    }
                    if (ImGui.IsItemHovered()) WrappedTip($"{q.Name}  ·  {q.Id}");
                }
                finally { ImGui.EndDisabled(); }
                BlacklistButton(q.Id);
            }
            finally { ImGui.PopID(); }
        }
        if (count == 0) ImGui.TextWrapped(journal.Length == 0 ? "暂无可读取的普通任务。" : "没有匹配的任务。");
    }

    private void Details()
    {
        if (context != "") ImGui.TextColored(Warning, context);
        if (selected is { } quest)
        {
            ImGui.TextColored(Gold, quest.Name);
            ImGui.PushID((int)quest.Id);
            try { BlacklistButton(quest.Id, false); }
            finally { ImGui.PopID(); }
            if (IsBlacklisted(quest.Id)) ImGui.TextWrapped(BlacklistHint);
            ImGui.TextColored(Quiet, $"#{quest.Id}     阶段 {quest.Sequence}     已确认变化 {run.Steps} 次");
        }
        ImGui.TextWrapped(run.Status);
        if (run.State == Journey.Idle && context == "" && selected != null && navigationHint != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Warning);
            try { ImGui.TextWrapped(navigationHint); }
            finally { ImGui.PopStyleColor(); }
        }
        if (run.Active && lastEvent.Length > 0 && lastEvent != run.Status) ImGui.TextWrapped(lastEvent);
        Section("下一步", "仅带路到目标附近。单步执行到首次确认进度变化。连续执行可自动接续后续任务。传送和换区不消耗单步次数。" + StopHelp + "已被游戏接受的传送可能仍会完成。");
        var standard = run.ForMode(RouteMode.Continuous, goals, zone, position);
        var blocked = selected != null && IsBlacklisted(selected.Id);
        if (!blocked && !run.Active && standard != null && !Expedition.CanAct(standard, standard.Territory))
            ImGui.TextColored(Gold, "连续执行会先到标记处，等任务进度更新后继续。");
        var best = run.Locked ?? standard ?? run.ForMode(RouteMode.Lead, goals, zone, position);
        if (!blocked && !run.Active && standard == null && best != null)
            ImGui.TextColored(Gold, "可先带路，连续执行会根据现场变化继续寻找目标。");
        if (!blocked && selected != null && goals.Length == 0) ImGui.TextWrapped("当前没有地点，仍可启动。会接续打开的剧情，并从任务栏、地图与现场查找目标。");
        if (!blocked && best == null && goals.Length > 0) ImGui.TextWrapped("连续执行会按当前换区设置核对候选地点和现场对象，目标可用后自动继续。");
        if (best != null && best.Territory != zone)
        {
            ImGui.TextColored(Gold, $"{Region(zone)} → {Region(best.Territory)}");
            ImGui.TextWrapped(!options.Teleport ? "只用免费换区通道，不发起大水晶传送。" :
                options.Strategy == FareMode.FreeOnly ? "仅允许零金币路线，找不到时暂停。" :
                $"{FareName(options.Strategy)} · 启动后可能自动消耗金币。");
        }
        if (goals.Length > 0 && goals.All(g => g.AllRequired && g.ProgressVerified))
            ImGui.TextColored(Gold, $"还需交谈 {goals.Length} 人");
        foreach (var g in goals)
        {
            var pick = best != null && Expedition.Same(best, g);
            var distance = g.Territory == zone ? $"  ·  {Vector3.Distance(position,g.Position):F0} 米" : "";
            ImGui.TextColored(pick ? Teal : Quiet, $"{(pick ? "◆" : "◇")} {Kind(g.Kind)}  ·  {g.Name}");
            ImGui.TextWrapped($"{Region(g.Territory)}{distance}  ·  {g.Evidence}");
        }
        Section("当前行程");
        ImGui.TextColored(Quiet, !options.CrossZones ? "仅本区" : !options.Teleport ?
            "免费通道" : FareName(options.Strategy));
        ImGui.SameLine();
        ImGui.TextColored(Violet, options.Mount ? MountLabel() : "步行");
        ImGui.TextWrapped(options.SkipDialogue ? "快速跳过对白" :
            options.Advance ? "自动进行对话" : "手动翻页");
        if (ImGui.Button("调整设置", new Vector2(7 * ImGui.GetFontSize(),0))) page = View.Settings;
    }

    private string ChatCommand => alias ? "/wf" : "/wayfinder";
    private void StopButton(float em, float width)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, UiPaint.Color(UiPart.Button, new(.45f,.16f,.24f,1)));
        try
        {
            if (ImGui.Button("停止执行", new Vector2(width, 2.1f * em))) Stop("已手动停止。");
        }
        finally { ImGui.PopStyleColor(); }
    }

    private string StopHelp => $"关窗只隐藏，手动移动时暂时让出控制。点击「停止执行」或输入 {ChatCommand} stop 可停止当前行程并清除待恢复计划。";

    private void Features()
    {
        Section("任务与执行");
        ImGui.TextWrapped("已接任务支持按搜索结果批量执行。「当前地图」按接取地统计，自动执行覆盖整张地图，不受浏览筛选影响。");
        ImGui.TextWrapped("在任务行或详情点击「加入黑名单」，所有角色都会跳过该任务。已接任务保留在游戏日志中，仍能手动完成。在「任务黑名单」按名称或编号查找并移出。副本解锁入口单独由设置控制。");
        ImGui.TextWrapped("点任务名查看前置，点「展开」逐项查看受阻后续。可以只前往发放人，也可让罗盘完成前置并继续目标。确认图标、任务和发放人都匹配后才会接取。切换职业与清图时追溯外地前置需在设置中分别开启。「统计」可查看各资料片、地图、分类和上轮清图结果。副本解锁入口按现场标记单列。开启「自动处理副本解锁菜单」后清图会一并处理，不会报名。");
        ImGui.TextWrapped("选择一项已接任务，查看地点和判断依据。「仅带路」到达后停止，「单步执行」推进一次任务进度，「连续执行」可自动接续后续任务。");
        Section("导航与交通");
        ImGui.TextWrapped("查看任务、在目标旁交互无需寻路插件。前往任务地点、接取任务和野外追击优先使用 SPARROW，跨区结合游戏交通。SPARROW 不可用或路线失败时，适合的路段可改用探路者。委托探路者跨区需允许传送和付费。手动取消时不切换导航。");
        ImGui.TextWrapped("同区可骑乘、飞行或走免费都市传送网。跨区会核对费用、直达水晶和可用出口。组队时也可自己传送，队友可自行决定是否接受邀请。特殊水域、渡船和驿站受当前导航能力与地图限制。野外遇敌和任务战斗可在设置中分别开关。");
        Section("执行记录与停止");
        ImGui.TextWrapped($"点击左下角「执行记录」、顶栏时钟或输入 {ChatCommand} records，查看最近 100 条记录。默认在主窗口内显示，再次点击或输入同一命令返回原页面。在「设置」开启「执行记录使用独立窗口」后，可单独开关、拖动、铺满或还原记录窗口。");
        ImGui.TextWrapped("进度以游戏任务日志为准。接取后默认自动连续执行，可在设置中关闭。" + StopHelp + "已提交的操作仍可能完成。");
        ImGui.TextWrapped($"{ChatCommand} 打开任务，{ChatCommand} guide 新手教程，{ChatCommand} settings 打开设置，{ChatCommand} stop 停止。");
    }

    private static void ReleaseHistory()
    {
        Section("1.0.0.122   ·   分组搜索与室内路线");
        ImGui.TextWrapped("优先寻找当前还缺的任务物件，按实际布置和现场对象选点。接近路线受阻时改查其他方向。执行记录显示目标、依据、失败原因和接下来的动作。");
        Section("1.0.0.121   ·   步行接近室内目标");
        ImGui.TextWrapped("任务目标在遮挡下或飞行多次受阻时，先寻找同层开阔落点。着陆并下马后，沿地面路线接近原目标，重新确认交互范围。");
        Section("1.0.0.120   ·   搜索区任务道具");
        ImGui.TextWrapped("搜索区只要求对一个目标使用道具时，即使任务没有显示数量，也会核实任务说明、道具和目标位置，抵达后再确认现场对象。");
        Section("1.0.0.119   ·   剧情和飞行接续");
        ImGui.TextWrapped("普通对白收起后又出现时，重新核实任务和对话人物。仍无进展的任务本轮暂放。搭配 SPARROW 0.2.0.32 可提前核对落点，减少飞到人物附近时的停顿。");
        Section("1.0.0.118   ·   任务黑名单");
        ImGui.TextWrapped("可在全部任务、当前地图、已接任务或前置列表中加入黑名单。已接和未接任务均可排除，任务进度与完成率仍以游戏为准。");
        Section("1.0.0.115   ·   执行记录");
        ImGui.TextWrapped("执行记录默认在主窗口显示。可在设置中改为独立窗口，两种模式共用记录，切换不影响任务。");
        Section("1.0.0.103   ·   阅读速度");
        ImGui.TextWrapped("自动翻页阅读速度仍会即时生效，松开滑块或结束数字输入后只保存一次。执行任务期间也能调整。");
        Section("1.0.0.102   ·   采购单价");
        ImGui.TextWrapped("每件最高价在回车或离开输入框时保存。清空重填时保留原来的自动购买开关，确认填入 0 才关闭。按 Esc 取消修改。");
        Section("1.0.0.101   ·   执行记录小窗");
        ImGui.TextWrapped("执行记录可独立开关、拖动和铺满游戏区域。在小窗中也能停止执行。使用说明收录功能介绍、新手教程、更新历史、致谢与插件推荐。每次更新后自动显示一次教程。");
        Section("1.0.0.100   ·   界面输入恢复");
        ImGui.TextWrapped("核实任务交互结束后的残留阻塞，确认界面持续空闲后尝试恢复鼠标输入。可在设置里关闭。");
        Section("1.0.0.93   ·   道具与寻路衔接");
        ImGui.TextWrapped("对地使用道具前核对施放距离和视线。进入可用范围时停止引导，站稳后再确认。");
        Section("1.0.0.91   ·   搜索区与战后对话");
        ImGui.TextWrapped("同一区域有多个调查物件时，按任务进度核对剩余目标。战斗结束后重新确认需要对话的人物。");
    }

    private void TravelSettings()
    {
        Section("传送与换区");
        var prefs = options.Copy();
        var zones = prefs.CrossZones;
        if (Switch("自动换区并续接", ref zones)) { prefs.CrossZones = zones; Save(prefs); }
        Help("仅在目标可靠且需要换区时启用。优先本区，远处有多个不明确的候选时不出发。抵达后复核角色、任务和目标，单步模式仍只推进一步。");
        ImGui.BeginDisabled(!zones);
        try
        {
            var tp = prefs.Teleport;
            if (Switch("允许传送和付费交通", ref tp)) { prefs.Teleport = tp; Save(prefs); }
            Help("大水晶、渡船或陆行鸟驿站仍受下方费用策略限制。关闭后仅允许步行、骑乘飞行、地图出入口及免费城内水晶。");
            ImGui.BeginDisabled(!tp);
            try
            {
                var fare = prefs.AutoPayFares;
                if (Switch("自动支付船费与驿站费", ref fare)) { prefs.AutoPayFares = fare; Save(prefs); }
                Help("默认开启。只用于当前任务路线的渡船、NPC 交通和陆行鸟驿站，仍遵守费用策略和金币保留额度。关闭时不规划这类交通，仍可使用大水晶。不会代点其他付款窗口。");
                ImGui.BeginDisabled(!fare || prefs.Strategy == FareMode.FreeOnly);
                try
                {
                    var ferryEnabled = prefs.FerryFallback;
                    if (Switch("渡船异常自动接续", ref ferryEnabled)) { prefs.FerryFallback = ferryEnabled; Save(prefs); }
                    Help("此项仅补救 MappingTheRealm（MTR）的异常船票。SPARROW 带路时，WAYFINDER 直接核对船员、目的地、票价和余额。每张票最多确认一次。旧窗口、手动操作或报价变化时不付款。");
                }
                finally { ImGui.EndDisabled(); }
                ImGui.SetNextItemWidth(ImGui.GetFontSize() * 8);
                if (ImGui.BeginCombo("费用策略", FareName(prefs.Strategy)))
                {
                    try
                    {
                        foreach (var mode in Enum.GetValues<FareMode>())
                            if (ImGui.Selectable(FareName(mode), prefs.Strategy == mode))
                            { prefs.Fare = (int)mode; Save(prefs); }
                    }
                    finally { ImGui.EndCombo(); }
                }
                Help("最短耗时优先直达水晶，再看可用交通。最低费用优先免费，可支付时再比较费用。禁止付费只用零金币水晶或免费通道，禁用付费驿站和渡船。前两项可能直接扣费。组队时也可使用大水晶，游戏可能向队友发送邀请。");
            }
            finally { ImGui.EndDisabled(); }
        }
        finally { ImGui.EndDisabled(); }
        Section("坐骑与飞行");
        var mount = prefs.Mount;
        if (Switch("长途自动骑乘", ref mount)) { prefs.Mount = mount; Save(prefs); }
        Help("同图长途、跨区或优先飞行越过高差时可自动上马。可以骑着自己的坐骑启动，允许飞行时也可在空中启动。到达后核对落点再下马，下次召唤才使用指定坐骑。");
        ImGui.BeginDisabled(!mount);
        try
        {
            MountPicker();
            var flight = prefs.Flight;
            if (Switch("允许飞行", ref flight)) { prefs.Flight = flight; Save(prefs); }
            Help("探路者自行规划骑乘和飞行。SPARROW 在已解锁飞行的区域优先尝试飞行，目标旁无法降落时尝试附近落点。手动停止后不会在空中强制下马。");
            ImGui.BeginDisabled(!flight);
            try
            {
                var preferFlight = prefs.PreferFlight;
                if (Switch("优先飞行接近目标", ref preferFlight)) { prefs.PreferFlight = preferFlight; Save(prefs); }
                Help("默认开启。同图距离至少 50 米或高差至少 8 米时，能飞就优先骑乘飞行，到目标附近落地下马。近距离平地和禁飞区按地面路线选择。");
            }
            finally { ImGui.EndDisabled(); }
        }
        finally { ImGui.EndDisabled(); }
    }

    private bool Persist(Settings updated)
    {
        try
        {
            pi.SavePluginConfig(updated);
            options = updated;
            saveIssue = "";
            return true;
        }
        catch (Exception) { saveIssue = "保存失败，已保留原设置。"; return false; }
    }

    private void Save(Settings updated)
    {
        if (Executing) return;
        updated.Upgrade();
        var old = options;
        if (!Persist(updated)) return;
        if (old.AutoUnlockDuties != updated.AutoUnlockDuties) dialog?.CancelUnlocks();
        if (old.FreeEnabled && !updated.FreeEnabled) dialog?.Free.Reset();
        else if (old.SkipDialogue != updated.SkipDialogue || old.FreeAdvance != updated.FreeAdvance ||
            old.FreeChoices != updated.FreeChoices ||
            old.AnswerStyle != updated.AnswerStyle) dialog?.Free.Pause();
        if (!options.StartOnAccept) acceptance.CancelStart();
        run.CrossZones = options.CrossZones;
    }
}
