using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

// All AETHER GHOST settings headers are registered once. Adding a section does
// not require a separate list of sorted names or an edit to the page renderer.
internal sealed class ToolSections(bool combat = false)
{
    internal sealed record Section(string Title, Action Body, Func<bool>? Visible, Func<bool>? Expanded,
        Func<bool>? Reveal);

    private readonly List<Section> entries = [];
    private bool sorted;

    internal void Add(string title, Action body, Func<bool>? visible = null, Func<bool>? expanded = null,
        Func<bool>? reveal = null)
    {
        entries.Add(new(title, body, visible, expanded, reveal));
        sorted = false;
    }

    internal void Draw()
    {
        if (!sorted)
        {
            entries.Sort(static (a, b) => PinyinOrder.Compare(a.Title, b.Title));
            sorted = true;
        }
        // The host selects one detail pane. Independent lists such as translation groups keep their own headers.
        if (ToolboxUi.Directory is { } directory)
        {
            directory(entries, combat);
            return;
        }
        foreach (var section in entries)
        {
            if (section.Visible?.Invoke() == false) continue;
            if (section.Reveal?.Invoke() == true) ImGui.SetNextItemOpen(true, ImGuiCond.Always);
            var flags = section.Expanded?.Invoke() == true ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
            if (ToolboxUi.Header(section.Title, flags))
                section.Body();
        }
    }
}
