using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace Wayfinder;

public sealed partial class Plugin
{
    private string StatusLabel => passage != null ? (passage.CrossZone ? "跨区行程" : "本区行程") :
        MapActive && !BatchActive ? (following != null ? "后续任务" : "地图任务") :
        BatchActive && !run.Active ? "批量执行" : Stage(run.State);

    // Keep the existing child IDs and popup owners so selection, scroll and
    // the independent records window survive size and page changes.
    private void Contents(float em)
    {
        var root = ImGuiP.GetCurrentWindow();
        var pad = ImGui.GetStyle().WindowPadding;
        var outer = ImGui.GetCursorScreenPos() - pad;
        var full = ImGui.GetContentRegionAvail() + pad * 2;
        var wide = SuiteUi.Wide(full, em);
        var rail = wide ? SuiteUi.RailWidth(full.X, em) : 0;
        var top = outer + new Vector2(rail, 0);
        var extent = full.X - rail;
        var layout = SuiteUi.Measure(top, new(extent, full.Y), em, wide);
        if (wide) DrawRail(outer, new(rail, full.Y), em);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(.73f * em));
        try { Toolbar(top, extent, layout, em, wide); }
        finally { ImGui.PopStyleVar(); }
        if (!open) return;
        if (wide)
        {
            var (_, title, hint, _) = Pages[(int)page];
            var art = UiPaint.Ink(UiPart.Decoration, (AccentInk & 0xffffff) | 0xd6000000);
            SuiteUi.Heading(new(top.X, top.Y + layout.Bar), extent, layout.Heading, layout.Inset, em,
                title, hint, AccentInk, TitleInk, MutedInk, art, DrawContours);
        }
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() &&
            ImGui.IsMouseHoveringRect(top, top + new Vector2(extent, layout.Bar + layout.Heading)) &&
            (root.Flags & ImGuiWindowFlags.NoMove) == 0)
            ImGuiP.StartMouseMovingWindow(root);

        ImGui.SetCursorScreenPos(layout.Content);
        ImGui.BeginGroup();
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, SuiteUi.PanelPadding(em));
        try { PageBody(em, layout.Area.X, layout.Area.Y); }
        finally { ImGui.PopStyleVar(); ImGui.EndGroup(); }
        DrawFooter(layout, em, wide);
    }

    private void DrawFooter(SuiteUi.Layout layout, float em, bool wide)
    {
        var pen = ImGui.GetWindowDrawList();
        var footer = SuiteUi.DrawFooter(layout, em, RuleInk);
        var mid = footer.Mid;
        var eye = footer.Icon;
        var stroke = SuiteUi.IconStroke(em);
        var offset = new Vector2(.42f * em, 0);
        var lift = new Vector2(.19f, .34f) * em;
        var color = Executing ? AccentInk : MutedInk;
        pen.AddBezierCubic(eye - offset, eye - lift, eye + new Vector2(lift.X, -lift.Y), eye + offset, color, stroke);
        pen.AddBezierCubic(eye + offset, eye + lift, eye - new Vector2(lift.X, -lift.Y), eye - offset, color, stroke);
        pen.AddCircle(eye, .13f * em, color, 14, stroke);
        var text = $"已接 {journal.Length} 项";
        var region = catalogArea == 0 ? "" : Region(catalogArea);
        var right = footer.Right;
        var divider = right - ImGui.CalcTextSize(ChatCommand).X - em * .85f;
        Caption(new(right, mid), ChatCommand, LightInk, 1);
        pen.AddLine(new(divider, mid - .4f * em), new(divider, mid + .4f * em), RuleInk);
        if (region.Length > 0 && ImGui.CalcTextSize(region).X + ImGui.CalcTextSize(text).X < divider - eye.X - 5 * em)
            text += "    ·    " + region;
        footer.Status(text, LightInk, divider - .84f * em, wide ? null : BuildLabel, MutedInk);
        if (!wide && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(footer.Start, new(divider, footer.Bottom)))
            ImGui.SetTooltip(text + "\n" + BuildLabel);
    }

    private void SelectPage(View target)
    {
        if (target == View.Records) OpenRecordsPage();
        else if (target == View.Manual) OpenManual();
        else page = target;
    }

    private static string? GroupLabel(View target) => target switch
    {
        View.Quests => "任务",
        View.Settings => "工具与帮助",
        _ => null
    };

    private void DrawRail(Vector2 pos, Vector2 size, float em)
    {
        var draw = ImGui.GetWindowDrawList();
        var bottom = pos + size;
        // Records has its own fixed rail shortcut. Only the compact page menu needs another row.
        var railPages = Pages.AsSpan(0, (int)View.Records);
        var nav = SuiteUi.Rail(size.Y, em, 2, railPages.Length);
        var left = pos.X + nav.Pad;
        var right = bottom.X - nav.Pad;
        var compact = nav.Compact;
        var brand = nav.Brand;
        var mid = pos.Y + .5f * brand;
        draw.AddRectFilled(pos, bottom, UiPaint.Pack(SuiteColors.Rail));
        draw.AddRectFilledMultiColor(pos, pos + new Vector2(size.X, brand),
            UiPaint.Ink(UiPart.Decoration, 0x56502840), UiPaint.Ink(UiPart.Decoration, 0x30442236), 0, 0);
        draw.AddLine(new(bottom.X - 1, pos.Y), bottom - Vector2.UnitX, RuleInk);
        draw.AddLine(new(left, pos.Y + brand), new(right, pos.Y + brand), RuleInk);
        var iconSize = Math.Min(brand * .72f, size.X * .25f);
        Compass(new(left + .18f * em + .5f * iconSize, mid), iconSize);
        var start = left + iconSize + .6f * em;
        Caption(new(start, mid - (compact ? 0 : .61f * em)), "WAYFINDER", TitleInk);
        if (!compact)
            Caption(new(start, mid + .65f * em), "任务导航", MutedInk);
        var cursor = pos.Y + brand + .13f * em;
        var section = nav.Section;
        var slot = nav.Row;
        foreach (var (target, label, _, number) in railPages)
        {
            if (GroupLabel(target) is { } group)
            {
                var axis = MathF.Round(cursor + section * .54f);
                if (!compact)
                {
                    Caption(new(left + .65f * em, axis), group, MutedInk);
                    draw.AddLine(new(left + ImGui.CalcTextSize(group).X + 1.33f * em, axis),
                        new(right - .56f * em, axis), RuleInk);
                }
                else if (target != View.Quests)
                    draw.AddLine(new(left + .55f * em, axis), new(right - .55f * em, axis), RuleInk);
                cursor += section;
            }
            var lo = new Vector2(left, cursor);
            var hi = new Vector2(right, cursor + slot * .91f);
            ImGui.SetCursorScreenPos(lo);
            if (ImGui.InvisibleButton("##view" + number, hi - lo)) SelectPage(target);
            var hover = SuiteUi.Highlighted();
            var active = page == target;
            var center = SuiteUi.NavRow(lo, hi, em, label, number, active, hover,
                WindowColors, AccentInk, LightInk, TitleInk, MutedInk);
            Mark(target, center, 1.12f * em, active ? AccentInk : hover ? TitleInk : LightInk);
            cursor += slot;
        }
        var (quick, sizeQuick) = SuiteUi.DrawRailFooter(pos, size, nav, em, BuildLabel, RuleInk, MutedInk);
        if (SuiteUi.Shortcut("##recordsWindow", quick, sizeQuick)) ToggleRecords();
        var hovered = SuiteUi.Highlighted();
        var showing = ShowingRecords;
        var tint = showing || hovered ? TitleInk : LightInk;
        var iconCenter = SuiteUi.ShortcutLabel(quick, sizeQuick, em, "执行记录",
            WindowColors.ControlFill(showing, hovered, SuiteColors.Button), showing ? AccentInk : RuleInk, tint);
        ClockIcon(iconCenter, em, showing ? AccentInk : tint);
        var hint = RecordsHint;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(hint);
        SuiteUi.Help(hint);
    }

    private void PageMenu(float width)
    {
        ImGui.SetNextItemWidth(width);
        if (!ImGui.BeginCombo("##sections", Pages[(int)page].Label, ImGuiComboFlags.HeightLarge)) return;
        try
        {
            foreach (var (target, label, _, number) in Pages)
            {
                if (target == View.Records && options.SeparateRecordsWindow) continue;
                if (GroupLabel(target) is { } group)
                {
                    if (target != View.Quests) ImGui.Separator();
                    ImGui.TextDisabled(group);
                }
                var selected = target == page;
                if (ImGui.Selectable($"{number}  {label}", selected)) SelectPage(target);
                if (selected) ImGui.SetItemDefaultFocus();
            }
        }
        finally { ImGui.EndCombo(); }
    }

    private void Toolbar(Vector2 top, float extent, SuiteUi.Layout layout, float em, bool rail)
    {
        var draw = ImGui.GetWindowDrawList();
        var mid = layout.FirstY;
        var height = layout.Bar;
        var inset = layout.Inset;
        var left = top.X + inset;
        var right = top.X + extent - inset;
        draw.AddRectFilled(top, top + new Vector2(extent, height), SuiteColors.Header);
        draw.AddLine(new(top.X, top.Y + height - 1), top + new Vector2(extent, height - 1), RuleInk);
        if (rail)
        {
            var badge = new Vector2(left + em * .935f, mid);
            draw.AddRectFilled(badge - new Vector2(.935f * em), badge + new Vector2(.935f * em), HoverInk, .3f * em);
            Mark(page, badge, 1.06f * em, AccentInk);
        }
        else Compass(new(left + .92f * em, mid), em * 1.88f);
        left += 2.42f * em;
        var state = StatusLabel;
        Caption(new(left, mid), state, Executing ? UiPaint.Ink(UiPart.Accent, 0xFFE7D98D) : LightInk);
        left += ImGui.CalcTextSize(state).X + .75f * em;
        var slot = layout.Slot;
        var close = new Vector2(right - slot * .5f, mid);
        bool Tool(string id, Vector2 center, string hint, bool active = false)
        {
            ImGui.SetCursorScreenPos(Pixel(center - new Vector2(.87f * em)));
            var clicked = ImGui.InvisibleButton(id, new Vector2(1.74f * em));
            if (ImGui.IsItemHovered() && ImGui.IsMouseHoveringRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax()))
                ImGui.SetTooltip(hint);
            if (active || SuiteUi.Highlighted())
                draw.AddRectFilled(center - new Vector2(.83f * em), center + new Vector2(.83f * em),
                    WindowColors.ControlFill(active, SuiteUi.Highlighted()), .21f * em);
            return clicked;
        }
        if (Tool("##closeWayfinder", close, "关闭 WAYFINDER")) open = false;
        var stroke = SuiteUi.IconStroke(em);
        var cross = new Vector2(.315f * em);
        var ink = ImGui.IsItemHovered() ? TitleInk : LightInk;
        draw.AddLine(close - cross, close + cross, ink, stroke);
        cross.X *= -1;
        draw.AddLine(close - cross, close + cross, ink, stroke);
        right -= slot;
        draw.AddLine(new(right, mid - .6f * em), new(right, mid + .6f * em), RuleInk);
        right -= .28f * em;
        var at = new Vector2(right - slot * .5f, mid);
        if (Tool("##settingsShortcut", at, "设置", page == View.Settings)) page = View.Settings;
        Gear(at, 1.08f * em, page == View.Settings ? AccentInk : ImGui.IsItemHovered() ? TitleInk : LightInk);
        right -= slot;
        var records = new Vector2(right - slot * .5f, mid);
        if (Tool("##logShortcut", records, RecordsHint, ShowingRecords)) ToggleRecords();
        ClockIcon(records, 1.08f * em, ShowingRecords ? AccentInk : ImGui.IsItemHovered() ? TitleInk : LightInk);
        right -= slot + .38f * em;
        if (!rail)
        {
            mid = layout.MidY;
            left = top.X + inset;
            right = top.X + extent - inset;
            var menuWidth = Math.Min(9.6f * em, .45f * (right - left));
            ImGui.SetCursorScreenPos(Pixel(new(left, mid - ImGui.GetFrameHeight() * .5f)));
            PageMenu(menuWidth);
            left += menuWidth + .42f * em;
        }
        var searchWidth = rail ? Math.Min(17f * em, right - left) : right - left;
        if (searchWidth > 6 * em)
        {
            var start = right - searchWidth;
            var a = new Vector2(start + .81f * em, mid);
            ImGui.SetCursorScreenPos(Pixel(new(start, mid - ImGui.GetFrameHeight() * .5f)));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(1.72f * em, ImGui.GetStyle().FramePadding.Y));
            try
            {
                ImGui.SetNextItemWidth(searchWidth);
                if (page == View.Quests)
                {
                    var term = filter;
                    ImGui.BeginDisabled(Executing);
                    try { if (ImGui.InputTextWithHint("##journalQuery", "任务名或编号", ref term, 96)) Filter(term); }
                    finally { ImGui.EndDisabled(); }
                }
                else
                {
                    var view = page switch { View.Map => mapView, View.Blacklist => BlacklistView, _ => allView };
                    var hint = page switch
                    {
                        View.Map or View.All => "任务、编号、发放人或地图",
                        View.Blacklist => "任务名或编号",
                        _ => "搜索全部任务"
                    };
                    var tag = page switch { View.Map => "##mapQuery", View.Blacklist => "##blacklistQuery", _ => "##allQuery" };
                    var term = page is View.Map or View.All or View.Blacklist ? view.Text : "";
                    if (ImGui.InputTextWithHint(tag, hint, ref term, 96))
                    {
                        view.Text = term;
                        view.Restart();
                        if (page is View.Settings or View.Manual or View.Records) page = View.All;
                    }
                }
            }
            finally { ImGui.PopStyleVar(); }
            var border = ImGui.IsItemActive() ? AccentInk : RuleInk;
            draw.AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), border, .24f * em);
            draw.AddCircle(a, em * .285f, MutedInk, 18, stroke);
            draw.AddLine(a + new Vector2(.21f * em), a + new Vector2(.48f * em), MutedInk, stroke);
        }
    }

    private static uint WithOpacity(uint color, float fraction) =>
        color & 0xffffffu | (uint)MathF.Round((color >> 24) * fraction) << 24;

    private static void DrawContours(Vector2 a, Vector2 b, uint ink)
    {
        var draw = ImGui.GetWindowDrawList();
        var w = b.X - a.X;
        var h = b.Y - a.Y;
        var dim = WithOpacity(ink, .39f);
        Span<Vector2> points = stackalloc Vector2[ContourSamples];
        var first = draw.VtxBuffer.Size;
        for (var row = 0; row < Contours.Length; ++row)
        {
            var profile = Contours[row];
            for (var i = 0; i < ContourSamples; ++i)
                points[i] = new(a.X + w * i / (ContourSamples - 1), a.Y + profile[i] * h);
            draw.AddPolyline(ref points[0], ContourSamples, row % 5 == 0 ? ink : dim, ImDrawFlags.None, 1f);
        }
        GuideArt.FadeLeft(draw, first, a.X, w * .38f);
    }

    private const int ContourSamples = 65;
    private static readonly float[][] Contours = CreateContours();
    private static float[][] CreateContours()
    {
        var data = new float[22][];
        for (var row = 0; row < data.Length; ++row)
        {
            var values = data[row] = new float[ContourSamples];
            var y = (row - 3) / 15f;
            for (var i = 0; i < values.Length; ++i)
            {
                var u = (float)i / (ContourSamples - 1);
                values[i] = y + .205f * MathF.Sin(u * 7.75f + y - 1f)
                    + .078f * MathF.Sin(18f * u - y * 2) + .032f * MathF.Cos(41f * u + y * 3.7f)
                    + .014f * MathF.Sin(59f * u - y);
            }
        }
        return data;
    }
}
