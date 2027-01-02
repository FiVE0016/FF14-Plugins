using LocalToolkit.Styling;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static class ToolboxUi
{
#if DREDGEN
    internal static Vector4 Accent => UiPaint.Color(UiPart.Accent, DredgenTheme.Accent);
    internal static Vector4 Selected => UiPaint.Color(UiPart.Selected, Background(DredgenTheme.Selected));
    internal static Vector4 Rail => UiPaint.Color(UiPart.Rail, Background(DredgenTheme.Rail));
    internal static Vector4 Surface => UiPaint.Color(UiPart.Panel, Background(DredgenTheme.Surface));
#else
    internal static Vector4 Accent => UiPaint.Color(UiPart.Accent, new(.335f, .752f, .86f, .98f));
    internal static Vector4 Selected => UiPaint.Color(UiPart.Selected, Background(new(.045f, .225f, .31f, .87f)));
    internal static Vector4 Rail => UiPaint.Color(UiPart.Rail, Background(new(.012f, .016f, .022f, .91f)));
    internal static Vector4 Surface => UiPaint.Color(UiPart.Panel, Background(new(.035f, .041f, .052f, .84f)));
#endif
    [ThreadStatic] private static float surfaceScale;

    private static float Scaled(float alpha) => surfaceScale == 0 ? alpha : Math.Min(.965f, alpha * surfaceScale);
    internal static Vector4 Background(Vector4 color) => color with { W = Scaled(color.W) };
    internal static uint Backdrop(uint color) => (color & 0x00ffffffu) |
        ((uint)MathF.Round(255 * Scaled((color >> 24) / 255f)) << 24);
    internal static Action<HelpTopic>? Favorite;
#if DREDGEN
    internal static HelpTopic? Jump;
#else
    internal static ToolLink? Jump;
    internal static Action<HelpTopic>? OpenTopic;
    internal static Action<List<ToolSections.Section>, bool>? Directory;
#endif

    // Scope all overrides to our own Begin/End. Other Dalamud windows keep
    // the player's fonts, scaling and theme, even if a panel fails to draw.
    // Also scoped to our group titles, but without changing margins or the embedded plugin's own style.
    internal readonly struct Palette : IDisposable
    {
        private readonly float previous;
        public Palette() : this(Configuration.DefaultTransparency) { }
        internal Palette(int transparency)
        {
            previous = surfaceScale;
            surfaceScale = (100 - Math.Clamp(transparency, 5, 85)) / 70f;
            UiPaint.Sample(UiPart.ToggleOn, ToggleOn);
            UiPaint.Sample(UiPart.ToggleOff, ToggleOff);
            UiPaint.Sample(UiPart.Knob, new(.99f, .99f, 1f, .98f));
            for (var i = 0; i < (int)ImGuiCol.Count; ++i)
            {
                var key = (ImGuiCol)i;
#if DREDGEN
                var tint = DredgenTheme.Tint(key);
#else
                var tint = Tint(key);
#endif
                var color = key switch
                {
                    ImGuiCol.WindowBg or ImGuiCol.ChildBg or ImGuiCol.TitleBg or ImGuiCol.TitleBgActive
                        or ImGuiCol.TitleBgCollapsed or ImGuiCol.MenuBarBg or ImGuiCol.DockingEmptyBg
                        or ImGuiCol.FrameBg or ImGuiCol.Button or ImGuiCol.Header or ImGuiCol.Tab
                        or ImGuiCol.TabUnfocused or ImGuiCol.TableHeaderBg or ImGuiCol.TableRowBg
                        or ImGuiCol.TableRowBgAlt or ImGuiCol.ScrollbarBg => Background(tint),
                    ImGuiCol.PopupBg => tint with { W = Math.Max(.63f, Scaled(tint.W)) },
                    ImGuiCol.ButtonHovered or ImGuiCol.HeaderHovered or ImGuiCol.FrameBgHovered
                        or ImGuiCol.TabHovered => tint with { W = Math.Max(.40f, Scaled(tint.W)) },
                    _ => tint,
                };
                ImGui.PushStyleColor(key, UiPaint.Tint(key, color));
            }
        }

#if !DREDGEN
        // The window, its child and a card within it blend successively. Keep nested backgrounds light on alpha.
        private static Vector4 Tint(ImGuiCol key) => key switch
        {
            ImGuiCol.WindowBg => new(.012f, .016f, .022f, .70f),
            ImGuiCol.ChildBg => new(.035f, .041f, .052f, .42f),
            ImGuiCol.PopupBg => new(.056f, .062f, .075f, .96f),
            ImGuiCol.TitleBg or ImGuiCol.TitleBgCollapsed or ImGuiCol.MenuBarBg => new(.031f, .035f, .047f, .93f),
            ImGuiCol.TitleBgActive => new(.055f, .062f, .077f, .94f),
            ImGuiCol.DockingEmptyBg or ImGuiCol.ScrollbarBg => new(.014f, .018f, .025f, .45f),
            ImGuiCol.Border or ImGuiCol.Separator or ImGuiCol.TableBorderStrong => new(.31f, .33f, .38f, .68f),
            ImGuiCol.TableBorderLight => new(.30f, .32f, .37f, .34f),
            ImGuiCol.BorderShadow => new(.004f, .009f, .023f, .16f),
            ImGuiCol.FrameBg => new(.10f, .11f, .13f, .89f),
            ImGuiCol.Button or ImGuiCol.Header or ImGuiCol.Tab or ImGuiCol.TabUnfocused => new(.14f, .15f, .18f, .79f),
            ImGuiCol.ButtonHovered or ImGuiCol.HeaderHovered or ImGuiCol.FrameBgHovered or ImGuiCol.TabHovered
                => new(.074f, .226f, .318f, .72f),
            ImGuiCol.ButtonActive or ImGuiCol.HeaderActive or ImGuiCol.FrameBgActive
                or ImGuiCol.TabActive or ImGuiCol.TabUnfocusedActive => Background(new(.045f, .225f, .31f, .87f)),
            ImGuiCol.TableHeaderBg => new(.105f, .115f, .14f, .81f),
            ImGuiCol.TableRowBg => new(.02f, .023f, .031f, .16f),
            ImGuiCol.TableRowBgAlt => new(.14f, .15f, .18f, .23f),
            ImGuiCol.ResizeGrip or ImGuiCol.ScrollbarGrab => new(.29f, .31f, .35f, .65f),
            ImGuiCol.ResizeGripHovered or ImGuiCol.ScrollbarGrabHovered or ImGuiCol.SeparatorHovered
                => new(.18f, .39f, .52f, .77f),
            ImGuiCol.ResizeGripActive or ImGuiCol.ScrollbarGrabActive or ImGuiCol.SeparatorActive
                or ImGuiCol.SliderGrab => new(.19f, .51f, .64f, .85f),
            ImGuiCol.SliderGrabActive or ImGuiCol.CheckMark or ImGuiCol.NavHighlight
                or ImGuiCol.DragDropTarget or ImGuiCol.PlotHistogramHovered or ImGuiCol.PlotLinesHovered => Accent,
            ImGuiCol.TextSelectedBg or ImGuiCol.DockingPreview => new(.085f, .32f, .47f, .58f),
            ImGuiCol.ModalWindowDimBg or ImGuiCol.NavWindowingDimBg => new(.008f, .016f, .031f, .48f),
            ImGuiCol.NavWindowingHighlight or ImGuiCol.PlotHistogram or ImGuiCol.PlotLines
                => new(.33f, .60f, .72f, .77f),
            ImGuiCol.TextDisabled => new(.72f, .745f, .79f, .95f),
            _ => new(.95f, .965f, .985f, .97f),
        };
#endif

        public void Dispose()
        {
            ImGui.PopStyleColor((int)ImGuiCol.Count);
            surfaceScale = previous;
        }
    }

    internal readonly struct Theme : IDisposable
    {
        private readonly Palette palette;
        public Theme() : this(Configuration.DefaultTransparency) { }
        internal Theme(int transparency)
        {
            palette = new Palette(transparency);
            var unit = ImGui.GetFontSize();
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, unit * .27f);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, unit * .4f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, unit * .5f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(unit * .73f));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(unit * .48f, unit * .29f));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(unit * .42f, unit * .42f));
        }
        public void Dispose()
        {
            ImGui.PopStyleVar(6);
            palette.Dispose();
        }
    }

    internal static void Section(string title)
    {
#if DREDGEN
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Accent, title);
        ImGui.Separator();
