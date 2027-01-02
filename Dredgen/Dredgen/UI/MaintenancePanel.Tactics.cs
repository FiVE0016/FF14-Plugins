using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;
using Dalamud.Plugin.Services;
using System.Numerics;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static readonly string?[] tacticalErrors = new string?[ToolboxHelp.TacticalTopics.Length];

    private static void DrawPvpGuardFilters(ToolboxPreferences p)
    {
        DrawCombatOption(p, null, ToolboxHelp.PvpAvoidGuarded, ToolboxHelp.PvpAvoidGuarded.Title,
            static c => c.PvpAvoidGuarded, static (c, v) => c.PvpAvoidGuarded = v, ref tacticalErrors[1]);
        DrawCombatOption(p, null, ToolboxHelp.PvpManualGuard, ToolboxHelp.PvpManualGuard.Title,
            static c => c.PvpManualGuard, static (c, v) => c.PvpManualGuard = v, ref tacticalErrors[2]);
        DrawCombatOption(p, null, ToolboxHelp.PvpBurstAfterGuard, ToolboxHelp.PvpBurstAfterGuard.Title,
            static c => c.PvpBurstAfterGuard, static (c, v) => c.PvpBurstAfterGuard = v, ref tacticalErrors[3]);
    }

    private static int tacticalTab;
    private static readonly string[] TacticalTabs = ["战术地图", "射程设置", "提示音", "战术增强", "地图接管", "距离设置"];
    private static void SelectTacticalTab(HelpTopic topic)
    {
        openLimitHelp = ToolboxHelp.LimitSoundHelp.ContainsValue(topic);
        if (TacticalIndex(topic) is { } index) tacticalTab = index;
    }

    internal static string? TacticalPath(HelpTopic topic) =>
        TacticalIndex(topic) is { } index ? TacticalTabs[index] : null;

    private static int? TacticalIndex(HelpTopic topic)
    {
        if (ToolboxHelp.LimitSoundHelp.ContainsValue(topic)) return 2;
        if (ToolboxHelp.DistanceDetails.Contains(topic)) return 5;
        if (topic == ToolboxHelp.MapHotbarHelp || ToolboxHelp.MapSettingsDetails.Contains(topic)) return 4;
        if (ToolboxHelp.MapPreviewDetails.Contains(topic)) return 0;
        if (ToolboxHelp.RadarDetails.Contains(topic))
            return ToolboxHelp.RadarRangeHelp.ContainsValue(topic) ? 1 :
                ToolboxHelp.RadarToneHelp.ContainsValue(topic) ? 2 :
                topic == ToolboxHelp.RadarNearby ? 3 : 0;
        if (!ToolboxHelp.TacticalTopics.Contains(topic)) return null;
        return topic == ToolboxHelp.PvpDistances || topic == ToolboxHelp.PvpNeutralResources ? 5 :
            topic == ToolboxHelp.PvpMapControls ? 4 :
            topic == ToolboxHelp.PvpRadarRange ? 1 : topic == ToolboxHelp.PvpRadarSound ? 2 :
            topic == ToolboxHelp.PvpRadar || topic == ToolboxHelp.PvpRadarLayout ||
            topic == ToolboxHelp.PvpRadarColors || topic == ToolboxHelp.PvpTacticalHud ? 0 : 3;
    }

    private static void DrawPvpTactics(PvpCombatModule combat, ITextureProvider? textures)
    {
        var unit = ImGui.GetFontSize();
        var width = ImGui.GetContentRegionAvail().X;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var min = MathF.Max(6.35f * unit, ImGui.CalcTextSize("地图接管").X + 2 * ImGui.GetStyle().FramePadding.X);
        var fit = (int)((width + spacing) / (min + spacing));
        var columns = fit >= 6 ? 6 : fit >= 3 ? 3 : fit >= 2 ? 2 : 1;
        var tabWidth = MathF.Max(1, MathF.Floor((width + spacing) / columns - spacing));
        var draw = ImGui.GetWindowDrawList();
        // Preserve the stable destination IDs used by commands, help and search.
        ReadOnlySpan<int> order = [0, 4, 1, 5, 3, 2];
        for (var pos = 0; pos < order.Length; ++pos)
        {
            var i = order[pos];
            if (pos % columns != 0) ImGui.SameLine();
            var selected = tacticalTab == i;
            var colors = ImGui.GetStyle().Colors;
            var ink = colors[(int)ImGuiCol.Text];
            ImGui.PushStyleColor(ImGuiCol.Button, UiPaint.Color(selected ? UiPart.Selected : UiPart.Button,
                selected ? ToolboxUi.Accent with { W = .19f } : ink with { W = .035f }));
            ImGui.PushStyleColor(ImGuiCol.Text, selected ? ink : UiPaint.Color(UiPart.Muted,
                Vector4.Lerp(ink, colors[(int)ImGuiCol.TextDisabled], .35f)));
            try
            {
                if (ImGui.Button(TacticalTabs[i], new Vector2(tabWidth, 2 * unit)))
                {
                    tacticalTab = i;
                    ImGui.SetScrollY(0);
                }
            }
            finally { ImGui.PopStyleColor(2); }
            if (selected)
            {
                var a = ImGui.GetItemRectMin();
                var b = ImGui.GetItemRectMax();
                draw.AddLine(new(a.X + unit * .4f, b.Y), new(b.X - unit * .4f, b.Y), ImGui.GetColorU32(ToolboxUi.Accent), 2.5f);
            }
        }
        ImGui.Spacing();
        if (tacticalTab == 5)
        {
            DrawDistances(combat);
            return;
        }
        if (tacticalTab == 4)
        {
            DrawMapSettings(combat.Preferences);
            return;
        }
        if (tacticalTab == 3)
        {
            DrawTacticalRules(combat);
            return;
        }
        if (tacticalTab != 0)
        {
            DrawRadarOptions(combat);
            return;
        }
        var twoColumns = width >= 43 * unit && ImGui.GetContentRegionAvail().Y >= 17 * unit;
        if (twoColumns)
        {
            var visible = ImGui.BeginChild("##tactical-preview", new Vector2((width - spacing) * .435f, 0), true);
            try { if (visible) DrawMapPreview(combat, textures); }
            finally { ImGui.EndChild(); }
            ImGui.SameLine();
        }
        else
        {
            if (ToolboxUi.Jump is { } topic && ToolboxHelp.MapPreviewDetails.Contains(topic))
                ImGui.SetNextItemOpen(true, ImGuiCond.Always);
            if (ImGui.CollapsingHeader("地图预览")) DrawMapPreview(combat, textures);
        }
        var settings = !twoColumns || ImGui.BeginChild("##tactical-display", Vector2.Zero, true);
        try
        {
            if (settings)
            {
                CombatSection("显示设置");
                var p = combat.Preferences;
                DrawCombatOption(p, null, ToolboxHelp.PvpRadar, "战术地图浮层", static c => c.PvpRadar,
                    static (c, v) => c.PvpRadar = v, ref tacticalErrors[11]);
                DrawCombatOption(p, null, ToolboxHelp.PvpTacticalHud, ToolboxHelp.PvpTacticalHud.Title,
                    static c => c.PvpTacticalHud, static (c, v) => c.PvpTacticalHud = v, ref tacticalErrors[12]);
                DrawRadarOptions(combat);
            }
        }
        finally { if (twoColumns) ImGui.EndChild(); }
    }

    private static void DrawTacticalRules(PvpCombatModule combat)
    {
        var p = combat.Preferences;
        CombatNote(combat.TacticalStatus);
        if (!p.Current.PvpAllSkills)
            ImGui.TextWrapped("要使用全职业斩杀和爆发排序，请先在「职业」开启「全职业自动技能」。");
        if (p.Current.PvpPredictGuard && !p.Current.PvpAutoGuard)
            ImGui.TextWrapped("自动防御已关闭，仅显示危险提示。");
        if (p.Current.PvpSmartFocus && !p.Current.PvpFocusFire)
            ImGui.TextWrapped("在「选敌」开启「跟随队友集火」后才会跟进集火。");
        ImGui.Spacing();
        CombatPair("##tactical-rules", p, DrawTacticalSurvival, DrawTacticalTeam);
    }

    private static void DrawTacticalSurvival(ToolboxPreferences p)
    {
        CombatSection("斩杀与生存");
        DrawCombatOption(p, null, ToolboxHelp.PvpExecute, ToolboxHelp.PvpExecute.Title,
            static c => c.PvpExecute, static (c, v) => c.PvpExecute = v, ref tacticalErrors[0]);
        DrawCombatOption(p, null, ToolboxHelp.PvpImpactPrediction, ToolboxHelp.PvpImpactPrediction.Title,
            static c => c.PvpImpactPrediction, static (c, v) => c.PvpImpactPrediction = v, ref tacticalErrors[13]);
        DrawCombatOption(p, null, ToolboxHelp.PvpSmartFinisher, ToolboxHelp.PvpSmartFinisher.Title,
            static c => c.PvpSmartFinisher, static (c, v) => c.PvpSmartFinisher = v, ref tacticalErrors[32]);
        DrawCombatOption(p, null, ToolboxHelp.PvpChitenProtection, ToolboxHelp.PvpChitenProtection.Title,
            static c => c.PvpChitenProtection, static (c, v) => c.PvpChitenProtection = v, ref tacticalErrors[33]);
        DrawCombatOption(p, null, ToolboxHelp.PvpFocusDefense, ToolboxHelp.PvpFocusDefense.Title,
            static c => c.PvpFocusDefense, static (c, v) => c.PvpFocusDefense = v, ref tacticalErrors[34]);
        DrawCombatOption(p, null, ToolboxHelp.PvpRecoveryBudget, ToolboxHelp.PvpRecoveryBudget.Title,
            static c => c.PvpRecoveryBudget, static (c, v) => c.PvpRecoveryBudget = v, ref tacticalErrors[35]);
        DrawPvpGuardFilters(p);
        DrawCombatOption(p, null, ToolboxHelp.PvpPredictGuard, ToolboxHelp.PvpPredictGuard.Title,
            static c => c.PvpPredictGuard, static (c, v) => c.PvpPredictGuard = v, ref tacticalErrors[4]);
        DrawCombatOption(p, null, ToolboxHelp.PvpFastCadence, ToolboxHelp.PvpFastCadence.Title,
            static c => c.PvpFastCadence, static (c, v) => c.PvpFastCadence = v, ref tacticalErrors[5]);
        ImGui.Spacing();
        CombatSection("自动进攻");
        DrawCombatOption(p, null, ToolboxHelp.PvpCastSafety, ToolboxHelp.PvpCastSafety.Title,
            static c => c.PvpCastSafety, static (c, v) => c.PvpCastSafety = v, ref tacticalErrors[21]);
        DrawCombatOption(p, null, ToolboxHelp.PvpLimitSafety, ToolboxHelp.PvpLimitSafety.Title,
            static c => c.PvpLimitSafety, static (c, v) => c.PvpLimitSafety = v, ref tacticalErrors[22]);
        DrawCombatOption(p, null, ToolboxHelp.PvpGuardComboRelief, ToolboxHelp.PvpGuardComboRelief.Title,
            static c => c.PvpGuardComboRelief, static (c, v) => c.PvpGuardComboRelief = v, ref tacticalErrors[23]);
        DrawCombatOption(p, null, ToolboxHelp.PvpOffenseRecheck, ToolboxHelp.PvpOffenseRecheck.Title,
            static c => c.PvpOffenseRecheck, static (c, v) => c.PvpOffenseRecheck = v, ref tacticalErrors[24]);
        DrawCombatOption(p, null, ToolboxHelp.PvpMovingSight, ToolboxHelp.PvpMovingSight.Title,
            static c => c.PvpMovingSight, static (c, v) => c.PvpMovingSight = v, ref tacticalErrors[26]);
        DrawCombatOption(p, null, ToolboxHelp.PvpArrivalPriority, ToolboxHelp.PvpArrivalPriority.Title,
            static c => c.PvpArrivalPriority, static (c, v) => c.PvpArrivalPriority = v, ref tacticalErrors[27]);
        DrawCombatOption(p, null, ToolboxHelp.PvpProtectionForecast, ToolboxHelp.PvpProtectionForecast.Title,
            static c => c.PvpProtectionForecast, static (c, v) => c.PvpProtectionForecast = v, ref tacticalErrors[28]);
        DrawCombatOption(p, null, ToolboxHelp.PvpOffenseDiagnostics, ToolboxHelp.PvpOffenseDiagnostics.Title,
            static c => c.PvpOffenseDiagnostics, static (c, v) => c.PvpOffenseDiagnostics = v, ref tacticalErrors[25]);
    }

    private static void DrawTacticalTeam(ToolboxPreferences p)
    {
        CombatSection("团战配合");
        DrawResourceOption(p);
        if (ImGui.SmallButton("设置附近敌人范围")) { tacticalTab = 5; ImGui.SetScrollY(0); }
        ToolboxHelp.Inline(ToolboxHelp.RadarNearby);
        DrawCombatOption(p, null, ToolboxHelp.PvpSmartFocus, ToolboxHelp.PvpSmartFocus.Title,
            static c => c.PvpSmartFocus, static (c, v) => c.PvpSmartFocus = v, ref tacticalErrors[6]);
        DrawCombatOption(p, null, ToolboxHelp.PvpTeamAssist, ToolboxHelp.PvpTeamAssist.Title,
            static c => c.PvpTeamAssist, static (c, v) => c.PvpTeamAssist = v, ref tacticalErrors[29]);
        DrawCombatOption(p, null, ToolboxHelp.PvpResourceRead, ToolboxHelp.PvpResourceRead.Title,
            static c => c.PvpResourceRead, static (c, v) => c.PvpResourceRead = v, ref tacticalErrors[30]);
        DrawCombatOption(p, null, ToolboxHelp.PvpComboFollow, ToolboxHelp.PvpComboFollow.Title,
            static c => c.PvpComboFollow, static (c, v) => c.PvpComboFollow = v, ref tacticalErrors[31]);
        DrawCombatOption(p, null, ToolboxHelp.PvpSmartBurst, ToolboxHelp.PvpSmartBurst.Title,
            static c => c.PvpSmartBurst, static (c, v) => c.PvpSmartBurst = v, ref tacticalErrors[7]);
        DrawCombatOption(p, null, ToolboxHelp.PvpSmartLimit, ToolboxHelp.PvpSmartLimit.Title,
            static c => c.PvpSmartLimit, static (c, v) => c.PvpSmartLimit = v, ref tacticalErrors[8]);
        ImGui.Spacing();
        CombatSection("战场威胁");
        DrawCombatOption(p, null, ToolboxHelp.PvpCooldownWatch, ToolboxHelp.PvpCooldownWatch.Title,
            static c => c.PvpCooldownWatch, static (c, v) => c.PvpCooldownWatch = v, ref tacticalErrors[36]);
        DrawCombatOption(p, null, ToolboxHelp.PvpBurstWatch, ToolboxHelp.PvpBurstWatch.Title,
            static c => c.PvpBurstWatch, static (c, v) => c.PvpBurstWatch = v, ref tacticalErrors[37]);
        DrawCombatOption(p, null, ToolboxHelp.PvpLockLinks, ToolboxHelp.PvpLockLinks.Title,
            static c => c.PvpLockLinks, static (c, v) => c.PvpLockLinks = v, ref tacticalErrors[38]);
        DrawCombatOption(p, null, ToolboxHelp.PvpFocusLinks, ToolboxHelp.PvpFocusLinks.Title,
            static c => c.PvpFocusLinks, static (c, v) => c.PvpFocusLinks = v, ref tacticalErrors[39]);
        DrawCombatOption(p, null, ToolboxHelp.PvpHighThreat, ToolboxHelp.PvpHighThreat.Title,
            static c => c.PvpHighThreat, static (c, v) => c.PvpHighThreat = v, ref tacticalErrors[40]);
        DrawCombatOption(p, null, ToolboxHelp.PvpThreatDiagnostics, ToolboxHelp.PvpThreatDiagnostics.Title,
            static c => c.PvpThreatDiagnostics, static (c, v) => c.PvpThreatDiagnostics = v, ref tacticalErrors[41]);
        ImGui.Spacing();
        CombatSection("战场信息与撤退");
        DrawCombatOption(p, null, ToolboxHelp.PvpEnemyWatch, ToolboxHelp.PvpEnemyWatch.Title,
            static c => c.PvpEnemyWatch, static (c, v) => c.PvpEnemyWatch = v, ref tacticalErrors[9]);
        DrawCombatOption(p, null, ToolboxHelp.PvpRetreat, ToolboxHelp.PvpRetreat.Title,
            static c => c.PvpRetreat, static (c, v) => c.PvpRetreat = v, ref tacticalErrors[10]);
    }
}
