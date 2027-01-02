using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using LocalToolkit.Styling;

namespace LocalToolkit;

internal sealed partial class DredgenWindow
{
    private void DrawThemePicker()
    {
        ToolboxUi.Section("DREDGEN   ·   界面主题");
        var em = ImGui.GetFontSize();
        var size = new Vector2(Math.Max(8.0f * em, ImGui.CalcTextSize(DredgenTheme.At(DredgenTheme.Crucible).Name).X + em), 5.5f * em);
        var draw = ImGui.GetWindowDrawList();
        for (var i = DredgenTheme.Den; i <= DredgenTheme.Gambit; ++i)
        {
            if (i != DredgenTheme.Den) ImGui.SameLine();
            var start = ImGui.GetCursorScreenPos();
            var end = start + size;
            var style = DredgenTheme.At(i);
            var active = preferences.Current.InterfaceTheme == i;
            if (Hit("##theme" + i, start, size) && !active)
            {
                var chosen = i;
                Save(c => c.InterfaceTheme = chosen);
            }
            var hovered = PointerOverItem();
            var hover = hovered || (ImGui.IsItemFocused() && !ImGui.GetCurrentContext().NavDisableHighlight);
            if (hovered) ImGui.SetTooltip(style.Name + "  ·  " + style.Legend);
            // Preview each saved theme without adding other themes' samples
            // to the active editor. Keep the labels readable even if hidden in the live UI.
            var saved = preferences.Current.UiColors;
            uint Preview(UiPart part, ImGuiCol slot) =>
                saved.GetValueOrDefault(UiPaint.Key(i, part), UiPaint.Pack(style.Colors.Tint(slot)));
            var edge = Preview(UiPart.Accent, ImGuiCol.CheckMark);
            draw.AddRectFilled(start, end, Preview(UiPart.Window, ImGuiCol.WindowBg), .2f * em);
            Pattern(i, start + new Vector2(2), end - new Vector2(2, 1.76f * em), saved);
            var fill = active ? Preview(UiPart.Selected, ImGuiCol.TabActive) :
                hover ? Preview(UiPart.Hover, ImGuiCol.ButtonHovered) : Preview(UiPart.Panel, ImGuiCol.ChildBg);
            draw.AddRectFilled(new(start.X + 2, end.Y - 1.76f * em), end - new Vector2(2), fill);
            Text(new(start.X + size.X * .5f, end.Y - .92f * em), style.Name, Preview(UiPart.Text, ImGuiCol.Text), center: true);
            draw.AddRect(start, end, active || hover ? edge : Preview(UiPart.Border, ImGuiCol.Border), .2f * em);
            if (active)
                draw.AddRectFilled(new(start.X + 2, end.Y - 3), new(end.X - 2, end.Y), edge);
        }
        ImGui.Spacing();
    }

    private long nextDirectorLoad;

    // The rail, compact toolbar, heading and each preview share the same artwork.
    // Keep a distinct, readable symbol while a texture loads or if it is unavailable.
    private void Brand(int theme, Vector2 center, float size, uint tint)
    {
        if (size < 1 || (tint >> 24) == 0) return;
        if (TryDrawBadge(theme, center, size, tint)) return;
        var glyph = theme switch
        {
            DredgenTheme.Crucible => Glyph.Flame,
            DredgenTheme.Gambit => Glyph.Target,
            _ => Glyph.Swords,
        };
        var color = (DredgenTheme.Ink(DredgenTheme.At(theme).Accent) & 0x00ffffff) | (tint & 0xff000000);
        Icon(glyph, center, size * .68f, color);
    }

    // Two 100 x 100 tiles sampled without scaling from the Director artwork.
    // Keep the original half-pixel positions and crop the connecting rule below.
    private static Vector2? DirectorOrigin(int theme, int width, int height) => (theme, width, height) switch
    {
        (DredgenTheme.Crucible, 200, 100) => new(2, 1.5f),
        (DredgenTheme.Gambit, 200, 100) => new(101.5f, 1.5f),
        _ => null,
    };

    private bool TryDrawBadge(int theme, Vector2 center, float size, uint tint)
    {
        var wolf = theme == DredgenTheme.Den;
        ref var retry = ref (wolf ? ref nextIconLoad : ref nextDirectorLoad);
        if (textures == null || Environment.TickCount64 < retry)
            return false;
        try
        {
            var image = textures.GetFromManifestResource(typeof(DredgenWindow).Assembly,
                wolf ? "Dredgen.Art.Wolf.png" : "Dredgen.Art.Director.png");
            if (image.GetWrapOrDefault() is not { } texture) return false;
            var draw = ImGui.GetWindowDrawList();
            var edge = MathF.Round(size);
            var origin = DredgenTheme.Snap(center - new Vector2(edge * .5f));
            if (wolf)
            {
                draw.AddImage(texture.Handle, origin, origin + new Vector2(edge), Vector2.Zero, Vector2.One, tint);
                return true;
            }

            if (DirectorOrigin(theme, texture.Width, texture.Height) is not { } offset) return false;
            var dimensions = new Vector2(texture.Width, texture.Height);
            var unit = edge / 96f;
            // Three adjacent trapezoids follow the sides of each hexagon.
            void Band(float x0, float y0, float x1, float y1)
            {
                var a = new Vector2(x0, y0);
                var b = new Vector2(96 - x0, y0);
                var c = new Vector2(96 - x1, y1);
                var e = new Vector2(x1, y1);
                draw.AddImageQuad(texture.Handle, origin + a * unit, origin + b * unit,
                    origin + c * unit, origin + e * unit, (offset + a) / dimensions, (offset + b) / dimensions,
                    (offset + c) / dimensions, (offset + e) / dimensions, tint);
            }
            Band(29, 0, .8f, 20);
            Band(.8f, 20, .8f, 76);
            Band(.8f, 76, 29, 96);
            return true;
        }
        catch (Exception ex)
        {
            retry = Environment.TickCount64 + 10000;
            log?.Warning("界面徽记加载失败，{Error}", DiagnosticPrivacy.Error(ex));
            return false;
        }
    }

