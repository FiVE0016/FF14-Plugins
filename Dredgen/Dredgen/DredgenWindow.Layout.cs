using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;
using Page = LocalToolkit.MaintenancePanel.PvpPage;

namespace LocalToolkit;

internal sealed partial class DredgenWindow
{
    private static readonly (Page Page, Glyph Icon, string Number, string Name, string Subtitle)[] Navigation =
    [
        (Page.Jobs, Glyph.Swords, "01", "职业与技能", "循环模式与技能策略"),
        (Page.Targets, Glyph.Target, "02", "选敌与集火", "目标优先级与集火条件"),
        (Page.Survival, Glyph.Shield, "03", "生存与移动", "保命技能、冲刺与位移"),
        (Page.Tactics, Glyph.Radar, "04", "战术与地图", "雷达、音效与地图接管"),
        (Page.Stats, Glyph.Chart, "05", "战斗统计", "对局表现与匿名导出"),
        (Page.Map, Glyph.Map, "06", "全局地图", "战场地形与人员位置"),
        (Page.Manual, Glyph.Book, "07", "使用说明", "功能介绍、教程与更新"),
        (Page.Input, Glyph.Keys, "08", InputSettingsPage.Title, "按键绑定与可拖动功能"),
    ];

    private static string? GroupStart(Page page) => page switch
    {
        Page.Jobs => "战斗",
        Page.Tactics => "战术与数据",
        Page.Manual => "工具与帮助",
        _ => null
    };

    private const ImGuiWindowFlags FixedPane = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
    private bool Listing => view == View.Favorites || !string.IsNullOrWhiteSpace(search);
    private int Transparency => transparencyPreview ?? preferences.Current.UiTransparency;

    private void DrawSettings()
    {
        var em = ImGui.GetFontSize();
        ImGui.SetNextWindowSize(new Vector2(70, 44) * em, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(23, 15) * em, new Vector2(float.MaxValue));
        if (focus)
        {
            ImGui.SetNextWindowCollapsed(false, ImGuiCond.Always);
            ImGui.SetNextWindowFocus();
            focus = false;
        }
        using (new SuiteUi.Style(em))
        {
            var shown = ImGui.Begin(Title, ref open, FixedPane | ImGuiWindowFlags.NoTitleBar |
                WindowMouse.Flags(preferences.Current.MouseClickThrough));
            try
            {
                if (!shown) return;
                var root = ImGuiP.GetCurrentWindow();
                var available = ImGui.GetContentRegionAvail();
                // A very short window also uses the menu so every page stays reachable.
                var wide = SuiteUi.Wide(available, em);
                if (wide)
                {
                    var width = SuiteUi.RailWidth(available.X, em);
                    ImGui.PushStyleColor(ImGuiCol.ChildBg, ToolboxUi.Rail);
                    var rail = ImGui.BeginChild("##nav", new Vector2(width, 0), false, FixedPane);
                    try { if (rail) DrawRail(em); }
                    finally { ImGui.EndChild(); ImGui.PopStyleColor(); }
                    ImGui.SameLine(0, 0);
                }
                ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
                var body = ImGui.BeginChild("##body", Vector2.Zero, false, FixedPane);
                try { if (body) DrawBody(root, em, wide); }
                finally { ImGui.EndChild(); ImGui.PopStyleColor(); }
            }
            finally { WindowMouse.Finish(); ImGui.End(); }
        }
    }

