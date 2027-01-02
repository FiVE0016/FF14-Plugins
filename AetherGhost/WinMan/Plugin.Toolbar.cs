using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;
using static LocalToolkit.WinMan.GhostUi;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private long copiedUntil;

    private void DrawToolbar(ImGuiWindowPtr root, Vector2 pos, float width, float height, float pad, float em, bool wide)
    {
        var draw = ImGui.GetWindowDrawList();
        var edge = pos + new Vector2(width, height);
        draw.AddRectFilled(pos, edge, UiPaint.Ink(UiPart.Header, ToolboxUi.Backdrop(0x4013100E)));
        draw.AddLine(new(pos.X, edge.Y - 1), edge - Vector2.UnitY, Line);
        var first = pos.Y + height * (wide ? .5f : .25f);
        var mid = wide ? first : pos.Y + height * .75f;
        var slot = Math.Clamp(width * .05f, em * 2.02f, em * 2.55f);
        var right = edge.X - pad;
        var close = new Vector2(right - slot * .5f, first);
        if (Tool(Glyph.Close, close, em, "关闭主窗口")) open = false;
        if (wide)
        {
            right -= slot;
            draw.AddLine(new(right, mid - em * .6f), new(right, mid + em * .6f), Line);
            right -= em * .28f;
        }
        else if (Tool(Glyph.Travel, close - new Vector2(2 * slot, 0), em, QuickWorldVisit.Title, IsSelected(ToolPage.WorldVisit)))
            SelectMenu(ToolPage.WorldVisit);
        if (Tool(Glyph.Gear, new(right - slot * (wide ? .5f : 1.5f), first), em, "界面外观、角色名、颜色、透明度与鼠标穿透"))
            openAppearance = true;
        if (wide) right -= slot;
        var manual = IsSelected(ToolPage.Manual);
        if (Tool(Glyph.Book, new(right - slot * .5f, mid), em, "使用说明", manual))
        {
            if (manual && trail is { Count: > 0 }) GoBack();
            else SelectMenu(manual ? null : ToolPage.Manual);
        }
        if (Tool(Glyph.Star, new(right - slot * 1.5f, mid), em, "我的收藏", ShowingFavorites))
        {
            if (ShowingFavorites) GoBack();
            else SelectMenu(null);
        }
        right -= slot * 2 + .38f * em;
        var left = pos.X + pad;
        var limit = wide ? right - em * 7f : edge.X - pad - slot * 3;
        var state = Player;
        var box = (wide ? 1.87f : 1.63f) * em;
        if (state.LoggedIn)
        {
            var start = new Vector2(left, first - box * .5f);
            draw.AddRectFilled(start, start + new Vector2(box), Light, .3f * em);
            art?.Job(state.JobId, state.JobIcon, new(left + box * .5f, first), em * 1.4f);
            left += box + .55f * em;
            Label(new(left, first), state.Job, White, limit - left);
            left += ImGui.CalcTextSize(state.Job).X + em * .8f;
            if (left + 4.8f * em <= limit)
            {
                draw.AddLine(new(left, first - .55f * em), new(left, first + .55f * em), Line);
                draw.AddCircleFilled(new(left + .93f * em, first), .16f * em, state.InCombat ? Gold : Ice);
                Label(new(left + 1.48f * em, first), state.InCombat ? "战斗中" : "非战斗", Text, limit - left - 1.48f * em);
                left += 4.8f * em;
            }
        }
        else
        {
            Label(new(left, first), "AETHER GHOST", Ice, limit - left);
            left += ImGui.CalcTextSize("AETHER GHOST").X;
        }
        if (wide) left = Math.Max(Math.Min(left + em * .68f, limit), right - 17f * em);
        else
        {
            left = pos.X + pad;
            var fullWidth = ImGui.CalcTextSize(InputSettingsPage.Title).X + ImGui.GetFrameHeight() + 2 * ImGui.GetStyle().FramePadding.X;
            var menuWidth = Math.Min(Math.Max(9.6f * em, fullWidth), .57f * (right - left));
            ImGui.SetCursorScreenPos(new(left, mid - ImGui.GetFrameHeight() * .5f));
            ImGui.SetNextItemWidth(menuWidth);
            var caption = MenuTitle(favorites ? null : page);
            if (ImGui.BeginCombo("##sections", caption, ImGuiComboFlags.HeightLarge))
            {
                try
                {
                    for (var i = 0; i < RailPages.Length; ++i)
                    {
                        if (GroupStart(i) is { } group)
                        {
                            if (i != 0) ImGui.Separator();
                            ImGui.TextDisabled(group);
                        }
                        var item = RailPages[i].Page;
                        var selected = IsSelected(item);
                        if (ImGui.Selectable($"{i + 1:00}  {MenuTitle(item)}", selected)) SelectMenu(item);
                        if (selected) ImGui.SetItemDefaultFocus();
                    }
                }
                finally { ImGui.EndCombo(); }
            }
            left += menuWidth + .42f * em;
        }
        DrawSearch(left, right, mid, em);

        // Let ImGui keep ownership of window movement and multi-viewport transitions.
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() &&
            ImGui.IsMouseHoveringRect(pos, edge) && (root.Flags & ImGuiWindowFlags.NoMove) == 0)
            ImGuiP.StartMouseMovingWindow(root);
    }

    private void DrawSearch(float left, float right, float mid, float em)
    {
        var draw = ImGui.GetWindowDrawList();
        var h = ImGui.GetFrameHeight();
        var a = new Vector2(left, mid - h * .5f);
        var b = new Vector2(right, a.Y + h);
        var reset = search.Length > 0;
        var back = !reset && trail is { Count: > 0 };
        var icon = right - left > 6 * em;
        draw.AddRectFilled(a, b, UiPaint.Ink(UiPart.Input, ToolboxUi.Backdrop(0xA234302C)), .24f * em);
        if (icon)
        {
            if (HitAt("##searchFocus", a, new(1.24f * em, h))) focusSearch = true;
            Icon(Glyph.Search, new(left + .84f * em, mid), .9f * em, ImGui.IsItemHovered() ? Ice : Muted);
            if (PointerOverItem()) ImGui.SetTooltip("搜索功能、拼音首字母或命令，按回车打开首项");
        }
        var input = left + (icon ? 1.24f * em : 0);
        ImGui.SetCursorScreenPos(new(input, a.Y));
        ImGui.SetNextItemWidth(Math.Max(2 * em, right - input - (reset || back ? h : 0)));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero);
        try
        {
            if (focusSearch) { ImGui.SetKeyboardFocusHere(); focusSearch = false; }
            var changed = ImGui.InputTextWithHint(alternateSearch ? "##toolSearchAlt" : "##toolSearch",
                right - input >= 8 * em ? "搜索功能或命令" : "搜索", ref search, 128);
            if (changed)
            {
                destination = null;
            }
            // Don't treat an Enter that committed IME text as a navigation request.
            else if ((ImGui.IsItemActive() || ImGui.IsItemDeactivated()) &&
                (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)))
                OpenFirstResult();
        }
        finally { ImGui.PopStyleColor(); }
        draw.AddRect(a, b, ImGui.IsItemActive() ? Ice : Line, .24f * em);
        if ((reset || back) && Tool(reset ? Glyph.Clear : Glyph.Back, new(right - h * .5f, mid), em * .73f,
            reset ? "清空搜索" : "返回上一页")) GoBack();
    }

    private void DrawFooter(Vector2 pos, float width, float height, float pad, float em, bool wide)
    {
        var draw = ImGui.GetWindowDrawList();
        var mid = pos.Y + height * .5f;
        draw.AddLine(pos, pos + new Vector2(width, 0), Line);
        var right = pos.X + width - pad;
        if (wide)
        {
            var command = "/windowfix";
            var commandWidth = ImGui.CalcTextSize(command).X;
            Label(new(right - commandWidth, mid), command, Text, commandWidth);
            right -= commandWidth + .85f * em;
            draw.AddLine(new(right, mid - .4f * em), new(right, mid + .4f * em), Line);
            right -= .84f * em;
        }
        var through = preferences?.Current.MouseClickThrough == true;
        var opacity = through ? "穿透中" : wide ? $"透明度   {CurrentTransparency}%" : $"{CurrentTransparency}%";
        var opacityWidth = ImGui.CalcTextSize(opacity).X;
        right -= opacityWidth;
        if (HitAt("##footerAlpha", new(right, mid - .72f * em), new(opacityWidth, 1.44f * em)))
            openAppearance = true;
        if (PointerOverItem()) ImGui.SetTooltip(through ? $"按住 {preferences!.Current.InteractKey.Label} 可操作窗口，也可以输入 /windowfix mouse 关闭穿透。" :
            "调整外观、透明度与鼠标穿透");
        Label(new(right, mid), opacity, ImGui.IsItemHovered() ? White : through ? Ice : Text, opacityWidth);
        right -= em * 1.45f;
        if (Tool(Glyph.Copy, new(right, mid), em * .83f,
            Environment.TickCount64 < copiedUntil ? "已复制 /windowfix" : "复制主窗口命令 · /windowfix"))
        {
            ImGui.SetClipboardText("/windowfix");
            copiedUntil = Environment.TickCount64 + 2500;
        }
        var player = Player;
        var status = player.FooterText(ShowCharacterName);
        if (!wide) status += "    ·    v" + DisplayVersion;
        Icon(Glyph.Eye, new(pos.X + pad + .42f * em, mid), .9f * em, Muted);
        var text = new Vector2(pos.X + pad + 1.42f * em, mid);
        var end = new Vector2(right - em, pos.Y + height);
        Label(text, status, Text, end.X - text.X);
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, end))
            ImGui.SetTooltip(player.LoggedIn ? player.ProfileTooltip(ShowCharacterName) + "\nv" + DisplayVersion : status);
    }

    private static bool PointerOverItem() => ImGui.IsItemHovered() &&
        ImGui.IsMouseHoveringRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax());

    private static bool Tool(Glyph glyph, Vector2 center, float em, string hint, bool active = false)
    {
        var hit = HitAt("##" + glyph, center - new Vector2(.87f * em), new Vector2(1.74f * em));
        var hovered = PointerOverItem();
        var hover = hovered || ImGui.IsItemFocused();
        if (hovered) ImGui.SetTooltip(hint);
        if (hover || active)
            ImGui.GetWindowDrawList().AddRectFilled(center - new Vector2(.83f * em), center + new Vector2(.83f * em),
                active ? UiPaint.Pack(ToolboxUi.Selected) : Light, .21f * em);
        Icon(glyph, center, em * 1.08f, active ? Ice : hover ? White : Text);
        return hit;
    }

    private enum Glyph { Travel, Close, Clear, Star, Gear, Book, Search, Copy, Eye, Back }

    private static void Icon(Glyph glyph, Vector2 center, float size, uint color)
    {
        var d = ImGui.GetWindowDrawList();
        var stroke = Math.Max(1.15f, size * .078f);
        var unit = size / 24;
        Vector2 P(float x, float y) => center + new Vector2(x - 12, y - 12) * unit;
        void L(float x, float y, float a, float b) => d.AddLine(P(x, y), P(a, b), color, stroke);
        void Ring(float radius) => d.AddCircle(center, unit * radius, color, 24, stroke);
        void Rect(float x, float y, float a, float b) => d.AddRect(P(x, y), P(a, b), color, unit * 1.6f, ImDrawFlags.None, stroke);
        void Radial(int count, Func<int, float> radius)
        {
            for (var i = 0; i < count; ++i)
            {
                var angle = i * MathF.Tau / count;
                d.PathLineTo(center + new Vector2(MathF.Sin(angle), -MathF.Cos(angle)) * radius(i) * unit);
            }
            d.PathStroke(color, ImDrawFlags.Closed, stroke);
        }

        switch (glyph)
        {
            case Glyph.Travel:
                DrawWorldIcon(center, size, color);
                break;
            case Glyph.Close:
            case Glyph.Clear:
                L(5, 5, 19, 19); L(5, 19, 19, 5);
                break;
            case Glyph.Star:
                Radial(10, static i => i % 2 == 0 ? 11 : 5.7f);
                break;
            case Glyph.Gear:
                Radial(32, static i => i % 4 < 2 ? 10.7f : 8f); Ring(3.65f);
                break;
            case Glyph.Book:
                Rect(1, 3, 12, 20); Rect(12, 3, 23, 20); L(12, 18, 12, 22);
                break;
            case Glyph.Back:
                L(4, 12, 21, 12); L(4, 12, 12, 4); L(4, 12, 12, 20);
                break;
            case Glyph.Search:
                d.AddCircle(P(10, 10), 7.4f * unit, color, 20, stroke); L(15, 15, 22, 22);
                break;
            case Glyph.Copy:
                Rect(8, 8, 22, 22); L(3, 17, 3, 2); L(3, 2, 17, 2); L(17, 2, 17, 5); L(3, 17, 5, 17);
                break;
            case Glyph.Eye:
                d.AddBezierCubic(P(1, 12), P(7, 2), P(17, 2), P(23, 12), color, stroke);
                d.AddBezierCubic(P(1, 12), P(7, 22), P(17, 22), P(23, 12), color, stroke);
                Ring(3.5f);
                break;
        }
    }
}
