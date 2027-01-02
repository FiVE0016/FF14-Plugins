using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    // Use a single scrolling surface. Inline help and search jumps still refer
    // to the page, even when its sections sit side by side.
    private static void CombatPair<T>(string id, T context, Action<T> left, Action<T> right)
    {
        var em = ImGui.GetFontSize();
        var spacing = ImGui.GetStyle().ItemSpacing;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(spacing.X, Math.Max(spacing.Y, em * .52f)));
        try
        {
            if (ImGui.GetContentRegionAvail().X < 43 * em)
            {
                left(context);
                ImGui.Spacing();
                right(context);
                return;
            }

            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(.9f * em, .28f * em));
            try
            {
                if (!ImGui.BeginTable(id, 2, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings |
                        ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.NoPadOuterX)) return;
                try
                {
                    ImGui.TableNextColumn();
                    left(context);
                    ImGui.TableNextColumn();
                    right(context);
                }
                finally { ImGui.EndTable(); }
            }
            finally { ImGui.PopStyleVar(); }
        }
        finally { ImGui.PopStyleVar(); }
    }

    private static void CombatSection(string title)
    {
        var em = ImGui.GetFontSize();
        var start = ImGui.GetCursorScreenPos();
        var room = ImGui.GetContentRegionAvail().X;
        var draw = ImGui.GetWindowDrawList();
        var accent = ToolboxUi.Accent;
        draw.AddRectFilled(start + new Vector2(0, .14f * em), start + new Vector2(.18f * em, 1.04f * em),
            ImGui.GetColorU32(accent), .05f * em);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + .66f * em);
        ImGui.PushStyleColor(ImGuiCol.Text, UiPaint.Color(UiPart.Title,
            Vector4.Lerp(ImGui.GetStyle().Colors[(int)ImGuiCol.Text], accent, .22f)));
        try { DrawPvpText(title); }
        finally { ImGui.PopStyleColor(); }
        var end = ImGui.GetItemRectMax().X + .7f * em;
        var y = start.Y + .56f * em;
        if (start.X + room > end)
            draw.AddLine(new(end, y), new(start.X + room, y), ImGui.GetColorU32(ImGuiCol.Separator));
        ImGui.Dummy(new Vector2(0, .04f * em));
    }

    private static void CombatNote(string text)
    {
        var colors = ImGui.GetStyle().Colors;
        ImGui.PushStyleColor(ImGuiCol.Text, UiPaint.Color(UiPart.Muted,
            Vector4.Lerp(colors[(int)ImGuiCol.Text], colors[(int)ImGuiCol.TextDisabled], .55f)));
        try { DrawPvpText(text); }
        finally { ImGui.PopStyleColor(); }
    }
}
