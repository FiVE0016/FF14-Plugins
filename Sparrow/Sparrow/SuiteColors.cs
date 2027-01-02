using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit.Styling;

// Each assembly compiles this source independently. The skin supplies three RGB
// swatches. Neutral surfaces, text, rules and interaction states have one owner.
internal sealed class SuiteColors
{
    private readonly Vector4 accent;
    private readonly Vector4 selected;
    private readonly Vector4 hover;
    private readonly Vector4 pressed;
    internal readonly Vector4 ToggleOn;
    internal static readonly Vector4 ToggleOff = Rgb(0x2D3139, .84f);
    private static readonly Vector4 TitleColor = Rgb(0xF7F8FC);
    private static readonly Vector4 TextColor = Rgb(0xEAEDF2, .97f);
    private static readonly Vector4 MutedColor = Rgb(0xB8C0CA, .95f);
    private static readonly Vector4 RuleColor = Rgb(0x4F5460, 171 / 255f);
    private static readonly Vector4 PanelColor = Rgb(0x090A0D, .84f);
    private static readonly Vector4 BaseColor = Rgb(0x030405, .70f);
    private static readonly Vector4 InputColor = Rgb(0x1A1C21, .89f);
    private static readonly Vector4 ButtonColor = Rgb(0x24262E, .79f);
    private static readonly Vector4 HeaderColor = Rgb(0x0E1013, .25f);

    // Use the original brand accent for small marks. Larger fills are tuned
    // separately to relative luminance ~.036 (selection) and ~.218 (switch).
    internal SuiteColors(uint accentRgb, uint selectionRgb, uint switchRgb)
    {
        accent = Rgb(accentRgb, .98f);
        selected = Rgb(selectionRgb, .87f);
        hover = Vector4.Lerp(ButtonColor, selected, .52f) with { W = .76f };
        pressed = Vector4.Lerp(selected, TextColor, .14f) with { W = .95f };
        ToggleOn = Rgb(switchRgb, .97f);
    }

    private static Vector4 Rgb(uint rgb, float alpha = 1) =>
        new((rgb >> 16) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, alpha);

    [ThreadStatic] private static float scale;
    private static float Scaled(float alpha) => scale == 0 ? alpha : Math.Min(.965f, alpha * scale);
    internal static Vector4 Background(Vector4 color) => color with { W = Scaled(color.W) };
    internal static uint Backdrop(uint color) => (color & 0x00ffffffu) |
        ((uint)MathF.Round(255 * Scaled((color >> 24) / 255f)) << 24);

    // Resolve a saved RGBA after scaling the fallback. In particular, alpha
    // zero is a real choice. Borders do not inherit window transparency.
    internal static Vector4 Rail => UiPaint.Color(UiPart.Rail, Background(BaseColor with { W = .91f }));
    internal static Vector4 Panel => UiPaint.Color(UiPart.Panel, Background(PanelColor));
    internal static Vector4 Muted => UiPaint.Color(UiPart.Muted, MutedColor);
    internal static Vector4 Title => UiPaint.Color(UiPart.Title, TitleColor);
    internal static uint TitleInk => UiPaint.Pack(Title);
    internal static uint TextInk => UiPaint.Pack(UiPaint.Color(UiPart.Text, TextColor));
    internal static uint MutedInk => UiPaint.Pack(Muted);
    internal static uint Rule => UiPaint.Pack(UiPaint.Color(UiPart.Border, RuleColor));
    internal static uint Header => UiPaint.Pack(UiPaint.Color(UiPart.Header, Background(HeaderColor)));
    internal static uint Input => UiPaint.Pack(UiPaint.Color(UiPart.Input, Background(InputColor)));
    internal static uint Button => UiPaint.Pack(UiPaint.Color(UiPart.Button, Background(ButtonColor)));
    internal Vector4 Accent => UiPaint.Color(UiPart.Accent, accent);
    internal Vector4 Selected => UiPaint.Color(UiPart.Selected, Background(selected));
    internal uint SelectedInk => UiPaint.Pack(Selected);
    internal uint HoverInk => UiPaint.Pack(UiPaint.Color(UiPart.Hover, Hover));
    internal uint PressedInk => UiPaint.Pack(UiPaint.Color(UiPart.Pressed, pressed));
    private Vector4 Hover => hover with { W = Math.Max(.4f, Scaled(hover.W)) };

    internal uint ControlFill(bool active, bool hovered, uint idle = 0) =>
        hovered && ImGui.IsItemActive() ? PressedInk : active ? SelectedInk : hovered ? HoverInk : idle;

