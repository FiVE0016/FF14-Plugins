using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static class DredgenTheme
{
    // RGB values are kept in their usual notation here. Convert only at the
    // ImGui boundary. Tactical colors are player settings, never skin colors.
    internal readonly record struct Style(string Name, string Legend, uint Base, uint Panel, uint Raised,
        uint Border, uint Text, uint Secondary, uint Muted, uint Accent, uint Highlight, uint Pressed, uint Hover);

    internal const int Den = 0, Crucible = 1, Gambit = 2;
    private static readonly Style[] Styles =
    [
        new("狼狱", "THE WOLVES' DEN", 0x030405, 0x090A0D, 0x191B20, 0x54545F, 0xF7F8FC, 0xD8D9E1,
            0xB9BAC8, 0xFF364A, 0xF0B8BB, 0x660B13, 0x541821),
        new("熔炉竞技场", "CRUCIBLE", 0x060404, 0x0E0B0A, 0x211B19, 0x874437, 0xFFF2E3, 0xF7D6C6,
            0xDBB4A4, 0xFF5945, 0xFFBF6A, 0x801D16, 0x5A1D15),
        new("智谋", "GAMBIT", 0x030504, 0x090D0B, 0x18211E, 0x38655B, 0xEDFFF8, 0xC7EDE1,
            0xA3CFC1, 0x57E7A0, 0xD1ECA0, 0x12513D, 0x103C32),
    ];

    [ThreadStatic] private static int current;
    internal static int Normalize(int value) => value is >= Den and <= Gambit ? value : Den;
    internal static int Current => current;
    internal static Style At(int index) => Styles[Normalize(index)];
    internal static Style Active => Styles[current];

    internal readonly struct Scope : IDisposable
    {
        private readonly int previous;
        internal Scope(int index)
        {
            previous = current;
            current = Normalize(index);
        }
        public void Dispose() => current = previous;
    }

    internal static Vector2 Snap(Vector2 point) => new(MathF.Round(point.X), MathF.Round(point.Y));

    // Keep text on the current atlas at its actual raster size, including
    // when the game window's global scaling factor is fractional.
    internal static void Label(ImDrawListPtr draw, Vector2 point, uint ink, string text) =>
        draw.AddText(Snap(point), ink, text);

    internal static uint Ink(uint rgb, uint alpha = 255) =>
        (alpha << 24) | ((rgb & 255) << 16) | (rgb & 0xFF00) | (rgb >> 16);

    private static Vector4 Color(uint rgb, float alpha = 1f) =>
        new((rgb >> 16) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, alpha);

    internal static Vector4 Accent => Color(Active.Accent, .98f);
    internal static Vector4 Selected => Color(Active.Pressed, .73f);
    internal static Vector4 Rail => Color(Active.Base, .86f);
    internal static Vector4 Surface => Color(Active.Panel, .77f);

    // ToolboxUi.Palette applies the player's transparency setting.
    internal static Vector4 Tint(ImGuiCol key)
    {
        var s = Active;
        return key switch
        {
            ImGuiCol.WindowBg => Color(s.Base, .94f),
            ImGuiCol.ChildBg => Color(s.Panel, .43f),
            ImGuiCol.PopupBg => Color(s.Panel, .96f),
            ImGuiCol.TitleBg or ImGuiCol.TitleBgCollapsed or ImGuiCol.MenuBarBg => Color(s.Panel, .92f),
            ImGuiCol.TitleBgActive => Color(s.Raised, .94f),
            ImGuiCol.DockingEmptyBg or ImGuiCol.ScrollbarBg => Color(s.Base, .39f),
            ImGuiCol.Border or ImGuiCol.Separator or ImGuiCol.TableBorderStrong => Color(s.Border, .63f),
            ImGuiCol.TableBorderLight => Color(s.Border, .43f),
            ImGuiCol.BorderShadow => Color(s.Base, .15f),
            ImGuiCol.FrameBg => Color(s.Raised, .78f),
            ImGuiCol.Button or ImGuiCol.Header or ImGuiCol.Tab or ImGuiCol.TabUnfocused => Color(s.Raised, .89f),
            ImGuiCol.ButtonHovered or ImGuiCol.HeaderHovered or ImGuiCol.FrameBgHovered or ImGuiCol.TabHovered
                => Color(s.Hover, .77f),
            ImGuiCol.ButtonActive or ImGuiCol.HeaderActive or ImGuiCol.FrameBgActive
                or ImGuiCol.TabActive or ImGuiCol.TabUnfocusedActive => ToolboxUi.Background(Selected),
            ImGuiCol.TableHeaderBg => Color(s.Raised, .82f),
            ImGuiCol.TableRowBg => Color(s.Panel, .20f),
            ImGuiCol.TableRowBgAlt => Color(s.Raised, .31f),
            ImGuiCol.ResizeGrip or ImGuiCol.ScrollbarGrab => Color(s.Border, .78f),
            ImGuiCol.ResizeGripHovered or ImGuiCol.ScrollbarGrabHovered or ImGuiCol.SeparatorHovered
                => Color(s.Accent, .72f),
            ImGuiCol.ResizeGripActive or ImGuiCol.ScrollbarGrabActive or ImGuiCol.SeparatorActive
                or ImGuiCol.SliderGrab => Color(s.Accent, .94f),
            ImGuiCol.SliderGrabActive or ImGuiCol.CheckMark or ImGuiCol.NavHighlight or ImGuiCol.DragDropTarget
                or ImGuiCol.PlotHistogramHovered or ImGuiCol.PlotLinesHovered => Accent,
            ImGuiCol.TextSelectedBg or ImGuiCol.DockingPreview => Color(s.Pressed, .91f),
            ImGuiCol.ModalWindowDimBg or ImGuiCol.NavWindowingDimBg => Color(s.Base, .55f),
            ImGuiCol.NavWindowingHighlight or ImGuiCol.PlotHistogram or ImGuiCol.PlotLines => Color(s.Highlight),
            ImGuiCol.TextDisabled => Color(s.Muted),
            _ => Color(s.Text),
        };
    }
}