#else
        WinMan.GhostUi.SectionLine(title, true);
#endif
    }

    internal static bool Tab(string title, bool active, float width = 0)
    {
        if (active)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, Selected);
            ImGui.PushStyleColor(ImGuiCol.Text, Accent);
        }
        try { return ImGui.Button(title, new Vector2(width, 0)); }
        finally { if (active) ImGui.PopStyleColor(2); }
    }

#if DREDGEN
    private static Vector4 ToggleOn => DredgenTheme.Accent;
    private static Vector4 ToggleOff => new(.235f, .235f, .27f, .82f);
#else
    private static Vector4 ToggleOn => new(.045f, .56f, .68f, .97f);
    private static Vector4 ToggleOff => new(.17f, .19f, .22f, .8f);
#endif

    internal static bool Toggle(string label, ref bool value, string? id = null)
    {
        // Retain a native keyboard/gamepad button, with a wrapped clickable
        // label. Its visible width leaves room for the existing inline help.
        var font = ImGui.GetFontSize();
        var size = new Vector2(font * 2.08f, ImGui.GetFrameHeight());
        ImGui.PushID(id ?? label);
        ImGui.BeginGroup();
        try
        {
            var start = ImGui.GetCursorScreenPos();
            var empty = Vector4.Zero;
            ImGui.PushStyleColor(ImGuiCol.Button, empty);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, empty);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, empty);
            bool changed;
            try { changed = ImGui.Button("##toggle", size); }
            finally { ImGui.PopStyleColor(3); }
            var hover = ImGui.IsItemHovered();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.PushTextWrapPos(0);
            try { ImGui.TextUnformatted(label); }
            finally { ImGui.PopTextWrapPos(); }
            changed |= ImGui.IsItemClicked();
            hover |= ImGui.IsItemHovered();
            if (changed) value = !value;
            var draw = ImGui.GetWindowDrawList();
            float r = font * .55f, mid = start.Y + size.Y * .5f;
            var color = value ? ToggleOn : ToggleOff;
            var knob = value ? new Vector4(.99f, .99f, 1f, .98f) : new Vector4(.69f, .69f, .73f, .93f);
            color = UiPaint.Color(value ? UiPart.ToggleOn : UiPart.ToggleOff, color);
            knob = UiPaint.Color(UiPart.Knob, knob);
            if (hover) color = UiPaint.Color(UiPart.Hover, Vector4.Lerp(color, Accent, .23f) with { W = color.W });
            draw.AddRectFilled(new(start.X, mid-r), new(start.X+size.X, mid+r), ImGui.GetColorU32(color), r);
            draw.AddCircleFilled(new(start.X+(value ? size.X-r : r), mid), r * .70f, ImGui.GetColorU32(knob));
            return changed;
        }
        finally { ImGui.EndGroup(); ImGui.PopID(); }
    }

#if !DREDGEN
    internal static bool Header(string title, ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.None)
    {
        if (Jump?.Header == title) ImGui.SetNextItemOpen(true, ImGuiCond.Always);
        return ImGui.CollapsingHeader(title, flags);
    }
#endif

    internal static void Reveal(HelpTopic topic)
    {
#if DREDGEN
        if (Jump != topic) return;
#else
        if (Jump?.Topic != topic) return;
#endif
        ImGui.SetScrollHereY(.25f);
        Jump = null;
    }
}
