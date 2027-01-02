using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace LocalToolkit;

internal static class DredgenTheme
{
    // RGB values are kept in their usual notation here. Convert only at the
    // ImGui boundary. Tactical colors are player settings, never skin colors.
    internal readonly record struct Style(string Name, string Legend, uint Accent, uint Selection, uint Badge,
        uint Switch)
    {
        internal SuiteColors Colors { get; } = new(Accent, Selection, Switch);
    }

    internal const int Den = 0, Crucible = 1, Gambit = 2;
    private static readonly Style[] Styles =
    [
        new("狼狱", "THE WOLVES' DEN", 0xFF364A, 0x6E0C14, 0x541821, 0xF23346),
        new("熔炉竞技场", "CRUCIBLE", 0xFF5945, 0x681712, 0x5A1D15, 0xE14E3D),
        new("智谋", "GAMBIT", 0x57E7A0, 0x0E3D2E, 0x103C32, 0x259173),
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

    internal static Vector4 Tint(ImGuiCol key) => Active.Colors.Tint(key);
}
