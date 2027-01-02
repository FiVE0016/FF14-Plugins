using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace LocalToolkit;

internal sealed partial class DredgenWindow
{
    private static DredgenTheme.Style Skin => DredgenTheme.Active;
    private static uint Heading => UiPaint.Ink(UiPart.Title, DredgenTheme.Ink(Skin.Text));
    private static uint White => UiPaint.Ink(UiPart.Text, DredgenTheme.Ink(Skin.Text));
    private static uint Soft => UiPaint.Ink(UiPart.Text, DredgenTheme.Ink(Skin.Secondary));
    private static uint Muted => UiPaint.Ink(UiPart.Muted, DredgenTheme.Ink(Skin.Muted));
    private static uint Accent => UiPaint.Ink(UiPart.Accent, DredgenTheme.Ink(Skin.Accent));
    private static uint Line => Surface(UiPart.Border, Skin.Border, 178);
    private static uint Surface(UiPart part, uint rgb, uint alpha) =>
        UiPaint.Ink(part, ToolboxUi.Backdrop(DredgenTheme.Ink(rgb, alpha)));

    private static void Text(Vector2 p, string label, uint color, bool center = false)
    {
        var extent = ImGui.CalcTextSize(label);
        if (center) p.X -= extent.X * .5f;
        p.Y -= extent.Y * .5f;
        DredgenTheme.Label(ImGui.GetWindowDrawList(), p, color, label);
    }

    private void DrawHeading(Vector2 start, float width, float height, float pad, float em)
    {
        var draw = ImGui.GetWindowDrawList();
        var (_, _, _, name, subtitle) = Navigation[(int)(view == View.Manual
            ? MaintenancePanel.PvpPage.Manual : MaintenancePanel.ActivePage)];
        if (!string.IsNullOrWhiteSpace(search)) (name, subtitle) = ("搜索结果", "按功能、技能或命令查找");
        else if (view == View.Guide) (name, subtitle) = (GuideTitle, "循环设置、手动操作与战斗记录");
        else if (view == View.Favorites) (name, subtitle) = ("我的收藏", "常用功能与设置");
        var end = start + new Vector2(width, height);
        var text = start + new Vector2(pad + .65f * em, .5f * height);
        var left = text.X + ImGui.CalcTextSize(name).X + 1.28f * em;
        var subWidth = ImGui.CalcTextSize(subtitle).X;
        var showSub = left + subWidth <= end.X - pad;
        var patternX = Math.Max(left + (showSub ? subWidth : 0) + em, start.X + width * .55f);
        draw.PushClipRect(start, end, true);
        try
        {
            draw.AddRectFilled(start, end, Surface(UiPart.Header, Skin.Panel, 150));
            if (end.X - patternX >= 3 * em)
                Pattern(DredgenTheme.Current, new(patternX, start.Y), end);
            draw.AddRectFilled(new(start.X + pad, text.Y - .5f * em),
                new(start.X + pad + .17f * em, text.Y + .5f * em), Accent);
            Text(text, name, Heading);
            if (showSub)
            {
                draw.AddCircleFilled(new(left - .62f * em, text.Y), .085f * em, Accent, 8);
                Text(new(left, text.Y), subtitle, Muted);
            }
        }
        finally { draw.PopClipRect(); }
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

    // A native button keeps keyboard and controller focus while the draw list supplies the artwork.
    private static bool Hit(string id, Vector2 pos, Vector2 size)
    {
        ImGui.SetCursorScreenPos(pos);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Vector4.Zero);
        try { return ImGui.Button(id, size); }
        finally { ImGui.PopStyleColor(3); }
    }

