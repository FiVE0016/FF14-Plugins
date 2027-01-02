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
        (Page.Manual, Glyph.Book, "07", "使用说明", "功能说明与操作方法"),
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
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, em * .27f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, em * .18f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        try
        {
            var shown = ImGui.Begin(Title, ref open, FixedPane | ImGuiWindowFlags.NoTitleBar |
                WindowMouse.Flags(preferences.Current.MouseClickThrough));
            try
            {
                if (!shown) return;
                var root = ImGuiP.GetCurrentWindow();
                var available = ImGui.GetContentRegionAvail();
                // A very short window also uses the menu so every page stays reachable.
                var wide = available.X >= em * 46 && available.Y >= em * 22;
                if (wide)
                {
                    var width = Math.Clamp(available.X * .198f, em * 12.8f, em * 15.8f);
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
        finally { ImGui.PopStyleVar(4); }
    }

    private void DrawBody(ImGuiWindowPtr root, float em, bool wide)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = ImGui.GetContentRegionAvail();
        var inset = Math.Clamp(size.X * .027f, em * .7f, em * 1.7f);
        var shortWindow = size.Y < 23 * em;
        var row = Math.Max(ImGui.GetFrameHeight() + .72f * em, 2.36f * em);
        var bar = wide ? Math.Max(row, Math.Clamp(size.Y * .072f, 2.85f * em, 3.45f * em)) : row * 2;
        var foot = (shortWindow ? 1.85f : 2.2f) * em;
        var hero = wide ? Math.Clamp(size.Y * .076f, 2.35f * em, 3.45f * em) : 0;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(em * .73f));
        try { DrawToolbar(root, pos, size.X, bar, inset, em, wide); }
        finally { ImGui.PopStyleVar(); }
        if (!open) return;
        if (wide) DrawHeading(pos + new Vector2(0, bar), size.X, hero, inset, em);

        var top = pos + new Vector2(inset, bar + hero + (wide ? .12f : .58f) * em);
        var bottom = pos.Y + size.Y - foot;
        ImGui.SetCursorScreenPos(top);
        if (saveError != null)
        {
            ImGui.TextWrapped(saveError);
            top.Y = ImGui.GetCursorScreenPos().Y;
        }
        var area = new Vector2(size.X - 2 * inset, Math.Max(em * 2, bottom - top.Y - em * .58f));
        var listing = Listing;
        var page = MaintenancePanel.ActivePage;
        var id = listing ? "##results" : view == View.Guide ? "##starter" :
            view == View.Manual ? "##manual" : $"##battle{(int)page}";
        var panel = listing || view is View.Manual or View.Guide || page is not (Page.Tactics or Page.Map);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(em * .9f));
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
                else if (view == View.Guide)
                {
                    if (Guide == null) ToolboxHelp.DrawGuide(Visit);
                    else if (Guide.Draw()) LeaveGuide();
                }
                else if (view == View.Manual) ToolboxHelp.DrawGuide(Visit);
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

        DrawFooter(new Vector2(pos.X, bottom), size.X, foot, inset, em, wide);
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
        var pad = em * .64f;
        var left = pos.X + pad;
        var right = pos.X + size.X - pad;
        var compact = size.Y < 30 * em;
        var brand = Math.Clamp(size.Y * .117f, em * 2.6f, em * 5.3f);
        var foot = (compact ? 2.55f : 4.35f) * em;
        var section = compact ? .38f * em : Math.Min(em * 2.14f, size.Y * .046f);
        var row = Math.Min(3.42f * em, (size.Y - brand - foot - 3 * section - em * .6f) / (Navigation.Length + 1));
        var bottom = pos.Y + size.Y;
        var brandY = pos.Y + brand * .5f;
        draw.AddRectFilledMultiColor(pos, pos + new Vector2(size.X, brand),
            Surface(UiPart.Decoration, Skin.Pressed, 86), Surface(UiPart.Decoration, Skin.Hover, 48), 0, 0);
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
            Text(new(wordmark, brandY + .65f * em), legend, UiPaint.Ink(UiPart.Muted, DredgenTheme.Ink(Skin.Highlight)));
        }

        var y = pos.Y + brand + .13f * em;
        var guidePos = new Vector2(left, y);
        var guideSize = new Vector2(right - left, row * .91f);
        if (Hit("##starterGuide", guidePos, guideSize)) OpenGuide();
        var guideActive = view == View.Guide && !Listing;
        var guideHover = ImGui.IsItemHovered() || ImGui.IsItemFocused();
        var guideMid = y + guideSize.Y * .5f;
        draw.AddRectFilled(guidePos, guidePos + guideSize, guideActive
            ? Surface(UiPart.Selected, Skin.Pressed, 216) : Surface(UiPart.Button, Skin.Raised, 183), .24f * em);
        draw.AddRect(guidePos, guidePos + guideSize, guideActive || guideHover ? Accent : Line, .24f * em);
        Icon(Glyph.Flame, new(left + 1.3f * em, guideMid), 1.12f * em, Accent);
        Text(new(left + 2.49f * em, guideMid), GuideTitle, guideActive || guideHover ? White : Accent);
        y += row;
        foreach (var (page, icon, number, name, _) in Navigation)
        {
            if (GroupStart(page) is { } group)
            {
                var baseY = y + section * .54f;
                if (!compact)
                {
                    var label = left + .65f * em;
                    Text(new(label, baseY), group, Muted);
                    var rule = label + ImGui.CalcTextSize(group).X + .68f * em;
                    draw.AddLine(new(rule, baseY), new(right - .56f * em, baseY), Surface(UiPart.Border, Skin.Border, 118));
                }
                else if (page != Page.Jobs)
                    draw.AddLine(new(left + .55f * em, baseY), new(right - .55f * em, baseY), Line);
                y += section;
            }
            var start = new Vector2(left, y);
            var end = new Vector2(right, y + row * .91f);
            if (Hit("##page" + number, start, end - start)) SelectPage(page);
            var active = IsSelected(page);
            var hover = ImGui.IsItemHovered() || ImGui.IsItemFocused();
            var mid = (start.Y + end.Y) * .5f;
            if (active)
            {
                draw.AddRectFilled(start, end, Surface(UiPart.Selected, Skin.Pressed, 216), .24f * em);
                draw.AddRectFilled(new(start.X, mid - row * .28f), new(start.X + .19f * em, mid + row * .28f), Accent, .1f * em);
            }
            else if (hover) draw.AddRectFilled(start, end, Surface(UiPart.Hover, Skin.Hover, 180), .24f * em);
            Icon(icon, new(left + 1.3f * em, mid), 1.12f * em, active ? Accent : hover ? White : Soft);
            var labelX = left + 2.49f * em;
            var numberX = right - .38f * em - ImGui.CalcTextSize(number).X;
            Text(new(labelX, mid), name, active || hover ? White : Soft);
            if (labelX + ImGui.CalcTextSize(name).X + .32f * em <= numberX)
                Text(new(numberX, mid), number, active ? White : Muted);
            y += row;
        }

        var quickSize = new Vector2(right - left - ToolboxHelp.InlineWidth, (compact ? 1.85f : 2.16f) * em);
        var quickPos = new Vector2(left, bottom - foot + .23f * em);
        draw.AddLine(new(left, bottom - foot - .17f * em), new(right, bottom - foot - .17f * em), Line);
        if (Hit("##quick", quickPos, quickSize)) ToggleQuick();
        var tint = combat.QuickOpen ? Accent : ImGui.IsItemHovered() ? White : Soft;
        draw.AddRectFilled(quickPos, quickPos + quickSize, Surface(UiPart.Button, Skin.Raised, 183), .22f * em);
        draw.AddRect(quickPos, quickPos + quickSize, combat.QuickOpen ? Accent : Line, .22f * em);
        var midY = quickPos.Y + quickSize.Y * .5f;
        var quickCenter = quickPos.X + quickSize.X * .5f;
        Icon(Glyph.Window, new(quickCenter - 2.26f * em, midY), em, tint);
        Text(new(quickCenter + .76f * em, midY), "战斗小窗", tint, center: true);
        ToolboxHelp.Inline(ToolboxHelp.QuickPanel);
        if (!compact) Text(new(left + .55f * em, bottom - em * .97f), "v" + Version, Muted);
    }
}
