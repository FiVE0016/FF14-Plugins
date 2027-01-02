using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static (uint Id, int Frame, int Value) distanceDraft;
    private static string? distanceError, resourceError;

    private static void DrawResourceOption(ToolboxPreferences prefs) =>
        DrawCombatOption(prefs, null, ToolboxHelp.PvpNeutralResources, ToolboxHelp.PvpNeutralResources.Title,
            static c => c.PvpNeutralResources, static (c, v) => c.PvpNeutralResources = v, ref resourceError);

    private static readonly string[] rangeNames = ["自定义范围", "随职业射程", "随小地图缩放"];
    private static PvpCombatModule? rangeContext;

    private static bool RangeChoice(string label, PvpRangeMode current, out PvpRangeMode selected)
    {
        selected = current = PvpRangeSource.Validate(current);
        var title = rangeNames[(int)current];
        if (current != PvpRangeMode.Custom && rangeContext is { } combat)
            title += $" · {combat.DistanceFor(current, 0):0.#} 米";
        var width = Math.Max(9 * ImGui.GetFontSize(), ImGui.CalcTextSize(title).X +
            ImGui.GetFrameHeight() + 2 * ImGui.GetStyle().FramePadding.X);
        ImGui.SetNextItemWidth(Math.Max(1, Math.Min(width, ImGui.GetContentRegionAvail().X)));
        if (ImGui.BeginCombo("##source" + label, title))
        {
            try
            {
                for (var i = 0; i < rangeNames.Length; ++i)
                    if (ImGui.Selectable(rangeNames[i], i == (int)current)) selected = (PvpRangeMode)i;
            }
            finally { ImGui.EndCombo(); }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{label} · {title}。跟随时保留自定义数值。");
        return selected != current;
    }

    private static void DrawDistances(PvpCombatModule combat)
    {
        rangeContext = combat;
        try { DrawDistanceRows(combat); }
        finally { rangeContext = null; }
    }

    private static void DrawDistanceRows(PvpCombatModule combat)
    {
        var prefs = combat.Preferences;
        var unit = ImGui.GetFontSize();
        var measured = combat.MeasuredMinimapRange;
        var lens = measured > 0 ? $"{measured:0.#} 米" : $"{prefs.Current.PvpMap.MinimapRange} 米（备用）";
        var saved = prefs.Current.PvpDistances;
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(ToolboxUi.Accent, "距离设置");
        ToolboxHelp.Inline(ToolboxHelp.PvpDistances);
        ImGui.TextWrapped($"职业射程 {combat.DistanceFor(PvpRangeMode.Job, 0):0.#} 米　·　小地图半径 {lens}");
        CombatNote("自定义范围 1～1000 米，或随职业射程、小地图缩放。仅统计已加载的角色和资源，包含边界。");
        if (saved.NeedsMinimap)
            ImGui.TextWrapped("缩小地图会扩大检查范围，放大地图会缩小检查范围。切回原版地图仍跟随缩放。");
        ImGui.Spacing();
        CombatSection("中立资源");
        DrawResourceOption(prefs);
        Slider("附近敌人", saved.Resource, saved.ResourceMode, static (s, v) => s with { ResourceMode = v },
            static (s, v) => s with { Resource = v });
        CombatNote("范围内有存活敌人时只用普攻和基础连段打资源。没有敌人时使用常规完整输出，保留极限技和主动突进。");
        ImGui.Spacing();
        CombatSection("骑乘与战术扫描");
        Slider("自动坐骑", saved.Mount, saved.MountMode, static (s, v) => s with { MountMode = v },
            static (s, v) => s with { Mount = v });
        CombatNote("范围内有存活敌方玩家或可攻击的资源时不自动上坐骑。关闭自动攻击资源后仍会检查。");
        Slider("战术扫描", saved.Tactical, saved.TacticalMode, static (s, v) => s with { TacticalMode = v },
            static (s, v) => s with { Tactical = v });
        CombatNote("记录敌方技能、集火和受击。调小会减少判断危险所用的信息。");
        ImGui.Spacing();
        CombatSection("手动保护与雷达");
        Slider("手动防御保护", saved.Guard, saved.GuardMode, static (s, v) => s with { GuardMode = v },
            static (s, v) => s with { Guard = v });
        CombatNote("关闭自动循环时，按三维距离观察敌方防御，供手动按键保护使用。");
        Slider("独立雷达", saved.Radar, saved.RadarMode, static (s, v) => s with { RadarMode = v },
            static (s, v) => s with { Radar = v });
        CombatNote("只调整近身地图和经典雷达的外圈。接管的小地图跟随原版缩放，提示音跟随职业射程。");
        if (ImGui.Button("恢复这五项距离默认值"))
        {
            distanceDraft = default;
            Save(static _ => new());
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("五项均恢复为自定义 100 米。保留所有开关、职业射程和地图设置。");
        ToolboxHelp.Inline(ToolboxHelp.DistanceResetHelp);
        if (distanceError != null) ImGui.TextWrapped(distanceError);

        void Save(Func<PvpDistanceSettings, PvpDistanceSettings> change)
        {
            try
            {
                prefs.Update(c => c.PvpDistances = change(c.PvpDistances));
                distanceError = null;
            }
            catch (Exception ex)
            {
                distanceError = $"距离保存失败，仍沿用原设置。{DiagnosticPrivacy.Error(ex)}";
            }
        }

        void Slider(string name, int current, PvpRangeMode mode,
            Func<PvpDistanceSettings, PvpRangeMode, PvpDistanceSettings> updateMode,
            Func<PvpDistanceSettings, int, PvpDistanceSettings> change)
        {
            var x = ImGui.GetCursorPosX();
            var column = MathF.Max(7 * unit, ImGui.CalcTextSize(name).X + ToolboxHelp.InlineWidth + ImGui.GetStyle().ItemSpacing.X);
            var inline = ImGui.GetContentRegionAvail().X >= column + 14 * unit;
            if (inline) ImGui.AlignTextToFramePadding();
            ImGui.TextWrapped(name);
            ToolboxHelp.Inline(ToolboxHelp.DistanceRowHelp[name]);
            if (inline) ImGui.SameLine(x + column);
            if (RangeChoice(name, mode, out var selected))
            {
                distanceDraft = default;
                Save(s => updateMode(s, selected));
                return;
            }
            ToolboxHelp.SameLineIfFits(11 * unit);
            if (mode != PvpRangeMode.Custom)
            {
                ImGui.TextDisabled($"保留自定义 {current} 米");
                return;
            }
            var width = Math.Clamp(ImGui.GetContentRegionAvail().X, 1, 20 * unit);
            var key = "##radius" + name;
            var id = ImGui.GetID(key);
            var frame = ImGui.GetFrameCount();
            var value = distanceDraft.Id == id && frame - distanceDraft.Frame is 0 or 1 ? distanceDraft.Value : current;
            var commit = PvpNumber.Int(key, ref value, PvpDistanceSettings.Min, PvpDistanceSettings.Max, "%d 米", width, out var active);
            if (active) distanceDraft = (id, frame, value);
            if (commit && value != current) Save(s => change(s, value));
        }
    }
}
