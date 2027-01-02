using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static readonly string[] DashTabs = ["突进", "保护", "撤离", "落点", "间隔"];
    private static int pvpDashTab;
    private static (string? Label, int Value, int Frame) pvpDashDraft;
    private static string? pvpDashEditError;

    private static bool SelectDashTab(HelpTopic topic)
    {
        var tab = ToolboxHelp.DashTabFor(topic);
        if (tab < 0) return topic == ToolboxHelp.DashResetHelp;
        pvpDashTab = tab;
        return true;
    }

    private static void DrawPvpDashConditions(ToolboxPreferences prefs)
    {
        var topic = ToolboxHelp.PvpDashConditions;
        if (ToolboxUi.Jump is { } target && (target == topic || SelectDashTab(target)))
            ImGui.SetNextItemOpen(true, ImGuiCond.Always);
        var open = ImGui.TreeNode(topic.Title);
        try
        {
            ToolboxHelp.Inline(topic);
            if (!open) return;
            CombatNote(prefs.Current.PvpAutoDash
                ? "仅影响自动位移。拖动滑条、按住 Ctrl 点击或在右侧输入数值，松开或确认后保存。"
                : "可提前拖动滑条、按住 Ctrl 点击或在右侧输入数值，不会开启自动位移。");
            ImGui.Spacing();
            var space = ImGui.GetStyle().ItemSpacing.X;
            var area = ImGui.GetContentRegionAvail().X;
            var helpWidth = ToolboxHelp.InlineWidth;
            var min = ImGui.CalcTextSize(DashTabs[0]).X + 2 * ImGui.GetStyle().FramePadding.X + helpWidth;
            var columns = Math.Clamp((int)((area + space) / (min + space)), 1, DashTabs.Length);
            if (columns == 4) columns = 3;
            var width = MathF.Max(1, MathF.Floor((area + space) / columns - space - helpWidth));
            for (var i = 0; i < DashTabs.Length; i++)
            {
                if (i % columns != 0) ImGui.SameLine();
                ImGui.PushID(i);
                try
                {
                    if (ToolboxUi.Tab(DashTabs[i], pvpDashTab == i, width)) pvpDashTab = i;
                    ToolboxHelp.Inline(ToolboxHelp.DashHelp(i, DashTabs[i]));
                }
                finally { ImGui.PopID(); }
            }
            ImGui.Spacing();
            DrawDashCategory(prefs, pvpDashTab);
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.BeginGroup();
            try
            {
                if (ImGui.Button("恢复全部位移条件"))
                {
                    pvpDashDraft = default;
                    if (prefs.Current.PvpDash != PvpDashSettings.Default)
                        SaveDash(prefs, PvpDashSettings.Default, static (_, defaults) => defaults);
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("恢复这五页的默认值，保留自动循环和两个位移总开关。");
                ToolboxHelp.Inline(ToolboxHelp.DashResetHelp);
            }
            finally { ImGui.EndGroup(); }
            if (pvpDashEditError != null) ImGui.TextWrapped(pvpDashEditError);
        }
        finally { if (open) ImGui.TreePop(); }
    }

    private static void SaveDash<T>(ToolboxPreferences prefs, T value, Func<PvpDashSettings, T, PvpDashSettings> change)
    {
        try
        {
            prefs.Update(next => next.PvpDash = change(next.PvpDash, value));
            pvpDashEditError = null;
        }
        catch (Exception ex)
        {
            pvpDashEditError = $"自动位移条件保存失败，仍沿用原设置。{DiagnosticPrivacy.Error(ex)}";
        }
    }

    private static void DashSlider(ToolboxPreferences prefs, int tab, string label, int saved, int min, int max, string format,
        Func<PvpDashSettings, int, PvpDashSettings> change, PvpRangeMode mode = PvpRangeMode.Custom,
        Func<PvpDashSettings, PvpRangeMode, PvpDashSettings>? changeMode = null)
    {
        var frame = ImGui.GetFrameCount();
        var value = pvpDashDraft.Label == label && frame - pvpDashDraft.Frame is 0 or 1 ? pvpDashDraft.Value : saved;
        var unit = ImGui.GetFontSize();
        var start = ImGui.GetCursorPosX();
        var column = MathF.Max(11.75f * unit, ImGui.CalcTextSize(label).X + ToolboxHelp.InlineWidth + ImGui.GetStyle().ItemSpacing.X);
        var room = ImGui.GetContentRegionAvail().X;
        var inline = room >= column + 10 * unit;
        if (inline) ImGui.AlignTextToFramePadding();
        ImGui.TextWrapped(label);
        ToolboxHelp.Inline(ToolboxHelp.DashHelp(tab, label));
        if (inline) ImGui.SameLine(start + column);
        if (changeMode != null)
        {
            if (RangeChoice(label, mode, out var selected))
            {
                SaveDash(prefs, selected, changeMode);
                pvpDashDraft = default;
                return;
            }
            var next = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + ImGui.GetStyle().ItemSpacing.X;
            if (next + 10 * unit <= start + room) ImGui.SameLine();
            else if (inline) ImGui.SetCursorPosX(start + column);
            if (mode != PvpRangeMode.Custom)
            {
                CombatNote($"保留自定义 {saved} 米");
                return;
            }
        }
        var width = MathF.Max(1, MathF.Min(ImGui.GetContentRegionAvail().X, 18 * unit));
        var commit = PvpNumber.Int("##" + label, ref value, min, max, format, width, out var active);
        if (active) pvpDashDraft = (label, value, frame);
        if (commit && value != saved)
            SaveDash(prefs, Math.Clamp(value, min, max), change);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"范围 {min}～{max}。可在右侧输入框直接填写。");
    }

    private static void DrawDashCategory(ToolboxPreferences prefs, int tab)
    {
        var settings = prefs.Current.PvpDash;
        void Toggle(string label, bool current, Func<PvpDashSettings, bool, PvpDashSettings> change)
        {
            if (ToolboxUi.Toggle(label, ref current)) SaveDash(prefs, current, change);
            ToolboxHelp.Inline(ToolboxHelp.DashHelp(tab, label));
        }
        void Hp(string label, int current, Func<PvpDashSettings, int, PvpDashSettings> change) =>
            DashSlider(prefs, tab, label, current, 1, 100, "%d%%", change);

        switch (tab)
        {
            case 0:
                Toggle("突进与追击", settings.Damage, static (s, v) => s with { Damage = v });
                Toggle("位移极限技与忍者续招", settings.Limit, static (s, v) => s with { Limit = v });
                CombatNote("已有合适的攻击机会时，不会再用轻身步法、前冲步、缩地等接近敌人。位移极限技按职业策略判断。");
                ImGui.Spacing();
                CombatSection("距离与血量");
                DashSlider(prefs, tab, "贴身距离", settings.NearRange, 1, 15, "%d 米",
                    static (s, v) => s with { NearRange = v }, settings.NearMode, static (s, v) => s with { NearMode = v });
                if (settings.NearMode != PvpRangeMode.Custom)
                    CombatNote("贴身范围较大时，需要拉开距离才能使用的突进可能不会触发。技能实际射程不变。");
                Hp("突进 · 自身 ≥", settings.AdvanceHp, static (s, v) => s with { AdvanceHp = v });
                Hp("追击 · 敌方 ≤", settings.ChaseHp, static (s, v) => s with { ChaseHp = v });
                ImGui.Spacing();
                CombatSection("低血量限制");
                Hp("危险血量 · 自身 ≤", settings.DangerHp, static (s, v) => s with { DangerHp = v });
                Hp("危险时 · 敌方 ≤", settings.FinishHp, static (s, v) => s with { FinishHp = v });
                CombatNote("自身进入危险血量时，只向血量不超过上限的敌人突进。一般突进还需满足自身血量或追击条件。");
                ImGui.Spacing();
                CombatSection("战士猛攻");
                Hp("猛攻 · 自身 ≥", settings.OnslaughtHp, static (s, v) => s with { OnslaughtHp = v });
                Hp("贴身猛攻 · 自身 ≥", settings.OnslaughtNearHp, static (s, v) => s with { OnslaughtNearHp = v });
                CombatNote("贴身猛攻须同时满足两条猛攻条件。");
                break;
            case 1:
                Toggle("保护队友", settings.Protect, static (s, v) => s with { Protect = v });
                CombatNote("卫护、轻身步法救人时需同时满足两项血量条件。用于撤离时由「撤离 → 移向队友」单独控制。");
                ImGui.Spacing();
                Hp("保护时 · 自身 ≥", settings.ProtectSelfHp, static (s, v) => s with { ProtectSelfHp = v });
                Hp("保护时 · 队友 ≤", settings.ProtectAllyHp, static (s, v) => s with { ProtectAllyHp = v });
                break;
            case 2:
                CombatSection("允许的撤离方式");
                Toggle("移向队友", settings.Ally, static (s, v) => s with { Ally = v });
                CombatNote("开启后，卫护和轻身步法优先撤离。没有更安全的队友就不跳。卫护会避开已知被敌人锁定的队友，仍有替人承伤的风险。");
                Toggle("向前位移", settings.Forward, static (s, v) => s with { Forward = v });
                Toggle("向后位移", settings.Backward, static (s, v) => s with { Backward = v });
                CombatNote("回避跳跃可撤离，也可在全速追击喝药者时转身接近。后跃射击和移转还需有可攻击的敌人，且后方落点更安全。");
                Toggle("地面指定", settings.Ground, static (s, v) => s with { Ground = v });
                Toggle("返回原位", settings.Return, static (s, v) => s with { Return = v });
                ImGui.Spacing();
                CombatSection("满足任一条件时尝试撤离");
                Toggle("自身血量较低", settings.EscapeLow, static (s, v) => s with { EscapeLow = v });
                Hp("撤离时 · 自身 ≤", settings.EscapeHp, static (s, v) => s with { EscapeHp = v });
                Hp("移转 · 自身 ≤", settings.RetreatHp, static (s, v) => s with { RetreatHp = v });
                CombatNote("移转使用单独的低血量门槛。集火或撤退提示可独立触发撤离。");
                Toggle("遭到集火", settings.EscapeFocus, static (s, v) => s with { EscapeFocus = v });
                Toggle("触发撤退提示", settings.EscapeRetreat, static (s, v) => s with { EscapeRetreat = v });
                Toggle("止步或加重时使用回避跳跃", settings.EscapeControl, static (s, v) => s with { EscapeControl = v });
                break;
            case 3:
                CombatSection("敌人距离");
                DashSlider(prefs, tab, "敌人扫描半径", settings.ThreatRange, 1, 60, "%d 米",
                    static (s, v) => s with { ThreatRange = v }, settings.ThreatMode, static (s, v) => s with { ThreatMode = v });
                DashSlider(prefs, tab, "撤离时 · 最近敌人 ≤", settings.EscapeRange, 1, 30, "%d 米",
                    static (s, v) => s with { EscapeRange = v }, settings.EscapeMode, static (s, v) => s with { EscapeMode = v });
                CombatNote(settings.ThreatMode == PvpRangeMode.Custom && settings.EscapeMode == PvpRangeMode.Custom
                    ? $"保护需扫描到敌人。撤离还要求最近敌人在 {Math.Min(settings.ThreatRange, settings.EscapeRange)} 米内。"
                    : "保护需扫描到敌人。撤离时，最近敌人须同时在扫描半径和撤离范围内。");
                ImGui.Spacing();
                CombatSection("方向与安全距离");
                DashSlider(prefs, tab, "队友方向扇形角度", settings.SectorDegrees, 30, 180, "%d°", static (s, v) => s with { SectorDegrees = v });
                DashSlider(prefs, tab, "最近敌人距离增量 >", settings.SafetyGain, 0, 10, "%d 米",
                    static (s, v) => s with { SafetyGain = v }, settings.SafetyGainMode, static (s, v) => s with { SafetyGainMode = v });
                DashSlider(prefs, tab, "返回时限", settings.ReturnSeconds, 1, 10, "%d 秒", static (s, v) => s with { ReturnSeconds = v });
                CombatNote("撤离后与最近敌人的距离增量须超过所设数值，且与敌群的距离总和增加。若设定的增量达到或超过位移距离，会阻止自动撤离。");
                break;
            case 4:
                CombatNote("按上一次自动位移的类别决定下次位移前的等待时间。1000 毫秒等于 1 秒，仍检查冷却和动作锁。");
                ImGui.Spacing();
                DashSlider(prefs, tab, "突进间隔", settings.DamageIntervalMs, 250, 10000, "%d 毫秒", static (s, v) => s with { DamageIntervalMs = v });
                DashSlider(prefs, tab, "保护与撤离间隔", settings.DefenseIntervalMs, 250, 10000, "%d 毫秒", static (s, v) => s with { DefenseIntervalMs = v });
                break;
        }
    }
}
