using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit.Styling;

// Shared source, not a service: the host may unload any companion at any time.
// Dimensions are in the current ImGui font size (including game/UI scaling).
internal static class SuiteUi
{
    internal readonly struct Style : IDisposable
    {
        internal Style(float em)
        {
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, em * .27f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, em * .18f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(.48f, .29f) * em);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(.42f * em));
            ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1f);
        }

        public void Dispose() => ImGui.PopStyleVar(7);
    }

    internal static float IconStroke(float em) => Math.Max(1.15f, em * .08424f);
    internal static Vector2 PanelPadding(float em) => new(.9f * em);
    internal static bool Wide(Vector2 full, float em) => full.X >= 46 * em && full.Y >= 26 * em;
    internal static float RailWidth(float width, float em) =>
        MathF.Round(Math.Clamp(width * .198f, 12.8f * em, 15.8f * em));

    internal readonly record struct Layout(float Inset, float Bar, float Heading, float Foot, float Bottom,
        float Width, float Row, float Slot, float FirstY, float MidY, Vector2 Content, Vector2 Area);

    // The body starts after the rail. All anchors are screen coordinates.
    internal static Layout Measure(Vector2 origin, Vector2 size, float em, bool wide)
    {
        // ImGui snaps child positions and widths separately. Round the inset once
        // so child frames, hand-drawn panels and the status rule end on the same pixel.
        var pad = MathF.Round(Math.Clamp(size.X * .027f, .7f * em, 1.7f * em));
        var row = Math.Max(ImGui.GetFrameHeight() + .72f * em, 2.36f * em);
        var bar = wide ? Math.Max(row, Math.Clamp(size.Y * .072f, 2.85f * em, 3.45f * em)) : row * 2;
        var heading = wide ? Math.Clamp(size.Y * .076f, 2.35f * em, 3.45f * em) : 0;
        var foot = FooterHeight(size.Y, em);
        var bottom = origin.Y + size.Y - foot;
        var content = origin + new Vector2(pad, bar + heading + (wide ? .12f : .58f) * em);
        var width = Math.Max(1, size.X - 2 * pad);
        var slot = Math.Clamp(size.X * .05f, 2.02f * em, 2.55f * em);
        return new(pad, bar, heading, foot, bottom, width, row, slot,
            origin.Y + bar * (wide ? .5f : .25f), origin.Y + bar * (wide ? .5f : .75f),
            content, new(width, Math.Max(1, bottom - content.Y - .58f * em)));
    }

    internal readonly record struct RailLayout(float Pad, float Brand, float Foot, float Section, float Row, bool Compact);

    internal static RailLayout Rail(float height, float em, int groups, int pages)
    {
        var compact = height < 32 * em;
        var brand = Math.Clamp(height * .117f, 2.6f * em, 5.3f * em);
        var foot = (compact ? 4.04f : 4.35f) * em;
        var section = compact ? .38f * em : Math.Clamp((height - 25 * em) * .09f, 1.24f * em, 2.14f * em);
        // Keep the common top edge and rhythm; don't stretch short menus to fill the window.
        var available = (height - brand - foot - groups * section - .6f * em) / Math.Max(1, pages);
        var row = Math.Min(available, Math.Clamp(height * .064f, 2.15f * em, 3.42f * em));
        return new(.64f * em, brand, foot, section, row, compact);
    }

    private static float FooterHeight(float height, float em) => (height < 23 * em ? 1.85f : 2.2f) * em;

    internal readonly record struct Footer(Vector2 Start, float Right, float Height, float Mid, float Em)
    {
        internal Vector2 Icon => new(Start.X + .42f * Em, Mid);
        internal Vector2 Text => new(Start.X + 1.42f * Em, Mid);
        internal float Bottom => Start.Y + Height;

        // Narrow windows keep the live status first. Append the build only when it fits in full.
        internal void Status(string text, uint ink, float limit, string? version, uint muted)
        {
            if (limit <= Text.X) return;
            var draw = ImGui.GetWindowDrawList();
            draw.PushClipRect(Start, new(limit, Bottom), true);
            try
            {
                Label(Text, text, ink);
                if (version == null) return;
                var x = Text.X + ImGui.CalcTextSize(text).X + 1.4f * Em;
                if (x + ImGui.CalcTextSize(version).X > limit) return;
                draw.AddCircleFilled(new(x - .7f * Em, Mid), Math.Max(1, .07f * Em), muted);
                Label(new(x, Mid), version, muted);
            }
            finally { draw.PopClipRect(); }
        }
    }

    // The two rules are intentionally independent. Only the text shares a center line.
    internal static Footer DrawFooter(Layout layout, float em, uint line)
    {
        var x = layout.Content.X;
        var right = x + layout.Width;
        var y = MathF.Round(layout.Bottom);
        ImGui.GetWindowDrawList().AddLine(new(x, y), new(right, y), line);
        return new(new(x, layout.Bottom), right, layout.Foot, layout.Bottom + .5f * layout.Foot, em);
    }

    internal static (Vector2 Start, Vector2 Size) DrawRailFooter(Vector2 pos, Vector2 size,
        RailLayout nav, float em, string version, uint line, uint muted)
    {
        var left = pos.X + nav.Pad;
        var right = pos.X + size.X - nav.Pad;
        var bottom = pos.Y + size.Y;
        var top = bottom - nav.Foot;
        var rule = MathF.Round(top - .17f * em);
        ImGui.GetWindowDrawList().AddLine(new(MathF.Round(left), rule), new(MathF.Round(right), rule), line);
        var height = FooterHeight(size.Y, em);
        Label(new(left + .55f * em, bottom - height + .5f * height), version, muted);
        var start = Pixel(new(left, top + .23f * em));
        var end = MathF.Round(right - ImGui.GetStyle().ItemSpacing.X - HelpWidth);
        return (start, new(end - start.X, MathF.Round((nav.Compact ? 1.85f : 2.16f) * em)));
    }

    // Preserve the original IDs, focus navigation and click behavior in each window.
    internal static bool Shortcut(string id, Vector2 start, Vector2 size)
    {
        ImGui.SetCursorScreenPos(start);
        // SameLine uses this button's text baseline for the adjacent help button.
        var padding = ImGui.GetStyle().FramePadding;
        padding.Y = MathF.Round((size.Y - ImGui.GetFontSize()) * .5f);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, padding);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Vector4.Zero);
        try { return ImGui.Button(id, size); }
        finally { ImGui.PopStyleColor(3); ImGui.PopStyleVar(); }
    }

    internal static Vector2 ShortcutLabel(Vector2 start, Vector2 size, float em, string text,
        uint fill, uint border, uint ink)
    {
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + size, fill, .22f * em);
        draw.AddRect(start, start + size, border, .22f * em);
        var center = start + size * .5f;
        center.X -= ImGui.CalcTextSize(text).X * .5f;
        Label(center + Vector2.UnitX * (.76f * em), text, ink);
        return center - Vector2.UnitX * (.26f * em);
    }

    private static Vector2 Pixel(Vector2 p) => new(MathF.Round(p.X), MathF.Round(p.Y));

    private static void Label(Vector2 centerLeft, string text, uint ink)
    {
        var offset = ImGui.CalcTextSize(text).Y * .5f;
        ImGui.GetWindowDrawList().AddText(Pixel(centerLeft - Vector2.UnitY * offset), ink, text);
    }

    // Hit targets and glyphs belong to each plugin. Caption and index share one baseline.
    internal static Vector2 NavRow(Vector2 start, Vector2 end, float em, string title, string number,
        bool active, bool hover, SuiteColors colors, uint accent, uint text, uint bright, uint muted)
    {
        var draw = ImGui.GetWindowDrawList();
        var middle = (start.Y + end.Y) * .5f;
        if (active || hover) draw.AddRectFilled(start, end, colors.ControlFill(active, hover), .24f * em);
        if (active)
        {
            var bar = (end.Y - start.Y) * .31f;
            draw.AddRectFilled(new(start.X, middle - bar), new(start.X + .19f * em, middle + bar), accent, .1f * em);
        }
        var x = start.X + 2.49f * em;
        var right = end.X - .38f * em - ImGui.CalcTextSize(number).X;
        draw.PushClipRect(start, end, true);
        try
        {
            Label(new(x, middle), title, active || hover ? bright : text);
            if (x + ImGui.CalcTextSize(title).X + .32f * em <= right)
                Label(new(right, middle), number, active ? bright : muted);
        }
        finally { draw.PopClipRect(); }
        return new(start.X + 1.3f * em, middle);
    }

    internal static void Heading(Vector2 start, float width, float height, float pad, float em, string title,
        string hint, uint accent, uint bright, uint muted, uint decoration, Action<Vector2, Vector2, uint>? pattern = null)
    {
        if (height <= 0 || width <= 0) return;
        var draw = ImGui.GetWindowDrawList();
        var end = start + new Vector2(width, height);
        var text = start + new Vector2(pad + .65f * em, height * .5f);
        var left = text.X + ImGui.CalcTextSize(title).X + 1.28f * em;
        var hintWidth = ImGui.CalcTextSize(hint).X;
        var showHint = hintWidth > 0 && left + hintWidth <= end.X - pad;
        var patternX = Math.Max(left + (showHint ? hintWidth : 0) + em, start.X + width * .55f);
        draw.PushClipRect(start, end, true);
        try
        {
            var fade = decoration & 0xffffffu | (uint)MathF.Round((decoration >> 24) * .19f) << 24;
            draw.AddRectFilledMultiColor(start, end, 0, fade, 0, 0);
            if (end.X - patternX >= 3 * em)
                pattern?.Invoke(new(patternX, start.Y), end, decoration);
            draw.AddRectFilled(new(start.X + pad, text.Y - .5f * em),
                new(start.X + pad + .17f * em, text.Y + .5f * em), accent);
            Label(text, title, bright);
            if (showHint)
            {
                draw.AddCircleFilled(new(left - .62f * em, text.Y), .085f * em, accent, 8);
                Label(new(left, text.Y), hint, muted);
            }
        }
        finally { draw.PopClipRect(); }
    }

    // Only show the focus ring after genuine keyboard/gamepad navigation.
    internal static bool Highlighted() => ImGui.IsItemHovered() ||
        ImGui.IsItemFocused() && !ImGui.GetCurrentContext().NavDisableHighlight;

    internal static float HelpWidth => ImGui.CalcTextSize("?").X + 2 * ImGui.GetStyle().FramePadding.X;

    internal static bool HelpButton()
    {
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var last = ImGui.GetItemRectMax();
        if (last.X + ImGui.GetStyle().ItemSpacing.X + HelpWidth <= right)
        {
            var h = ImGui.GetItemRectSize().Y;
            ImGui.SameLine();
            // A group containing a toggle has no inherited text baseline.
            if (h >= ImGui.GetFrameHeight() - 1 && h <= ImGui.GetFrameHeight() + 1)
                ImGui.AlignTextToFramePadding();
        }
        return ImGui.SmallButton("?");
    }

    internal static void Help(string text)
    {
        const string popup = "##details";
        ImGui.PushID(text);
        try
        {
            if (HelpButton()) ImGui.OpenPopup(popup);
            var em = ImGui.GetFontSize();
            var wrap = Math.Min(24 * em, ImGui.GetWindowViewport().WorkSize.X * .85f);
            if (!ImGui.IsPopupOpen(popup))
            {
                if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
                ImGui.BeginTooltip();
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + wrap);
                try { ImGui.TextUnformatted(text); }
                finally { ImGui.PopTextWrapPos(); ImGui.EndTooltip(); }
                return;
            }
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, PanelPadding(em));
            try
            {
                if (!ImGui.BeginPopup(popup)) return;
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + wrap);
                try { ImGui.TextUnformatted(text); }
                finally { ImGui.PopTextWrapPos(); ImGui.EndPopup(); }
            }
            finally { ImGui.PopStyleVar(); }
        }
        finally { ImGui.PopID(); }
    }

    internal static void Section(string title, Vector4 accent, uint line, Action? help = null)
    {
        var em = ImGui.GetFontSize();
        var start = ImGui.GetCursorScreenPos();
        var end = start.X + ImGui.GetContentRegionAvail().X;
        var draw = ImGui.GetWindowDrawList();
        var mid = start.Y + ImGui.GetFrameHeight() * .5f;
        draw.AddRectFilled(Pixel(new(start.X, mid - .47f * em)),
            Pixel(new(start.X + Math.Max(2, em * .17f), mid + .47f * em)), ImGui.GetColorU32(accent));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + .72f * em);
        ImGui.AlignTextToFramePadding();
        ImGui.PushTextWrapPos(0);
        try { ImGui.TextUnformatted(title); }
        finally { ImGui.PopTextWrapPos(); }
        var right = ImGui.GetItemRectMax().X;
        if (help != null)
        {
            help();
            right = Math.Max(right, ImGui.GetItemRectMax().X);
        }
        right += .7f * em;
        if (end - right > .5f * em) draw.AddLine(new(right, MathF.Round(mid)), new(end, MathF.Round(mid)), line);
    }

    internal static bool Toggle(string label, ref bool value, Vector4 accent, Vector4 on, Vector4 off, string? id = null)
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
            var color = value ? on : off;
            var knob = value ? new Vector4(.99f, .99f, 1f, .98f) : new Vector4(.69f, .69f, .73f, .93f);
            color = UiPaint.Color(value ? UiPart.ToggleOn : UiPart.ToggleOff, color);
            knob = UiPaint.Color(UiPart.Knob, knob);
            if (hover) color = UiPaint.Color(UiPart.Hover, Vector4.Lerp(color, accent, .23f) with { W = color.W });
            draw.AddRectFilled(new(start.X, mid-r), new(start.X+size.X, mid+r), ImGui.GetColorU32(color), r);
            draw.AddCircleFilled(new(start.X+(value ? size.X-r : r), mid), r * .70f, ImGui.GetColorU32(knob));
            return changed;
        }
        finally { ImGui.EndGroup(); ImGui.PopID(); }
    }
}
