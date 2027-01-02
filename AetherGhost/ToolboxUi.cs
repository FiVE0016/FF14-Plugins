using LocalToolkit.Styling;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static class ToolboxUi
{
#if DREDGEN
    internal static SuiteColors Colors => DredgenTheme.Active.Colors;
#else
    internal static readonly SuiteColors Colors = new(0x55C0DB, 0x0B394F, 0x0B8CAA);
#endif
    internal static Vector4 Accent => Colors.Accent;
    internal static Vector4 Selected => Colors.Selected;
    internal static Vector4 Rail => SuiteColors.Rail;
    internal static Vector4 Surface => SuiteColors.Panel;
    internal static Vector4 Background(Vector4 color) => SuiteColors.Background(color);
    internal static uint Backdrop(uint color) => SuiteColors.Backdrop(color);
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
        private readonly SuiteColors.Palette palette;
        public Palette() : this(Configuration.DefaultTransparency) { }
        internal Palette(int transparency) => palette = new(Colors, transparency);
        public void Dispose() => palette.Dispose();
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

    internal static void Section(string title) =>
        SuiteUi.Section(title, Accent, SuiteColors.Rule);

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


    internal static bool Toggle(string label, ref bool value, string? id = null) =>
        SuiteUi.Toggle(label, ref value, Accent, Colors.ToggleOn, SuiteColors.ToggleOff, id);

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