    // Popup focus starts on the first card. Keep its navigation highlight,
    // but never anchor that card's help to a pointer over another setting.
    private static bool PointerOverItem() => ImGui.IsItemHovered() &&
        ImGui.IsMouseHoveringRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax());

    private static bool Tool(Glyph glyph, Vector2 center, float em, string hint, bool active = false)
    {
        var hit = Hit("##" + glyph, center - new Vector2(.87f * em), new Vector2(1.74f * em));
        var hovered = PointerOverItem();
        var hover = hovered || ImGui.IsItemFocused();
        if (hovered) ImGui.SetTooltip(hint);
        if (hover || active)
            ImGui.GetWindowDrawList().AddRectFilled(center - new Vector2(.83f * em), center + new Vector2(.83f * em),
                Surface(active ? UiPart.Selected : UiPart.Hover, active ? Skin.Pressed : Skin.Raised, 176), .21f * em);
        Icon(glyph, center, em * 1.08f, active ? Accent : hover ? White : Soft);
        return hit;
    }

    private enum Glyph { Swords, Target, Shield, Radar, Chart, Map, Window, Close, Clear,
        Star, Gear, Book, Flame, Heal, Search, Copy, Eye, Keys, Back }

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
            case Glyph.Swords:
                for (var sign = -1; sign <= 1; sign += 2)
                {
                    float X(float x) => 12 + (x - 12) * sign;
                    L(X(2), 2, X(6), 3); L(X(2), 2, X(3), 6);
                    L(X(3), 6, X(16), 19); L(X(6), 3, X(19), 16);
                    L(X(14), 21, X(21), 14); L(X(18), 18, X(22), 22);
                }
                break;
            case Glyph.Target:
                Ring(10); L(12, 0, 12, 7); L(12, 17, 12, 24); L(0, 12, 7, 12); L(17, 12, 24, 12);
                break;
            case Glyph.Shield:
                L(3, 5, 12, 1); L(12, 1, 21, 5); L(3, 5, 3, 12); L(21, 5, 21, 12);
                d.AddBezierCubic(P(3, 12), P(3, 18), P(7, 21), P(12, 23), color, stroke);
                d.AddBezierCubic(P(21, 12), P(21, 18), P(17, 21), P(12, 23), color, stroke);
                goto case Glyph.Heal;
            case Glyph.Heal:
                var length = glyph == Glyph.Heal ? 8 : 4;
                L(12 - length, 12, 12 + length, 12); L(12, 12 - length, 12, 12 + length);
                break;
            case Glyph.Radar:
                for (var radius = 6; radius <= 10; radius += 4)
                {
                    d.PathArcTo(center, radius * unit, -.22f, 5.18f, 22);
                    d.PathStroke(color, ImDrawFlags.None, stroke);
                }
                d.AddCircleFilled(center, unit * 2, color, 10); L(12, 12, 21, 3);
                break;
            case Glyph.Chart:
                L(4, 21, 4, 13); L(12, 21, 12, 2); L(20, 21, 20, 8);
                break;
            case Glyph.Map:
                L(2, 5, 9, 2); L(9, 2, 16, 5); L(16, 5, 22, 2);
                L(2, 22, 9, 19); L(9, 19, 16, 22); L(16, 22, 22, 19);
                L(2, 5, 2, 22); L(9, 2, 9, 19); L(16, 5, 16, 22); L(22, 2, 22, 19);
                break;
            case Glyph.Keys:
                InputSettingsPage.DrawIcon(center, size, color);
                break;
            case Glyph.Window:
                Rect(1, 2, 23, 22); L(1, 8, 23, 8); L(9, 8, 9, 22);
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
            case Glyph.Flame:
                d.AddBezierCubic(P(12, 22), P(3, 22), P(2, 15), P(6, 10), color, stroke);
                d.AddBezierCubic(P(6, 10), P(13, 20), P(7, 6), P(12, 1), color, stroke);
                d.AddBezierCubic(P(12, 1), P(12, 8), P(19, 7), P(20, 14), color, stroke);
                d.AddBezierCubic(P(20, 14), P(20, 19), P(17, 22), P(12, 22), color, stroke);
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