    internal Vector4 Tint(ImGuiCol slot) => slot switch
    {
        ImGuiCol.WindowBg => scale == 0 ? BaseColor with { W = .95f } : Background(BaseColor),
        ImGuiCol.ChildBg => Background(PanelColor),
        ImGuiCol.PopupBg => Rgb(0x0E1013, Math.Max(.63f, Scaled(.96f))),
        ImGuiCol.TitleBg or ImGuiCol.TitleBgCollapsed or ImGuiCol.MenuBarBg => Background(HeaderColor),
        ImGuiCol.TitleBgActive => Background(Rgb(0x0E1013, .94f)),
        ImGuiCol.DockingEmptyBg or ImGuiCol.ScrollbarBg => Background(Rgb(0x040506, .45f)),
        ImGuiCol.Border or ImGuiCol.Separator or ImGuiCol.TableBorderStrong => RuleColor,
        ImGuiCol.TableBorderLight => RuleColor with { W = .34f },
        ImGuiCol.BorderShadow => Vector4.Zero,
        ImGuiCol.FrameBg => Background(InputColor),
        ImGuiCol.Button or ImGuiCol.Header or ImGuiCol.Tab or ImGuiCol.TabUnfocused => Background(ButtonColor),
        ImGuiCol.ButtonHovered or ImGuiCol.HeaderHovered or ImGuiCol.FrameBgHovered or ImGuiCol.TabHovered => Hover,
        ImGuiCol.ButtonActive or ImGuiCol.HeaderActive or ImGuiCol.FrameBgActive => pressed,
        ImGuiCol.TabActive or ImGuiCol.TabUnfocusedActive => Background(selected),
        ImGuiCol.TableHeaderBg => Background(Rgb(0x1B1D24, .81f)),
        ImGuiCol.TableRowBg => Background(Rgb(0x050608, .16f)),
        ImGuiCol.TableRowBgAlt => Background(Rgb(0x24262E, .23f)),
        ImGuiCol.ResizeGrip or ImGuiCol.ScrollbarGrab => Rgb(0x4A4F59, .65f),
        ImGuiCol.ResizeGripHovered or ImGuiCol.ScrollbarGrabHovered or ImGuiCol.SeparatorHovered =>
            Rgb(0x777F90, .8f),
        ImGuiCol.ResizeGripActive or ImGuiCol.ScrollbarGrabActive or ImGuiCol.SeparatorActive =>
            Rgb(0xA2ACBC, .92f),
        ImGuiCol.SliderGrab => ToggleOn,
        ImGuiCol.SliderGrabActive or ImGuiCol.CheckMark or ImGuiCol.NavHighlight or ImGuiCol.DragDropTarget
            or ImGuiCol.PlotHistogramHovered or ImGuiCol.PlotLinesHovered => accent,
        ImGuiCol.TextSelectedBg or ImGuiCol.DockingPreview => selected with { W = .85f },
        ImGuiCol.ModalWindowDimBg or ImGuiCol.NavWindowingDimBg => Rgb(0x020408, .48f),
        ImGuiCol.NavWindowingHighlight or ImGuiCol.PlotHistogram or ImGuiCol.PlotLines => accent with { W = .77f },
        ImGuiCol.TextDisabled => MutedColor,
        _ => TextColor,
    };

    internal readonly struct Palette : IDisposable
    {
        private readonly float previous;
        internal Palette(SuiteColors colors, int transparency = 5)
        {
            previous = scale;
            scale = (100 - Math.Clamp(transparency, 5, 85)) / 70f;
            UiPaint.Sample(UiPart.ToggleOn, colors.ToggleOn);
            UiPaint.Sample(UiPart.ToggleOff, ToggleOff);
            UiPaint.Sample(UiPart.Knob, new(.99f, .99f, 1f, .98f));
            UiPaint.Sample(UiPart.Selected, Background(colors.selected));
            UiPaint.Sample(UiPart.Header, Background(HeaderColor));
            UiPaint.Sample(UiPart.Panel, Background(PanelColor));
            for (var i = 0; i < (int)ImGuiCol.Count; ++i)
            {
                var key = (ImGuiCol)i;
                ImGui.PushStyleColor(key, UiPaint.Tint(key, colors.Tint(key)));
            }
        }

        public void Dispose()
        {
            ImGui.PopStyleColor((int)ImGuiCol.Count);
            scale = previous;
        }
    }
}
