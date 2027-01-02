using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

// Width includes the slider and the input. The label, if visible, follows the input.
// The caller keeps the live draft and saves only when one of the controls commits.
internal static class PvpNumber
{
    // ImGui 1.88 also uses the integer format to parse Ctrl-click edits.
    // A leading literal retains the positive sign without the unsupported %+d.
    internal static string SignedMeters(int value) => value >= 0 ? "+%d 米" : "%d 米";

    internal static bool Int(string label, ref int value, int min, int max, string format, float width,
        out bool active, ImGuiSliderFlags flags = ImGuiSliderFlags.AlwaysClamp)
    {
        var box = Begin(label, width);
        try
        {
            ImGui.SliderInt("##slider", ref value, min, max, format, flags);
            return Finish(label, ref value, min, max, box, out active);
        }
        finally { ImGui.PopID(); ImGui.EndGroup(); }
    }

    internal static bool Float(string label, ref float value, float min, float max, string format, float width,
        out bool active, bool drag = false, bool logarithmic = false)
    {
        var box = Begin(label, width);
        try
        {
            if (drag) ImGui.DragFloat("##slider", ref value, .1f, 0, 0, format);
            else ImGui.SliderFloat("##slider", ref value, min, max, format,
                ImGuiSliderFlags.AlwaysClamp | (logarithmic ? ImGuiSliderFlags.Logarithmic : ImGuiSliderFlags.None));
            return Finish(label, ref value, drag ? float.MinValue : min, drag ? float.MaxValue : max, box, out active);
        }
        finally { ImGui.PopID(); ImGui.EndGroup(); }
    }

    private static (float Width, float Gap) Begin(string label, float width)
    {
        ImGui.BeginGroup();
        ImGui.PushID(label);
        var gap = Math.Min(width * .04f, ImGui.GetStyle().ItemInnerSpacing.X);
        var box = Math.Clamp(width * .41f, 1, ImGui.GetFontSize() * 4.8f);
        ImGui.SetNextItemWidth(Math.Max(1, width - gap - box));
        return (box, gap);
    }

    private static bool Finish<T>(string label, ref T value, T min, T max, (float Width, float Gap) box,
        out bool active) where T : INumber<T>
    {
        active = ImGui.IsItemActive();
        var commit = ImGui.IsItemDeactivatedAfterEdit();
        ImGui.SameLine(0, box.Gap);
        ImGui.SetNextItemWidth(box.Width);

        // Keep units on the slider only. A blank, lone minus or unfinished decimal
        // must not overwrite the last valid setting when the input loses focus.
        Span<byte> input = stackalloc byte[64];
        value.TryFormat(input, out var count, "G", CultureInfo.InvariantCulture);
        input[count] = 0;
        var edited = ImGui.InputText(label, input, ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.CharsDecimal);
        active |= ImGui.IsItemActive();
        var finished = ImGui.IsItemDeactivatedAfterEdit();
        if (edited || finished)
        {
            var style = typeof(T) == typeof(int) ? NumberStyles.Integer : NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (!T.TryParse(input[..input.IndexOf((byte)0)], style, CultureInfo.InvariantCulture, out var result) ||
                !T.IsFinite(result)) return false;
            value = T.Clamp(result, min, max);
            commit |= finished;
        }
        return commit && T.IsFinite(value);
    }
}