    private void Pattern(int theme, Vector2 a, Vector2 b, Dictionary<string, uint>? preview = null)
    {
        var draw = ImGui.GetWindowDrawList();
        var style = DredgenTheme.At(theme);
        float w = b.X - a.X, h = b.Y - a.Y;
        if (w < 1 || h < 1) return;
        var small = preview != null;
        var mid = new Vector2(small ? (a.X + b.X) * .5f : b.X - Math.Min(w * .43f, h * 1.5f), a.Y + h * .5f);
        float diameter = Math.Min(w * .82f, h * (small ? .92f : .90f));
        uint tone = small
            ? preview!.GetValueOrDefault(UiPaint.Key(theme, UiPart.Decoration), DredgenTheme.Ink(style.Accent))
            : UiPaint.Ink(UiPart.Decoration, DredgenTheme.Ink(style.Accent));
        if ((tone >> 24) == 0) return;
        uint Band(float opacity) => (tone & 0xffffffu) | (uint)MathF.Round((tone >> 24) * opacity) << 24;
        draw.PushClipRect(a, b, true);
        try
        {
            float x = mid.X, y = mid.Y;
            float spacing = diameter * .49f;
            // A translucent header must show through the artwork unchanged.
            // Fade the line vertices themselves, never a second header layer.
            var first = draw.VtxBuffer.Size;
            draw.AddRectFilledMultiColor(a, b, Band(0), Band(.075f), Band(.065f), Band(0));
            var accent = Band(.45f);
            var faint = Band(.18f);
            var fadeWidth = Math.Min(w * .38f, h * 3f);
            if (theme == DredgenTheme.Den)
            {
                Span<Vector2> p = stackalloc Vector2[ContourSamples];
                for (int j = 0; j < Contours.Length; j += small ? 2 : 1)
                {
                    for (int i = 0; i < ContourSamples; i++) p[i] = new(a.X + w * i / (ContourSamples - 1), a.Y + h * Contours[j][i]);
                    draw.AddPolyline(ref p[0], p.Length, j % 4 == 0 ? accent : faint, ImDrawFlags.None, 1f);
                }
                draw.AddCircleFilled(mid, diameter * .47f, DredgenTheme.Ink(0x030405, 216 * (tone >> 24) / 255), 48);
            }
            else
            {
                // Faint angular wing bands for the Crucible. Woven orbit lines for Gambit.
                Span<Vector2> wave = stackalloc Vector2[49];
                // Long straight rules also need intermediate alpha samples.
                void Rule(Vector2 from, Vector2 to, uint ink)
                {
                    if (small || Math.Min(from.X, to.X) >= a.X + fadeWidth)
                    {
                        draw.AddLine(from, to, ink);
                        return;
                    }
                    Span<Vector2> points = stackalloc Vector2[17];
                    for (var i = 0; i < points.Length; i++)
                        points[i] = Vector2.Lerp(from, to, i / (points.Length - 1f));
                    draw.AddPolyline(ref points[0], points.Length, ink, ImDrawFlags.None, 1f);
                }
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    float tip = x + sign * spacing;
                    var side = sign < 0 ? a.X : b.X;
                    float length = MathF.Abs(side - tip);
                    if (length <= 1) continue;
                    for (int k = -3; k <= 3; k++)
                    {
                        if (k == 0) continue;
                        var dir = Math.Sign(k);
                        var start = new Vector2(tip - MathF.Abs(k) * .02f * h * sign, y + k * h * .075f);
                        if (theme == DredgenTheme.Crucible)
                        {
                            float lift = h * (.16f + .052f * MathF.Abs(k));
                            float reach = Math.Min(length, lift * 1.7f);
                            var corner = start + new Vector2(sign * reach, dir * reach * .58f);
                            draw.AddLine(start, corner, Math.Abs(k) == 1 ? accent : faint, 1.3f);
                            Rule(corner, new(side, corner.Y), faint);
                            if (length > h * 1.4f)
                                Rule(new(tip + sign * (h * .6f + reach), corner.Y), new(tip + sign * (h * 1.4f + reach), corner.Y), accent);
                        }
                        else
                        {
                            wave[0] = start;
                            for (int j = 1; j <= 48; j++)
                            {
                                float u = j * length / 48;
                                var angle = u / h * 3.65f;
                                wave[j] = new(tip + sign * u, y + h * dir * (MathF.Abs(k) * .075f * MathF.Cos(angle) + .19f * MathF.Sin(angle)));
                            }
                            draw.AddPolyline(ref wave[0], wave.Length, Math.Abs(k) == 1 ? accent : faint, ImDrawFlags.None, 1f);
                        }
                    }
                    Rule(new(tip, y), new(side, y), Band(.63f));
                    if (length > h * .75f)
                    {
                        var center = new Vector2(tip + sign * .5f * h, y);
                        draw.AddCircleFilled(center, 1.8f, Band(.88f), 8);
                        draw.AddCircle(center, 4.5f, Band(.28f), 16);
                    }
                }
            }
            if (!small) GuideArt.FadeLeft(draw, first, a.X, fadeWidth);
            Brand(theme, mid, diameter, (tone & 0xff000000) | 0x00ffffff);
        }
        finally { draw.PopClipRect(); }
    }
}
