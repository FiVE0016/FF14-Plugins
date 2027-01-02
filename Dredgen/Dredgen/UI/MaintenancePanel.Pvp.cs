using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    internal enum PvpPage { Jobs, Targets, Survival, Tactics, Stats, Map, Manual, Input }
    private const uint MonkJob = 20;
    private static readonly string[] PvpPages = ["职业", "选敌", "生存", "战术", "统计", "地图", "说明", "按键"];
    private static readonly uint[] PvpJobs =
        [PvpPaladinPolicy.Job, PvpWarriorPolicy.Job, PvpWhiteMagePolicy.Job, PvpSagePolicy.Job,
         PvpBlackMagePolicy.Job, PvpSummonerPolicy.Job, PvpMachinistPolicy.Job, MonkJob,
         PvpNinjaPolicy.Job, PvpViperPolicy.Job];
    private static PvpPage pvpPage;
    internal static PvpPage ActivePage
    {
        get => pvpPage;
        set
        {
            pvpPage = value;
            if (value == PvpPage.Input) InputSettingsPage.Select(null);
        }
    }
    private static uint pvpPreviewJob;
    private static uint? pvpLastJob;
    private static string? pvpWhiteMageStableCastError, pvpWhiteMageCureAreaError, pvpWhiteMageMiracleError;
    private static string? pvpBlackMageAreaError, pvpBlackMageElementsError, pvpBlackMageDrainError;
    private static string? pvpNinjaNinjutsuError, pvpNinjaExecutionError, pvpViperLimitError, pvpMeleeRetreatError;
    private static string? pvpPauseWrathError, pvpSageEukrasiaError, pvpSageToxikonError;
    private static string? pvpSagePhlegmaError, pvpSagePneumaError, pvpSageKardiaError, pvpSageLinkTimingError;
    private static long pvpComboCopiedUntil;
    private static readonly PvpControlMode[] ControlModes = Enum.GetValues<PvpControlMode>();
    private static string? pvpSaveError, pvpAllSkillsError, pvpStartError;
    private static string? pvpAutoLimitError, pvpGuardianFocusError;
    private static string? pvpTargetingError, pvpPreferSelectedError, pvpPracticeError, pvpPrioritizeElixirError, pvpPursueElixirError;
    private static string? pvpFocusFireError, pvpBurstGuardError;
    private static string? pvpSpiteDefenseError, pvpNinjaDefenseError, pvpNinjaPrehealError;
    private static string? pvpSheathedError, pvpMachinistError, pvpSprintError, pvpElixirError;
    private static string? pvpMachinistFollowError;
    private static string? pvpMachinistAdvanceError, pvpMachinistGuardError;
    private static string? pvpRetreatSprintError, pvpSprintDiagnosticsError;
    private static string? pvpIconError, pvpSealRockIconError;
    internal static Func<string?>? BossStatus;
    internal static Func<string?>? BlessingStatus;
    private static string? pvpBossSaveError, pvpBlessingSaveError;
    private static string? pvpMountError, pvpMountChoiceError, pvpMountProtectionError, pvpMountDiagnosticsError;
    private static string? pvpSmartDashError, pvpAutoDashError, pvpHoldObjectiveError;
    private static string? pvpSummonerLimitError, pvpSummonerCometError;
    private static string? pvpPaladinLimitError, pvpWarriorLimitError, pvpWarriorFrontlinePullError;
    private static long pvpMacroCopiedUntil;
    private static string? pvpPurifyError, pvpGuardError, pvpHealError, pvpSmartRecoveryError, pvpAbilitiesError, pvpRoleError;
    private static int? pvpGuardEdit, pvpHealEdit;

    internal static void SelectPvpTopic(HelpTopic topic)
    {
        if (InputSettingsPage.Contains(topic)) InputSettingsPage.Select(topic);
        SelectTacticalTab(topic);
        SelectDashTab(topic);
        pvpPage = PageFor(topic);
        pvpPreviewJob = JobFor(topic);
        // A search may open this page for the first time after a job change.
        pvpLastJob = null;
    }

    internal static PvpPage PageFor(HelpTopic topic) => topic switch
        {
            _ when InputSettingsPage.Contains(topic) => PvpPage.Input,
            _ when topic == ToolboxHelp.PvpMap || ToolboxHelp.MapViewerDetails.Contains(topic) => PvpPage.Map,
            _ when ToolboxHelp.TacticalTopics.Contains(topic) || ToolboxHelp.RadarDetails.Contains(topic) ||
                   ToolboxHelp.DistanceDetails.Contains(topic) || ToolboxHelp.MapDetails.Contains(topic) ||
                   topic == ToolboxHelp.MapHotbarHelp => PvpPage.Tactics,
            _ when topic == ToolboxHelp.PvpStats || topic == MemoryHelpTopics.Diagnostics ||
                   ToolboxHelp.ReportDetails.Contains(topic) => PvpPage.Stats,
            _ when topic == ToolboxHelp.BossPvpTarget || topic == ToolboxHelp.PvpSnowBlessing || topic == ToolboxHelp.PvpTargeting || topic == ToolboxHelp.PvpPreferSelected ||
                   topic == ToolboxHelp.PvpPrioritizeElixir || topic == ToolboxHelp.PvpPursueElixir || topic == ToolboxHelp.PvpFocusFire || topic == ToolboxHelp.PvpWhileSheathed ||
                   topic == ToolboxHelp.PvpPractice => PvpPage.Targets,
            _ when topic == ToolboxHelp.PvpAutoPurify || topic == ToolboxHelp.PvpAutoGuard ||
                   topic == ToolboxHelp.PvpGuardThreshold || topic == ToolboxHelp.PvpBurstGuard ||
                   topic == ToolboxHelp.PvpSpiteDefense || topic == ToolboxHelp.PvpNinjaDefense || topic == ToolboxHelp.PvpNinjaPreheal ||
                   topic == ToolboxHelp.PvpAutoRecuperate || topic == ToolboxHelp.PvpHealThreshold || topic == ToolboxHelp.PvpSmartRecovery ||
                   topic == ToolboxHelp.PvpSmartDash || topic == ToolboxHelp.PvpAutoDash || topic == ToolboxHelp.PvpHoldObjective || topic == ToolboxHelp.PvpDashConditions ||
                   ToolboxHelp.DashDetails.Contains(topic) || topic == ToolboxHelp.MountCurrent || topic == ToolboxHelp.MountRandom ||
                   topic == ToolboxHelp.PvpMountProtection || topic == ToolboxHelp.PvpMountDiagnostics ||
                   topic == ToolboxHelp.PvpSealRockMount || topic == ToolboxHelp.PvpAutoSprint || topic == ToolboxHelp.PvpRetreatSprint ||
                   topic == ToolboxHelp.PvpSprintDiagnostics || topic == ToolboxHelp.PvpAutoElixir => PvpPage.Survival,
            _ => PvpPage.Jobs,
        };
    internal static uint JobFor(HelpTopic topic) => topic switch
        {
            _ when topic == ToolboxHelp.PvpPaladinLimit || topic == ToolboxHelp.PvpGuardianFocusFirst => PvpPaladinPolicy.Job,
            _ when topic == ToolboxHelp.PvpWarriorLimit || topic == ToolboxHelp.PvpWarriorFrontlinePull => PvpWarriorPolicy.Job,
            _ when topic == ToolboxHelp.PvpSummonerLimit || topic == ToolboxHelp.PvpSummonerComet => PvpSummonerPolicy.Job,
            _ when topic == ToolboxHelp.PvpMachinistAllAttacks || topic == ToolboxHelp.PvpMachinistStableIcon ||
                topic == ToolboxHelp.PvpMachinistFollow || topic == ToolboxHelp.PvpMachinistAdvance ||
                topic == ToolboxHelp.PvpMachinistGuardAdvance => PvpMachinistPolicy.Job,
            _ when topic == ToolboxHelp.PvpWhiteMageStableCast || topic == ToolboxHelp.PvpWhiteMageCureArea ||
                   topic == ToolboxHelp.PvpWhiteMageMiracle => PvpWhiteMagePolicy.Job,
            _ when topic == ToolboxHelp.PvpBlackMageArea || topic == ToolboxHelp.PvpBlackMageElements ||
                   topic == ToolboxHelp.PvpBlackMageDrain => PvpBlackMagePolicy.Job,
            _ when topic == ToolboxHelp.PvpSageEukrasia || topic == ToolboxHelp.PvpSageToxikon ||
                   topic == ToolboxHelp.PvpSagePhlegma || topic == ToolboxHelp.PvpSagePneuma ||
                   topic == ToolboxHelp.PvpSageKardia || topic == ToolboxHelp.PvpSageLinkTiming => PvpSagePolicy.Job,
            _ when topic == ToolboxHelp.WrathPvpMonkFix => MonkJob,
            _ when topic == ToolboxHelp.PvpNinjaNinjutsu || topic == ToolboxHelp.PvpNinjaExecution => PvpNinjaPolicy.Job,
            _ when topic == ToolboxHelp.PvpViperLimit || topic == ToolboxHelp.PvpMeleeRetreat => PvpViperPolicy.Job,
            _ => 0,
        };

    internal static bool SpecialJob(uint job) => PvpJobs.Contains(job);

    // Preview selection only. Neither the game job nor any setting is changed.
    internal static void PreviewSearchJob(HelpTopic topic, uint job, uint current)
    {
        if (job == 0 || !PvpRadarRange.Jobs.Contains(job)) return;
        if (topic == ToolboxHelp.JobPreview) pvpPreviewJob = job;
        else if (topic == ToolboxHelp.RadarRangeHelp["射程职业"])
        {
            radarLastJob = current;
            radarEditJob = job;
            radarRangeDraft = null;
            radarRangeError = null;
            radarConfirmReset = false;
        }
        else if (topic == ToolboxHelp.LimitSoundHelp["使用"] || topic == ToolboxHelp.LimitSoundHelp["启用"])
        {
            var editor = topic == ToolboxHelp.LimitSoundHelp["使用"] ? useEditor : chargeEditor;
            editor.Scope = (int)job;
            editor.Volume = null;
            editor.Error = null;
        }
    }

    internal static void DrawPvp(WrathPvpMonkFix? monk, PvpCombatModule? combat)
        => DrawPvpPanel(monk, combat, true);

    internal static void DrawPvpPanel(WrathPvpMonkFix? monk, PvpCombatModule? combat, bool showTabs,
        PvpWorldMap? worldMap = null, Dalamud.Plugin.Services.ITextureProvider? textures = null)
    {
        if (combat == null)
        {
            ImGui.TextWrapped("PvP 选敌与自动循环未加载，请查看卫月日志。");
            ToolboxHelp.Inline(ToolboxHelp.PvpRotation);
            ToolboxUi.Section("武僧");
            DrawPvpMonk(monk?.Preferences, monk?.Status, false);
            return;
        }

        if (pvpPage == PvpPage.Map)
        {
            if (showTabs) DrawPvpPages();
            if (pvpPage == PvpPage.Map) worldMap?.Draw(combat, textures);
            return;
        }
        var current = combat.CurrentJob;
        if (pvpLastJob is { } previous && previous != current) pvpPreviewJob = 0;
        pvpLastJob = current;
        if (worldMap == null)
        {
            DrawPvpSwitch(combat, false);
            var mode = combat.Preferences.Current.PvpWhileSheathed ? "收刀也输出" : "收刀暂停";
            DrawPvpText($"{PvpJobName(current)}  ·  {mode}  ·  {combat.ShortStatus}");
            ImGui.Spacing();
        }
        if (showTabs)
        {
            DrawPvpPages();
            ImGui.Spacing();
        }

        switch (pvpPage)
        {
            case PvpPage.Jobs:
                CombatPair("##rotation-job", (combat, current, monk),
                    static p => DrawPvpRotationSettings(p.combat),
                    static p => DrawPvpJobs(p.combat.Preferences, p.current, p.monk));
                ImGui.Spacing();
                CombatSection("全职业通用");
                DrawPvpAbilities(combat.Preferences);
                CombatNote("职能技按纷争前线或烈羽争锋中实际装备的技能施放，保留已有选择。");
                break;
            case PvpPage.Targets:
                DrawPvpTargets(combat);
                break;
            case PvpPage.Survival:
                DrawPvpSurvival(combat);
                break;
            case PvpPage.Tactics:
                DrawPvpTactics(combat, textures);
                break;
            case PvpPage.Input:
                InputSettingsPage.Draw(combat.Preferences);
                break;
            case PvpPage.Manual:
                ToolboxHelp.DrawManual();
                break;
            case PvpPage.Stats:
                combat.DrawBattleExport();
                ImGui.Spacing();
                if (ToolboxUi.Jump == MemoryHelpTopics.Diagnostics)
                    ImGui.SetNextItemOpen(true, ImGuiCond.Always);
                if (ImGui.CollapsingHeader("内存诊断"))
                    DrawMemoryDiagnostics(combat.Preferences);
                ImGui.Spacing();
                ImGui.TextUnformatted("统计说明 · /ltpvp stats");
                ToolboxHelp.Inline(ToolboxHelp.PvpStats);
                if (combat.ReportPluginHint is { } reportHint)
                    CombatNote($"对局统计和伤害复核可独立使用。游戏拒绝与目标生效回执为可选补充。{reportHint}");
                combat.DrawMatchReport();
                ImGui.TextWrapped("主表合计 DREDGEN 自动循环与一键连招提交的技能。防御重叠另列手动及其他来源。同一次停顿可能被检查多次。");
                ToolboxUi.Section("本次加载 · /ltpvp status");
                DrawPvpText(combat.Status);
                break;
        }
    }

    internal static void DrawPvpQuick(PvpCombatModule combat)
    {
        // The quick window always follows the active job, even while previewing another one.
        var current = combat.CurrentJob;
        var preferences = combat.Preferences;
        DrawPvpSwitch(combat, true);
        DrawPvpControl(combat, true);
        DrawPvpAllSkills(preferences, true);
        ToolboxUi.Section(PvpJobName(current));
        DrawPvpJobOptions(preferences, current, true);
        ToolboxUi.Section("通用");
        DrawPvpFocus(preferences);
        DrawPvpSheathed(preferences);
        DrawPvpGuard(preferences);
        ImGui.Spacing();
        DrawPvpText(combat.ShortStatus);
    }

    private static void DrawPvpControl(PvpCombatModule combat, bool quick)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("循环模式");
        var width = ImGui.GetFontSize() * 8;
        ToolboxHelp.SameLineIfFits(width + ToolboxHelp.InlineWidth);
        if (combat.AutomationHeld) ImGui.TextUnformatted("自动循环");
        else
        {
            ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X - ToolboxHelp.InlineWidth, 1, width));
            if (ImGui.BeginCombo("##PvpControl", PvpControl.Describe(combat.Mode)))
            {
                try
                {
                    foreach (var mode in ControlModes)
                        if (ImGui.Selectable(PvpControl.Describe(mode), mode == combat.Mode))
                            combat.SelectControl(mode);
                }
                finally { ImGui.EndCombo(); }
            }
        }
        ToolboxHelp.Inline(ToolboxHelp.PvpControlHelp);
        if (combat.Mode == PvpControlMode.OneKey)
        {
            if (ImGui.Button("执行一次"))
            {
#if JOURNAL
                combat.JournalPanel("单次连招");
#endif
                combat.RequestCombo();
            }
            ToolboxHelp.Inline(ToolboxHelp.PvpCombo);
            const string copy = "复制连招宏";
            ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(copy).X + 2 * ImGui.GetStyle().FramePadding.X + ToolboxHelp.InlineWidth);
            if (ImGui.Button(copy))
            {
                ImGui.SetClipboardText("/dredgen combo");
                pvpComboCopiedUntil = Environment.TickCount64 + 2500;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Environment.TickCount64 < pvpComboCopiedUntil
                    ? "已复制 /dredgen combo。" : "粘贴到游戏宏正文，拖到热键栏。每按一次最多使用一个技能。");
            if (!quick) DrawPvpText("按一次最多使用一个技能。不可用时不排队、不补发。");
        }
        else
        {
            if (!quick)
            {
                const string usage = "一键连招用法";
                ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize(usage).X + ToolboxHelp.InlineWidth);
                ImGui.TextUnformatted(usage);
                ToolboxHelp.Inline(ToolboxHelp.PvpCombo);
            }
            if (combat.Mode == PvpControlMode.Recommend)
                DrawPvpText(combat.ComboHint);
        }
        var wrathHint = quick ? null : combat.PluginHints.Wrath;
        if (!quick) CombatNote("RSR 启用循环时，DREDGEN 自动让出出招，RSR 关闭后恢复。");
        DrawCombatOption(combat.Preferences, !quick && wrathHint == null && combat.Preferences.Current.PvpPauseWrath
                ? combat.WrathPauseStatus : null, ToolboxHelp.PvpPauseWrath,
            "临时暂停 Wrath 自动循环", static c => c.PvpPauseWrath,
            static (c, value) => c.PvpPauseWrath = value, ref pvpPauseWrathError);
        if (wrathHint != null)
            CombatNote($"DREDGEN 自动循环和一键连招可独立使用。暂停 Wrath 循环和自定义单体键兼容功能需要 WrathCombo。{wrathHint}");
    }

    private static void DrawPvpSwitch(PvpCombatModule combat, bool quick)
    {
        var rotation = combat.AutomationHeld;
        if (ToolboxUi.Toggle(quick ? "自动循环" : "自动循环总开关", ref rotation))
        {
#if JOURNAL
            combat.JournalPanel(rotation ? "启动循环" : "停止循环");
#endif
            if (rotation) combat.StartRotation();
            else combat.RunCommand("stop");
        }
        ToolboxHelp.Inline(ToolboxHelp.PvpRotation);

        var macro = quick ? "复制宏" : "复制启动宏";
        const string window = "战斗小窗";
        var padding = 2 * ImGui.GetStyle().FramePadding.X;
        var macroWidth = ImGui.CalcTextSize(macro).X + padding + ToolboxHelp.InlineWidth;
        var windowWidth = ImGui.CalcTextSize(window).X + padding + ToolboxHelp.InlineWidth;
        var remaining = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X - ImGui.GetItemRectMax().X;
        var wrapMacro = !quick && remaining < macroWidth + windowWidth + 2 * ImGui.GetStyle().ItemSpacing.X;
        if (!wrapMacro)
        {
            ToolboxHelp.SameLineIfFits(macroWidth);
            DrawPvpMacro(macro);
        }
        if (quick) return;

        ToolboxHelp.SameLineIfFits(windowWidth);
        var offset = ImGui.GetContentRegionAvail().X - windowWidth;
        if (offset > 0) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + offset);
        if (ToolboxUi.Tab(window, combat.QuickOpen, windowWidth - ToolboxHelp.InlineWidth)) combat.QuickOpen = !combat.QuickOpen;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("显示或隐藏独立小窗。关闭主界面时小窗保持打开。");
        ToolboxHelp.Inline(ToolboxHelp.QuickPanel);
        if (wrapMacro) DrawPvpMacro(macro);
    }

    private static void DrawPvpMacro(string label)
    {
        if (ImGui.Button(label))
        {
            ImGui.SetClipboardText(PvpTargetPolicy.StartMacro);
            pvpMacroCopiedUntil = Environment.TickCount64 + 2500;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(Environment.TickCount64 < pvpMacroCopiedUntil
                ? "已复制 /dredgen start。"
                : "将 /dredgen start 粘贴到游戏宏，拖到热键栏启动自动循环。重复使用不会停止。");
        ToolboxHelp.Inline(ToolboxHelp.CopyToggle);
    }

    private static void DrawPvpText(string text)
    {
        ImGui.PushTextWrapPos(0f);
        try { ImGui.TextUnformatted(text); }
        finally { ImGui.PopTextWrapPos(); }
    }

    private static void DrawPvpPages()
    {
        var available = ImGui.GetContentRegionAvail().X;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var min = ImGui.CalcTextSize("职业").X + 2 * ImGui.GetStyle().FramePadding.X;
        var columns = available >= PvpPages.Length * (min + spacing) - spacing ? PvpPages.Length :
            available >= 3 * min + 2 * spacing ? 3 : available >= 2 * min + spacing ? 2 : 1;
        var width = MathF.Max(1, MathF.Floor((available - (columns - 1) * spacing) / columns));
        for (var i = 0; i < PvpPages.Length; i++)
        {
            if (i % columns != 0) ImGui.SameLine();
            if (ToolboxUi.Tab(PvpPages[i], pvpPage == (PvpPage)i, width)) ActivePage = (PvpPage)i;
        }
    }

    internal static string PvpJobName(uint job) => job switch
    {
        PvpPaladinPolicy.Job => "骑士", MonkJob => "武僧", PvpSummonerPolicy.Job => "召唤师", PvpMachinistPolicy.Job => "机工士",
        PvpWarriorPolicy.Job => "战士", 22 => "龙骑士", 23 => "吟游诗人", PvpWhiteMagePolicy.Job => "白魔法师", PvpBlackMagePolicy.Job => "黑魔法师",
        28 => "学者", 30 => "忍者", 32 => "暗黑骑士", 33 => "占星术士", 34 => "武士", 35 => "赤魔法师",
        37 => "绝枪战士", 38 => "舞者", 39 => "钐镰客", 40 => "贤者", 41 => "蝰蛇剑士", 42 => "绘灵法师",
        _ => "未识别职业",
    };

    private static void DrawPvpAllSkills(ToolboxPreferences preferences, bool quick)
    {
        DrawCombatOption(preferences, null, ToolboxHelp.PvpAllSkills,
            "全职业自动技能", static c => c.PvpAllSkills,
            static (c, value) => c.PvpAllSkills = value, ref pvpAllSkillsError);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpAutoLimit,
            "自动极限技（全职业 LB）", static c => c.PvpAutoLimit,
            static (c, value) => c.PvpAutoLimit = value, ref pvpAutoLimitError);
        if (!preferences.Current.PvpAutoLimit) CombatNote("极限槽留给手动释放。");
        var cfg = preferences.Current;
        var dash = cfg.PvpAutoDash ? "位移已加入自动循环" : "位移需手动按键";
        if (quick)
        {
            ImGui.TextWrapped($"{dash} · 按键智能位移{(cfg.PvpSmartDash ? "开" : "关")}");
            return;
        }
        CombatNote(cfg.PvpAllSkills
            ? "可自动使用支援技能。极限技还要看总开关和职业设置。连按普通输出键时，自动循环优先。"
            : "使用 DREDGEN 基础连击和生存技能，不需要 WrathCombo 推荐。");
        CombatNote($"{dash}。在「生存 → 移动与休整」调整。");
    }

    private static void DrawPvpRotationSettings(PvpCombatModule combat)
    {
        var preferences = combat.Preferences;
        CombatSection("循环与启动");
        DrawPvpControl(combat, false);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpStartEnabled,
            "登录或重载时开启 PvP 自动循环", static c => c.PvpStartEnabled,
            static (c, value) => c.PvpStartEnabled = value, ref pvpStartError);
        ImGui.Spacing();
        CombatSection("技能范围");
        DrawPvpAllSkills(preferences, false);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpSealRockStableIcon,
            "稳定尘封秘岩单体键图标", static c => c.PvpSealRockStableIcon,
            static (c, value) => c.PvpSealRockStableIcon = value, ref pvpSealRockIconError);
    }

    private static void DrawPvpJobs(ToolboxPreferences preferences, uint current, WrathPvpMonkFix? monk)
    {
        CombatSection("职业专属策略");
        var follow = $"跟随当前职业 · {PvpJobName(current)}";
        ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X - ToolboxHelp.InlineWidth - 1, 1, ImGui.GetFontSize() * 15));
        if (ImGui.BeginCombo("##PvpJob", pvpPreviewJob == 0 ? follow : $"查看 · {PvpJobName(pvpPreviewJob)}"))
        {
            try
            {
                if (ImGui.Selectable(follow, pvpPreviewJob == 0)) pvpPreviewJob = 0;
                foreach (var job in PvpRadarRange.Jobs)
                    if (ImGui.Selectable(PvpJobName(job), pvpPreviewJob == job))
                        pvpPreviewJob = job == current ? 0 : job;
            }
            finally { ImGui.EndCombo(); }
        }
        ToolboxHelp.Inline(ToolboxHelp.JobPreview);
        var shown = pvpPreviewJob == 0 ? current : pvpPreviewJob;
        DrawPvpJobOptions(preferences, shown, false, monk);
    }

    private static void DrawPvpJobOptions(ToolboxPreferences preferences, uint job, bool quick, WrathPvpMonkFix? monk = null)
    {
        switch (job)
        {
            case PvpPaladinPolicy.Job:
                DrawCombatOption(preferences, null, ToolboxHelp.PvpGuardianFocusFirst,
                    "卫护优先焦点队友", static c => c.PvpGuardianFocusFirst,
                    static (c, value) => c.PvpGuardianFocusFirst = value, ref pvpGuardianFocusError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpPaladinLimit,
                    "自动列阵（极限技）", static c => c.PvpPaladinLimit,
                    static (c, value) => c.PvpPaladinLimit = value, ref pvpPaladinLimitError);
                if (!quick && preferences.Current.PvpPaladinLimit)
                    DrawPvpText("正式对局中，进入战斗且极限槽满后，自身血量不超过 40% 或 15 米内至少两名存活队友血量不超过 50% 时尝试列阵。已有列阵或神圣领域的队友不计入。");
                break;
            case PvpWarriorPolicy.Job:
                DrawCombatOption(preferences, null, ToolboxHelp.PvpWarriorLimit,
                    quick ? "自动使用原初的怒号" : "自动使用原初的怒号（极限技）", static c => c.PvpWarriorLimit,
                    static (c, value) => c.PvpWarriorLimit = value, ref pvpWarriorLimitError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpWarriorFrontlinePull,
                    "纷争前线主动献身", static c => c.PvpWarriorFrontlinePull,
                    static (c, value) => c.PvpWarriorFrontlinePull = value, ref pvpWarriorFrontlinePullError);
                if (preferences.Current.PvpWarriorLimit)
                    ImGui.TextWrapped("原初的解放持续 15 秒，期间无法使用防御。");
                if (preferences.Current.PvpWarriorFrontlinePull)
                    ImGui.TextWrapped(quick ? "献身可能主动开战。" :
                        "近战无目标时，可直接拉取 5 米外、15 米内的敌人，可能主动开战。");
                if (!quick)
                {
                    ImGui.TextWrapped(preferences.Current.PvpAutoDash && preferences.Current.PvpDash.Damage
                        ? "自动猛攻和蛮荒崩裂受职业策略限制，突进后可能深入敌群。"
                        : "猛攻和蛮荒崩裂保留手动。");
                    if (!preferences.Current.PvpAllSkills)
                        ImGui.TextWrapped("使用主动献身还需开启「全职业自动技能」。");
                    if (preferences.Current.PvpAutoRole)
                        ImGui.TextWrapped("战场职能技可用铁壁、暴怒或全力挥打。全力挥打会击退敌人，优先对防御目标使用。");
                }
                break;
            case PvpWhiteMagePolicy.Job:
                DrawCombatOption(preferences, null, ToolboxHelp.PvpWhiteMageStableCast,
                    "站稳后读条", static c => c.PvpWhiteMageStableCast,
                    static (c, value) => c.PvpWhiteMageStableCast = value, ref pvpWhiteMageStableCastError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpWhiteMageCureArea,
                    "优化愈疗覆盖", static c => c.PvpWhiteMageCureArea,
                    static (c, value) => c.PvpWhiteMageCureArea = value, ref pvpWhiteMageCureAreaError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpWhiteMageMiracle,
                    "自动使用自然的奇迹", static c => c.PvpWhiteMageMiracle,
                    static (c, value) => c.PvpWhiteMageMiracle = value, ref pvpWhiteMageMiracleError);
                if (!quick && preferences.Current.PvpWhiteMageStableCast)
                    DrawPvpText("救疗和闪灼需要连续站稳 180 毫秒。移动时仍会检查瞬发技能。");
                if (!preferences.Current.PvpAllSkills || !preferences.Current.PvpAutoAbilities)
                    DrawPvpText("自动使用救疗、愈疗和自然的奇迹需要同时开启「全职业自动技能」和「补充职业能力技」。");
                break;
            case PvpSagePolicy.Job:
                DrawCombatOption(preferences, null, ToolboxHelp.PvpSageEukrasia,
                    "均衡与均衡注药Ⅲ", static c => c.PvpSageEukrasia,
                    static (c, value) => c.PvpSageEukrasia = value, ref pvpSageEukrasiaError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpSageToxikon,
                    "箭毒与箭毒Ⅱ", static c => c.PvpSageToxikon,
                    static (c, value) => c.PvpSageToxikon = value, ref pvpSageToxikonError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpSagePhlegma,
                    "发炎Ⅲ与心神风息", static c => c.PvpSagePhlegma,
                    static (c, value) => c.PvpSagePhlegma = value, ref pvpSagePhlegmaError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpSagePneuma,
                    "魂灵风息", static c => c.PvpSagePneuma,
                    static (c, value) => c.PvpSagePneuma = value, ref pvpSagePneumaError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpSageKardia,
                    "心关", static c => c.PvpSageKardia,
                    static (c, value) => c.PvpSageKardia = value, ref pvpSageKardiaError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpSageLinkTiming,
                    "配合注药切换心关", static c => c.PvpSageLinkTiming,
                    static (c, value) => c.PvpSageLinkTiming = value, ref pvpSageLinkTimingError);
                if (!preferences.Current.PvpAutoAbilities)
                    DrawPvpText("「补充职业能力技」已关闭，箭毒和心关暂停。");
                if (!quick) DrawPvpText("优先检查限时变招。注药Ⅲ和魂灵风息需要站稳读条，移动时先找可用瞬发。");
                break;
            case PvpNinjaPolicy.Job:
            case PvpViperPolicy.Job:
                if (job == PvpNinjaPolicy.Job)
                {
                    DrawCombatOption(preferences, null, ToolboxHelp.PvpNinjaNinjutsu,
                        "三印忍术选择", static c => c.PvpNinjaNinjutsu,
                        static (c, value) => c.PvpNinjaNinjutsu = value, ref pvpNinjaNinjutsuError);
                    DrawCombatOption(preferences, null, ToolboxHelp.PvpNinjaExecution,
                        "星遁天诛结算预测", static c => c.PvpNinjaExecution,
                        static (c, value) => c.PvpNinjaExecution = value, ref pvpNinjaExecutionError);
                }
                else
                    DrawCombatOption(preferences, null, ToolboxHelp.PvpViperLimit,
                        "祖灵连段与收尾", static c => c.PvpViperLimit,
                        static (c, value) => c.PvpViperLimit = value, ref pvpViperLimitError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpMeleeRetreat,
                    "减少近身误撤", static c => c.PvpMeleeRetreat,
                    static (c, value) => c.PvpMeleeRetreat = value, ref pvpMeleeRetreatError);
                if (!quick) DrawPvpText("减少近身误撤由忍者和蝰蛇剑士共用。保留低血撤离、紧急自救和手动位移。");
                break;
            case PvpBlackMagePolicy.Job:
                DrawCombatOption(preferences, null, ToolboxHelp.PvpBlackMageArea,
                    "群攻选点", static c => c.PvpBlackMageArea,
                    static (c, value) => c.PvpBlackMageArea = value, ref pvpBlackMageAreaError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpBlackMageElements,
                    "火冰应变", static c => c.PvpBlackMageElements,
                    static (c, value) => c.PvpBlackMageElements = value, ref pvpBlackMageElementsError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpBlackMageDrain,
                    "异言管理", static c => c.PvpBlackMageDrain,
                    static (c, value) => c.PvpBlackMageDrain = value, ref pvpBlackMageDrainError);
                if (!quick && preferences.Current.PvpBlackMageArea)
                    DrawPvpText("同等优先级下，优先攻击周围 5 米内能命中更多敌人的目标。");
                break;
            case PvpSummonerPolicy.Job:
                DrawCombatOption(preferences, null, ToolboxHelp.PvpSummonerLimit,
                    "自动使用极限技", static c => c.PvpSummonerLimit,
                    static (c, value) => c.PvpSummonerLimit = value, ref pvpSummonerLimitError);
                if (!quick && preferences.Current.PvpSummonerLimit)
                    ImGui.TextWrapped("满槽后优先用不死鸟救援多名低血量队员，敌人聚集时可召唤龙神。");
                DrawCombatOption(preferences, null, ToolboxHelp.PvpSummonerComet,
                    "自动施放彗星", static c => c.PvpSummonerComet,
                    static (c, value) => c.PvpSummonerComet = value, ref pvpSummonerCometError);
                if (preferences.Current.PvpSummonerComet)
                    ImGui.TextWrapped(!preferences.Current.PvpAutoRole
                        ? "战场职能技已关闭，彗星不会自动施放。"
                        : quick ? "彗星咏唱 2.5 秒，无法移动或中断。"
                        : "装备彗星、站定且周围安全时，才对聚集的敌人施放。咏唱 2.5 秒，无法移动或中断。");
                break;
            case PvpMachinistPolicy.Job:
                DrawCombatOption(preferences, null, ToolboxHelp.PvpMachinistAllAttacks,
                    "自动使用全部攻击技能", static c => c.PvpMachinistAllAttacks,
                    static (c, value) => c.PvpMachinistAllAttacks = value, ref pvpMachinistError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpMachinistAdvance, "工具链快速推进",
                    static c => c.PvpMachinistAdvance, static (c, value) => c.PvpMachinistAdvance = value,
                    ref pvpMachinistAdvanceError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpMachinistGuardAdvance, "允许毒菌借防御推进",
                    static c => c.PvpMachinistGuardAdvance, static (c, value) => c.PvpMachinistGuardAdvance = value,
                    ref pvpMachinistGuardError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpMachinistFollow, "野火目标跟进",
                    static c => c.PvpMachinistFollow, static (c, value) => c.PvpMachinistFollow = value,
                    ref pvpMachinistFollowError);
                DrawCombatOption(preferences, null, ToolboxHelp.PvpMachinistStableIcon,
                    "稳定单体键图标", static c => c.PvpMachinistStableIcon,
                    static (c, value) => c.PvpMachinistStableIcon = value, ref pvpIconError);
                if (preferences.Current.PvpMachinistAllAttacks)
                    ImGui.TextWrapped(!preferences.Current.PvpAutoLimit ? "魔弹射手留给手动释放。霰弹枪可击退敌人。" :
                        quick ? "可消耗极限槽或击退敌人。" :
                        "魔弹射手会消耗极限槽，霰弹枪可击退敌人。炮塔优先覆盖交战区域和战术水晶。");
                break;
            case MonkJob:
                DrawPvpMonk(quick ? preferences : monk?.Preferences, monk?.Status, quick);
                break;
            default:
                if (quick) DrawPvpAbilities(preferences);
                else ImGui.TextWrapped("当前职业使用通用设置。可在上方查看其他职业的专属选项。");
                break;
        }
    }

    private static void DrawPvpMonk(ToolboxPreferences? preferences, string? status, bool quick)
    {
        DrawCombatOption(preferences, status, ToolboxHelp.WrathPvpMonkFix,
            "修复单体连击键空白", static c => c.WrathPvpMonkFix,
            static (c, value) => c.WrathPvpMonkFix = value, ref pvpSaveError);
        if (!quick)
            ImGui.TextWrapped("仅适配 WrathCombo 1.0.4.29。请先在 Wrath 中开启武僧 PvP 爆发连击和自定义单体键。补丁只修复红莲神髓期间的判断。");
    }

    private static void DrawPvpAbilities(ToolboxPreferences preferences)
    {
        DrawCombatOption(preferences, null, ToolboxHelp.PvpAutoAbilities,
            "补充职业能力技", static c => c.PvpAutoAbilities, static (c, value) => c.PvpAutoAbilities = value,
            ref pvpAbilitiesError);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpAutoRole,
            "使用部分大规模战场职能技", static c => c.PvpAutoRole, static (c, value) => c.PvpAutoRole = value,
            ref pvpRoleError);
    }

    private static void DrawPvpTargets(PvpCombatModule combat) =>
        CombatPair("##target-settings", combat, static c => DrawPvpFocusSettings(c.Preferences), DrawPvpTargetScope);

    private static void DrawPvpFocusSettings(ToolboxPreferences preferences)
    {
        CombatSection("攻击与支援目标");
        DrawCombatOption(preferences, null, ToolboxHelp.PvpTargeting,
            "按键时选有效血量最低的敌人", static c => c.PvpTargeting,
            static (c, value) => c.PvpTargeting = value, ref pvpTargetingError);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpPreferSelected,
            "手动目标优先（敌人和队友）", static c => c.PvpPreferSelected,
            static (c, value) => c.PvpPreferSelected = value, ref pvpPreferSelectedError);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpPrioritizeElixir,
            "优先攻击正在使用军用圣灵药的敌人", static c => c.PvpPrioritizeElixir,
            static (c, value) => c.PvpPrioritizeElixir = value, ref pvpPrioritizeElixirError);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpPursueElixir,
            "全速追击喝药敌人", static c => c.PvpPursueElixir,
            static (c, value) => c.PvpPursueElixir = value, ref pvpPursueElixirError);
        DrawPvpFocus(preferences);
        ImGui.Spacing();
        CombatSection("手动目标与集火");
        CombatNote("攻击选敌按已开启的规则依次考虑手选敌人、圣灵药读条和队友集火。选中队友时仍可优先给他增益、护盾和治疗。");
        CombatNote("全速追击需开启上方的圣灵药优先和自动循环。追击时临时优先打断喝药者，目标栏保持不变。");
    }

    private static void DrawPvpTargetScope(PvpCombatModule combat)
    {
        var preferences = combat.Preferences;
        CombatSection("自动循环范围");
        DrawPvpSheathed(preferences);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpPractice,
            "允许自动循环攻击狼狱木人", static c => c.PvpPractice,
            static (c, value) => c.PvpPractice = value, ref pvpPracticeError);
        ImGui.Spacing();
        CombatSection("BossMod 联动");
        var hints = combat.PluginHints;
        DrawCombatOption(preferences, hints.Boss ?? BossStatus?.Invoke(), ToolboxHelp.BossPvpTarget,
            "PvP 时暂停 BossMod 自动选敌", static c => c.PauseBossTargetInPvp,
            static (c, value) => c.PauseBossTargetInPvp = value, ref pvpBossSaveError);
        DrawCombatOption(preferences, hints.Reborn ?? BlessingStatus?.Invoke(), ToolboxHelp.PvpSnowBlessing,
            ToolboxHelp.PvpSnowBlessing.Title, static c => c.PvpSnowBlessing,
            static (c, value) => c.PvpSnowBlessing = value, ref pvpBlessingSaveError);
        if (hints.Reborn != null)
            CombatNote("识别外部手动队列也需要 BossMod Reborn 7.5.8.39 或 7.5.8.40。自动战斗、骑乘和战术地图可独立使用。");
    }

    private static void DrawPvpFocus(ToolboxPreferences preferences) =>
        DrawCombatOption(preferences, null, ToolboxHelp.PvpFocusFire,
            "跟随队友集火", static c => c.PvpFocusFire,
            static (c, value) => c.PvpFocusFire = value, ref pvpFocusFireError);

    private static void DrawPvpSheathed(ToolboxPreferences preferences)
    {
        DrawCombatOption(preferences, null, ToolboxHelp.PvpWhileSheathed,
            "收刀时也自动循环", static c => c.PvpWhileSheathed,
            static (c, value) => c.PvpWhileSheathed = value, ref pvpSheathedError);
        if (preferences.Current.PvpWhileSheathed)
            ImGui.TextWrapped("收刀靠近敌人也可能开战。可关闭自动循环总开关或输入 /dredgen stop 停止。");
    }

    private static void DrawPvpGuard(ToolboxPreferences preferences) =>
        DrawCombatOption(preferences, null, ToolboxHelp.PvpAutoGuard,
            "自动防御", static c => c.PvpAutoGuard, static (c, value) => c.PvpAutoGuard = value,
            ref pvpGuardError);

    private static void DrawPvpDashOptions(ToolboxPreferences preferences)
    {
        DrawCombatOption(preferences, null, ToolboxHelp.PvpSmartDash,
            "按键智能位移", static c => c.PvpSmartDash, static (c, value) => c.PvpSmartDash = value,
            ref pvpSmartDashError);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpAutoDash,
            "位移加入自动循环", static c => c.PvpAutoDash, static (c, value) => c.PvpAutoDash = value,
            ref pvpAutoDashError);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpHoldObjective,
            "占点时仅允许撤离位移", static c => c.PvpHoldObjective, static (c, value) => c.PvpHoldObjective = value,
            ref pvpHoldObjectiveError);
        if (preferences.Current.PvpSmartDash)
            CombatNote("按键时自动选目标或方向，关闭循环后仍生效。");
        if (preferences.Current.PvpAutoDash)
        {
            var settings = preferences.Current.PvpDash;
            CombatNote(!preferences.Current.PvpAllSkills && settings.Limit
                ? "循环可主动使用位移。位移极限技还需开启「全职业自动技能」。"
                : settings.Damage && settings.Limit
                    ? "循环可主动突进与追击，也可使用位移极限技。突进可能深入敌群。"
                    : "循环仅使用下方「自动位移条件」允许的类别。");
            if (!preferences.Current.PvpAutoAbilities)
                CombatNote("「补充职业能力技」已关闭，自动位移仍按下方条件判断。");
        }
        if (preferences.Current.PvpSmartDash || preferences.Current.PvpAutoDash)
            CombatNote("手选目标不合适时不换人。骑士卫护期间，自动突进的预计落点须在受护队友 10 米内。保护位移仍按队友血量判断。");
    }

    private static void DrawPvpSurvival(PvpCombatModule combat)
    {
        var preferences = combat.Preferences;
        CombatPair("##defense-recovery", preferences, DrawPvpGuardSettings, DrawPvpRecoverySettings);
        ImGui.Spacing();
        DrawPvpFinisherDefense(preferences);
        ImGui.Spacing();
        CombatSection("移动与休整");
        DrawPvpDashOptions(preferences);
        rangeContext = combat;
        try { DrawPvpDashConditions(preferences); }
        finally { rangeContext = null; }
        ImGui.Spacing();
        CombatPair("##mount-sprint", combat, DrawPvpMountSettings, DrawPvpSprintSettings);
    }

    private static void DrawPvpGuardSettings(ToolboxPreferences preferences)
    {
        CombatSection("战斗中 · 净化与防御");
        DrawCombatOption(preferences, null, ToolboxHelp.PvpAutoPurify,
            "自动净化", static c => c.PvpAutoPurify, static (c, value) => c.PvpAutoPurify = value,
            ref pvpPurifyError);
        DrawPvpGuard(preferences);
        if (preferences.Current.PvpAutoGuard)
        {
            DrawHealthThreshold(preferences, ToolboxHelp.PvpGuardThreshold, preferences.Current.PvpGuardThreshold,
                5, 50, static (c, value) => c.PvpGuardThreshold = value, ref pvpGuardEdit, ref pvpGuardError);
            ImGui.Indent();
            DrawCombatOption(preferences, null, ToolboxHelp.PvpBurstGuard,
                "血量骤降时提前防御", static c => c.PvpBurstGuard,
                static (c, value) => c.PvpBurstGuard = value, ref pvpBurstGuardError);
            ImGui.Unindent();
        }
        else
        {
            // Reveal the prerequisite when a search hit points to a hidden child setting.
            ToolboxUi.Reveal(ToolboxHelp.PvpGuardThreshold);
            ToolboxUi.Reveal(ToolboxHelp.PvpBurstGuard);
            CombatNote("开启后可设置防御触发血量和提前防御。");
        }
        CombatNote("净化优先。净化和自愈各需 2000 MP。防御期间暂停出招。");
    }

    private static void DrawPvpFinisherDefense(ToolboxPreferences preferences)
    {
        CombatSection("斩杀自救");
        DrawCombatOption(preferences, null, ToolboxHelp.PvpSpiteDefense, ToolboxHelp.PvpSpiteDefense.Title,
            static c => c.PvpSpiteDefense, static (c, value) => c.PvpSpiteDefense = value, ref pvpSpiteDefenseError);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpNinjaDefense, ToolboxHelp.PvpNinjaDefense.Title,
            static c => c.PvpNinjaDefense, static (c, value) => c.PvpNinjaDefense = value, ref pvpNinjaDefenseError);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpNinjaPreheal, ToolboxHelp.PvpNinjaPreheal.Title,
            static c => c.PvpNinjaPreheal, static (c, value) => c.PvpNinjaPreheal = value, ref pvpNinjaPrehealError);
        var cfg = preferences.Current;
        if (cfg.PvpSpiteDefense || cfg.PvpNinjaDefense || cfg.PvpNinjaPreheal)
            CombatNote("仅自动循环生效。沿用自动防御和自动自愈开关，血量高于常规阈值时也可触发。");
        if (cfg.PvpNinjaPreheal && cfg.PvpAutoRecuperate)
            CombatNote("忍者锁定时会预判风险。无法得知对方极限槽，可能提前消耗 MP。");
    }

    private static void DrawPvpRecoverySettings(ToolboxPreferences preferences)
    {
        CombatSection("自愈与集火保命");
        DrawCombatOption(preferences, null, ToolboxHelp.PvpAutoRecuperate,
            "自动自愈", static c => c.PvpAutoRecuperate, static (c, value) => c.PvpAutoRecuperate = value,
            ref pvpHealError);
        if (preferences.Current.PvpAutoRecuperate)
            DrawHealthThreshold(preferences, ToolboxHelp.PvpHealThreshold, preferences.Current.PvpHealThreshold,
                10, 90, static (c, value) => c.PvpHealThreshold = value, ref pvpHealEdit, ref pvpHealError);
        else
        {
            ToolboxUi.Reveal(ToolboxHelp.PvpHealThreshold);
            CombatNote("开启后可设置自愈触发血量。");
        }
        DrawCombatOption(preferences, null, ToolboxHelp.PvpSmartRecovery,
            "集火保命与自愈省蓝", static c => c.PvpSmartRecovery, static (c, value) => c.PvpSmartRecovery = value,
            ref pvpSmartRecoveryError);
        if (preferences.Current.PvpSmartRecovery)
            CombatNote("全职业自动技能下，低压高血时暂缓小额自愈。被集火时优先检查可用的自救技能。");
    }

    private static void DrawPvpMountSettings(PvpCombatModule combat)
    {
        var preferences = combat.Preferences;
        CombatSection("骑乘与侦敌");
        DrawCombatOption(preferences, null, ToolboxHelp.PvpMountProtection,
            "骑乘保护", static c => c.PvpMountProtection,
            static (c, value) => c.PvpMountProtection = value, ref pvpMountProtectionError);
        if (preferences.Current.PvpMountProtection)
        {
            ImGui.Indent();
            CombatNote("手动和自动骑乘期间暂停自动技能。可主动下坐骑，过渡结束后再等半秒恢复循环。");
            DrawCombatOption(preferences, null, ToolboxHelp.PvpMountDiagnostics,
                "骑乘诊断日志", static c => c.PvpMountDiagnostics,
                static (c, value) => c.PvpMountDiagnostics = value, ref pvpMountDiagnosticsError);
            ImGui.Unindent();
        }
        else ToolboxUi.Reveal(ToolboxHelp.PvpMountDiagnostics);
        DrawCombatOption(preferences, null, ToolboxHelp.PvpSealRockMount,
            "可骑乘地图自动上坐骑", static c => c.PvpSealRockMount,
            static (c, value) => c.PvpSealRockMount = value, ref pvpMountError);
        if (!preferences.Current.PvpSealRockMount)
        {
            ToolboxUi.Reveal(ToolboxHelp.MountCurrent);
            ToolboxUi.Reveal(ToolboxHelp.MountRandom);
        }
        if (preferences.Current.PvpSealRockMount)
        {
            ImGui.Indent();
            var distances = preferences.Current.PvpDistances;
            CombatNote($"静止和移动时均检查。{combat.DistanceFor(distances.MountMode, distances.Mount):0.#} 米内有存活敌方玩家或可攻击的中立资源时不自动上坐骑。距离可在「战术与地图 → 距离设置」修改。");
            ImGui.TextWrapped($"首选坐骑 · {combat.PreferredMountName}");
            var ridden = combat.RiddenMount;
            ImGui.BeginDisabled(ridden == 0);
            var useCurrent = ImGui.SmallButton("使用当前骑乘的坐骑");
            ImGui.EndDisabled();
            ToolboxHelp.Inline(ToolboxHelp.MountCurrent);
            ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize("改用随机坐骑").X + 2 * ImGui.GetStyle().FramePadding.X + ToolboxHelp.InlineWidth);
            var random = ImGui.SmallButton("改用随机坐骑");
            ToolboxHelp.Inline(ToolboxHelp.MountRandom);
            if (random || useCurrent && ridden != 0)
            {
                try
                {
                    preferences.Update(next => next.PvpSealRockMountId = random ? 0u : ridden);
                    pvpMountChoiceError = null;
                }
                catch (Exception error) { pvpMountChoiceError = $"未能保存首选坐骑。{DiagnosticPrivacy.Error(error)}"; }
            }
            if (pvpMountChoiceError != null) ImGui.TextWrapped(pvpMountChoiceError);
            ImGui.Unindent();
        }
    }

    private static void DrawPvpSprintSettings(PvpCombatModule combat)
    {
        var preferences = combat.Preferences;
        CombatSection("冲刺与军用圣灵药");
        DrawCombatOption(preferences, null, ToolboxHelp.PvpAutoSprint,
            "移动时自动补充冲刺", static c => c.PvpAutoSprint, static (c, value) => c.PvpAutoSprint = value,
            ref pvpSprintError);
        if (preferences.Current.PvpAutoSprint)
        {
            ImGui.Indent();
            CombatNote("仅在正式对局开启自动循环时生效。攻击、治疗和防御优先，移动中没有合适技能时可补冲刺。");
            DrawCombatOption(preferences, null, ToolboxHelp.PvpRetreatSprint,
                "远离敌人时补冲刺", static c => c.PvpRetreatSprint,
                static (c, value) => c.PvpRetreatSprint = value, ref pvpRetreatSprintError);
            DrawCombatOption(preferences, null, ToolboxHelp.PvpSprintDiagnostics,
                "冲刺诊断日志", static c => c.PvpSprintDiagnostics,
                static (c, value) => c.PvpSprintDiagnostics = value, ref pvpSprintDiagnosticsError);
            ImGui.Unindent();
        }
        else
        {
            ToolboxUi.Reveal(ToolboxHelp.PvpRetreatSprint);
            ToolboxUi.Reveal(ToolboxHelp.PvpSprintDiagnostics);
        }
        DrawCombatOption(preferences, null, ToolboxHelp.PvpAutoElixir,
            "自动使用军用圣灵药", static c => c.PvpAutoElixir,
            static (c, value) => c.PvpAutoElixir = value, ref pvpElixirError);
        CombatNote("冲刺和军用圣灵药在脱战后也能使用。缺少 HP 或 MP 时，站定且周围 25 米无敌人满 1 秒后才尝试用药。");
        if (preferences.Current.PvpAutoElixir && combat.RestStatus is { Length: > 0 } reason)
            CombatNote("圣灵药 · " + reason);
    }

}