    private void DrawBody(ImGuiWindowPtr root, float em, bool wide)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = ImGui.GetContentRegionAvail();
        var layout = SuiteUi.Measure(pos, size, em, wide);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(em * .73f));
        try { DrawToolbar(root, pos, size.X, layout, em, wide); }
        finally { ImGui.PopStyleVar(); }
        if (!open) return;
        if (wide) DrawHeading(pos + new Vector2(0, layout.Bar), size.X, layout.Heading, layout.Inset, em);

        var top = layout.Content;
        ImGui.SetCursorScreenPos(top);
        if (saveError != null)
        {
            ImGui.TextWrapped(saveError);
            top.Y = ImGui.GetCursorScreenPos().Y;
        }
        var area = layout.Area;
        area.Y = Math.Max(em * 2, area.Y - (top.Y - layout.Content.Y));
        var listing = Listing;
        var page = MaintenancePanel.ActivePage;
        var id = listing ? "##results" : view == View.Manual ? "##manual" : $"##battle{(int)page}";
        var panel = listing || view == View.Manual || page is not (Page.Tactics or Page.Map);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, SuiteUi.PanelPadding(em));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, panel ? ToolboxUi.Surface : Vector4.Zero);
        var visible = ImGui.BeginChild(id, area, panel);
        try
        {
            if (visible)
            {
                if (!listing && scrollToStart)
                {
                    // A control-specific Reveal below may override this fallback.
                    ImGui.SetScrollY(0);
                    scrollToStart = false;
                }
                if (listing) DrawResults();
                else if (view == View.Manual) ToolboxHelp.DrawGuide(ref manualPage, Guide, Visit);
                else
                {
                    ToolboxUi.Jump = destination;
                    destination = null;
                    try { MaintenancePanel.DrawPvpPanel(monk, combat, false, worldMap, textures); }
                    finally { ToolboxUi.Jump = null; }
                }
            }
        }
        finally { ImGui.EndChild(); ImGui.PopStyleColor(); ImGui.PopStyleVar(2); }

        DrawFooter(layout, em, wide);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(.8f * em));
        try
        {
            if (showAppearance) { ImGui.OpenPopup("##appearance"); showAppearance = false; }
            DrawAppearance();
        }
        finally { ImGui.PopStyleVar(); }
    }

    private bool IsSelected(Page page) => !Listing &&
        (page == Page.Manual ? view == View.Manual : view == View.Battle && MaintenancePanel.ActivePage == page);

    private void SelectPage(Page page)
    {
        if (page == Page.Manual) { Navigate(View.Manual); return; }
        Navigate(View.Battle);
        MaintenancePanel.ActivePage = page;
    }

    private void DrawRail(float em)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = ImGui.GetContentRegionAvail();
        var draw = ImGui.GetWindowDrawList();
        var nav = SuiteUi.Rail(size.Y, em, 3, Navigation.Length);
        var (pad, brand, _, section, row, compact) = nav;
        var left = pos.X + pad;
        var right = pos.X + size.X - pad;
        var brandY = pos.Y + brand * .5f;
        draw.AddRectFilledMultiColor(pos, pos + new Vector2(size.X, brand),
            Surface(UiPart.Decoration, Skin.Selection, 86), Surface(UiPart.Decoration, Skin.Badge, 48), 0, 0);
        draw.AddLine(pos + new Vector2(size.X - 1, 0), pos + size - Vector2.UnitX, Line);
        draw.AddLine(new(left, pos.Y + brand), new(right, pos.Y + brand), Line);
        var iconSize = Math.Min(brand * .72f, size.X * .25f);
        var wordmark = left + iconSize + em * .6f;
        Brand(DredgenTheme.Current, new(left + .18f * em + iconSize * .5f, brandY), iconSize, 0xFFFFFFFF);
        const string title = "DREDGEN";
        Text(new(wordmark, brandY - (compact ? 0 : .61f * em)), title, Heading);
        if (!compact)
        {
            var legend = ImGui.CalcTextSize(Skin.Legend).X <= right - wordmark ? Skin.Legend : Skin.Name;
            Text(new(wordmark, brandY + .65f * em), legend, Muted);
        }

        var y = pos.Y + brand + .13f * em;
        foreach (var (page, icon, number, name, _) in Navigation)
        {
            if (GroupStart(page) is { } group)
            {
                var baseY = MathF.Round(y + section * .54f);
                if (!compact)
                {
                    var label = left + .65f * em;
                    Text(new(label, baseY), group, Muted);
                    var rule = label + ImGui.CalcTextSize(group).X + .68f * em;
                    draw.AddLine(new(rule, baseY), new(right - .56f * em, baseY), Line);
                }
                else if (page != Page.Jobs)
                    draw.AddLine(new(left + .55f * em, baseY), new(right - .55f * em, baseY), Line);
                y += section;
            }
            var start = new Vector2(left, y);
            var end = new Vector2(right, y + row * .91f);
            if (Hit("##page" + number, start, end - start)) SelectPage(page);
            var active = IsSelected(page);
            var hover = SuiteUi.Highlighted();
            var anchor = SuiteUi.NavRow(start, end, em, name, number, active, hover,
                ToolboxUi.Colors,
                Accent, Soft, White, Muted);
            Icon(icon, anchor, 1.12f * em, active ? Accent : hover ? White : Soft);
            y += row;
        }

        var (quickPos, quickSize) = SuiteUi.DrawRailFooter(pos, size, nav, em, BuildLabel, Line, Muted);
        if (SuiteUi.Shortcut("##quick", quickPos, quickSize)) ToggleQuick();
        var highlighted = SuiteUi.Highlighted();
        var tint = combat.QuickOpen || highlighted ? White : Soft;
        var iconCenter = SuiteUi.ShortcutLabel(quickPos, quickSize, em, "战斗小窗",
            ToolboxUi.Colors.ControlFill(combat.QuickOpen, highlighted, SuiteColors.Button), combat.QuickOpen ? Accent : Line, tint);
        Icon(Glyph.Window, iconCenter, em, combat.QuickOpen ? Accent : tint);
        ToolboxHelp.Inline(ToolboxHelp.QuickPanel);
    }
}
