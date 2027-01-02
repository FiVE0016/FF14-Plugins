using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace Sparrow;

public sealed partial class Plugin
{
    private static readonly (Panel Page,string Title,string Tip)[] Pages =
    [
        (Panel.Navigation,"路线导航","查看规划路线与已走轨迹"),
        (Panel.Review,"故障回放","只读查看本机行程记录"),
        (Panel.Settings,"设置","避怪、联动与界面配色"),
        (Panel.Manual,"使用说明","操作方法、教程与更新历史")
    ];
    private RouteDistance remaining;

    private void Shell(float em)
    {
        var origin = ImGui.GetCursorScreenPos();
        var size = ImGui.GetContentRegionAvail();
        if (size.X < 1 || size.Y < 1) return;
        // The dedicated map keeps a single control bar and the live status.
        var expanded = mapOnly;
        var wide = !expanded && SuiteUi.Wide(size, em);
        if (wide)
        {
            var rail = SuiteUi.RailWidth(size.X, em);
            SideBar(origin, new(rail, size.Y), em);
            origin.X += rail;
            size.X -= rail;
        }
        var layout = SuiteUi.Measure(origin, size, em, wide || expanded);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(.73f * em));
        try { TopBar(origin, size.X, em, layout, wide, expanded); }
        finally { ImGui.PopStyleVar(); }
        if (!open) return;
        if (wide)
        {
            var page = Pages[(int)panel];
            var tip = panel == Panel.Manual && (uint)manualTab < GuideTabs.Titles.Length
                ? GuideTabs.Titles[manualTab] : page.Tip;
            SuiteUi.Heading(origin + Vector2.UnitY * layout.Bar, size.X, layout.Heading, layout.Inset,
                em, page.Title, tip, AccentInk, TitleInk, MutedInk,
                UiPaint.Ink(UiPart.Decoration, 0xb0519ff1), DrawFlightLines);
        }

        var at = layout.Content;
        var area = layout.Area;
        if (expanded)
        {
            at = origin + new Vector2(.4f * em, layout.Bar + .3f * em);
            area = new(size.X - .8f * em, layout.Bottom - at.Y - .3f * em);
        }
        if (area.X <= 0 || area.Y <= 0) return;
        ImGui.SetCursorScreenPos(at);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,
            expanded ? new Vector2(.22f * em) : SuiteUi.PanelPadding(em));
        try
        {
            var flags = panel is Panel.Navigation or Panel.Manual
                ? ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse : ImGuiWindowFlags.None;
            var visible = ImGui.BeginChild("##SparrowPanel" + panel, area, true, flags);
            try
            {
                if (visible)
                    switch (panel)
                    {
                        case Panel.Navigation: Navigation(); break;
                        case Panel.Review: ReplayPanel(); break;
                        case Panel.Settings: Options(); break;
                        case Panel.Manual: GuideTabs.Draw(ref manualTab, guide, Features, Changes); break;
                    }
            }
            finally { ImGui.EndChild(); }
        }
        finally { ImGui.PopStyleVar(); }
        Footer(layout, em, wide || expanded);
    }

    private void PickPage(Panel page)
    {
        if (page == panel) return;
        if (page == Panel.Manual) manualTab = 0;
        SelectPanel(page);
    }

    private void SideBar(Vector2 origin, Vector2 size, float em)
    {
        var draw = ImGui.GetWindowDrawList();
        var nav = SuiteUi.Rail(size.Y, em, 2, Pages.Length);
        var left = origin.X + nav.Pad;
        var right = origin.X + size.X - nav.Pad;
        var selected = WindowColors.SelectedInk;
        var hover = WindowColors.HoverInk;
        var brandY = origin.Y + nav.Brand * .5f;
        draw.AddRectFilled(origin, origin + size, UiPaint.Pack(SuiteColors.Rail));
        draw.AddRectFilledMultiColor(origin, origin + new Vector2(size.X, nav.Brand),
            Fade(selected, .56f), Fade(hover, .26f), 0, 0);
        draw.AddLine(origin + new Vector2(size.X - 1, 0), origin + size - Vector2.UnitX, EdgeInk);
        draw.AddLine(new(left, origin.Y + nav.Brand), new(right, origin.Y + nav.Brand), EdgeInk);
        var r = Math.Min(nav.Brand * .33f, 1.37f * em);
        var word = ImGui.CalcTextSize("SPARROW").X;
        var x = Math.Max(left, (left + right - word - 2 * r - .75f * em) * .5f);
        Emblem(new(x + r, brandY), r);
        Label(new(x + 2 * r + .75f * em, brandY), "SPARROW", TitleInk);

        var y = origin.Y + nav.Brand + .13f * em;
        for (var i = 0; i < Pages.Length; ++i)
        {
            if (i is 0 or 2)
            {
                var mid = MathF.Round(y + .54f * nav.Section);
                if (!nav.Compact)
                {
                    var group = i == 0 ? "行程" : "工具与帮助";
                    Label(new(left + .65f * em, mid), group, MutedInk);
                    var line = left + 1.33f * em + ImGui.CalcTextSize(group).X;
                    draw.AddLine(new(line, mid), new(right - .56f * em, mid), EdgeInk);
                }
                else if (i > 0) draw.AddLine(new(left + .55f * em, mid), new(right - .55f * em, mid), EdgeInk);
                y += nav.Section;
            }
            var page = Pages[i];
            var a = new Vector2(left, y);
            var b = new Vector2(right, y + nav.Row * .91f);
            ImGui.SetCursorScreenPos(Pixel(a));
            if (ImGui.InvisibleButton("##SparrowNav" + i, b - a)) PickPage(page.Page);
            var over = SuiteUi.Highlighted();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(page.Tip);
            var active = page.Page == panel;
            var center = SuiteUi.NavRow(a,b,em,page.Title,$"{i + 1:00}",active,over,
                WindowColors,AccentInk,TextInk,TitleInk,MutedInk);
            Glyph(page.Page, center, 1.07f * em, active ? AccentInk : TextInk);
            y += nav.Row;
        }

        SuiteUi.DrawRailFooter(origin, size, nav, em, BuildLabel, EdgeInk, MutedInk);
    }

    private static uint Fade(uint color, float factor) =>
        (color & 0xffffffu) | ((uint)MathF.Round((color >> 24) * factor) << 24);

    private static void DrawFlightLines(Vector2 start, Vector2 end, uint color)
    {
        var draw = ImGui.GetWindowDrawList();
        var width = end.X - start.X;
        var x = start.X;
        var h = end.Y - start.Y;
        var first = draw.VtxBuffer.Size;
        for (int i = 0; i < 15; i++)
        {
            float v = i / 14f;
            var ink = Fade(color, i % 4 == 0 ? .65f : .3f);
            draw.AddBezierCubic(new(x,start.Y+h*(.08f+v*.8f)),new(x+width*.34f,start.Y+h*(.9f+v*.35f)),
                new(x+width*.58f,start.Y+h*(v*.54f-.39f)),new(end.X,start.Y+h*(v*.91f+.03f)),ink,1f,28);
        }
        GuideArt.FadeLeft(draw, first, x, width * .48f);
    }
}
