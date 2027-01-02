using Dalamud.Bindings.ImGui;
using LocalToolkit.WinMan.Core;

namespace LocalToolkit.WinMan;

internal enum WindowKind { All, Available, Floating, Layer, Managed }
internal enum VisibilityEdge { Inside, Clipped, Outside, Unknown }

internal sealed record InspectedWindow(uint Id, string Name, string Title, string Owner, WindowKind Kind,
    ScreenRect Bounds, VisibilityEdge Edge, string Reason, bool CanCenter, bool IsRadar, bool Nested, bool Hidden)
{
    public bool Offscreen => !Nested && !Hidden && Edge is VisibilityEdge.Clipped or VisibilityEdge.Outside;
    public string Category => Kind switch
    {
        WindowKind.Available => "可托管",
        WindowKind.Floating => "独立悬浮",
        WindowKind.Layer => "特殊图层",
        _ => "已托管",
    };

    public bool Matches(string query) => string.IsNullOrWhiteSpace(query) ||
        (Owner == "BossMod Reborn" && "BMR".Contains(query, StringComparison.OrdinalIgnoreCase)) ||
        Title.Contains(query, StringComparison.OrdinalIgnoreCase) || Owner.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Name.Contains(query, StringComparison.OrdinalIgnoreCase) || Reason.Contains(query, StringComparison.OrdinalIgnoreCase);
}

internal static class WindowInspection
{
    // Never infer the owner of an unlabeled draw command. These are controls with
    // stable window keys, not an attribution of every primitive drawn by ImGui.
    internal static (string Title, string Owner) Describe(string name, string title, string owner,
        IReadOnlyList<RestoreMatch.PluginName> plugins)
    {
        var key = RestoreMatch.WindowKey(name).ToString();
        if (key is BossRadarTabTitle.WindowId or "###Boss module hints" or "Boss module hints")
        {
            bool reborn = plugins.Any(x => x.InternalName == "BossModReborn");
            bool original = plugins.Any(x => x.InternalName == "BossMod");
            return (key == BossRadarTabTitle.WindowId ? "战斗雷达" : "独立机制提示",
                reborn == original ? "BossMod 系列（未确定版本）" : reborn ? "BossMod Reborn" : "BossMod");
        }
        if (RestoreMatch.TryGetDalamudCommand(name, out _)) return (title, "卫月");
        var known = key switch
        {
            "###WrathComboTargetHelper" => ("推荐目标高亮辅助层", "Wrath Combo"),
            "###Dredgen.CrystalArea" => ("水晶冲突大地图", "DREDGEN"),
            "###Dredgen.CrystalMini" => ("水晶冲突小地图", "DREDGEN"),
            "###Dredgen.MapSwitch" => ("地图切换交互层", "DREDGEN"),
            "###LocalToolkit.Pvp.RadarDrag" => ("战术雷达拖动层", "DREDGEN"),
            "###LocalToolkit.Pvp.Quick" => ("战斗小窗", "DREDGEN"),
            "###Wayfinder.Records" => ("执行记录", "WAYFINDER"),
            "###DalamudActCompatOverlayEditShield" => ("悬浮窗编辑遮罩", "DACT"),
            _ when key.StartsWith("##DACTHunt-", StringComparison.Ordinal) => ("狩猎提示", "DACT"),
            _ when key.StartsWith("###LocalToolkit.WinMan.Expand.", StringComparison.Ordinal) => ("组合展开按钮", "AETHER GHOST"),
            _ => (string.Empty, string.Empty)
        };
        if (known.Item1.Length != 0) return known;
        if (owner.Length != 0) return (title, owner);
        var matched = RestoreMatch.Match(name, plugins);
        return (title, matched == null ? "来源未知" : $"{matched}（名称匹配）");
    }

    internal static bool IsSpecial(string name, ImGuiWindowFlags flags, bool nested) =>
        nested || (flags & (ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.Popup | ImGuiWindowFlags.Modal |
            ImGuiWindowFlags.ChildMenu | ImGuiWindowFlags.DockNodeHost)) != 0 ||
        name is "###WrathComboTargetHelper" or "###Dredgen.MapSwitch" or "###LocalToolkit.Pvp.RadarDrag"
            or "###DalamudActCompatOverlayEditShield" ||
        name.StartsWith("##DACTHunt-", StringComparison.Ordinal) ||
        name.StartsWith("###LocalToolkit.WinMan.", StringComparison.Ordinal);

    // Subtract each screen from the remainder. Negative monitor coordinates,
    // adjacent screens, overlaps, and gaps all use the same coordinate space.
    internal static VisibilityEdge Visibility(ScreenRect rect, IReadOnlyList<ScreenRect> screens)
    {
        static bool Valid(ScreenRect r) => r.Width > 0 && r.Height > 0 && float.IsFinite(r.X) && float.IsFinite(r.Y)
            && float.IsFinite(r.Right) && float.IsFinite(r.Bottom);
        if (!Valid(rect)) return VisibilityEdge.Unknown;
        bool valid = false, visible = false;
        List<ScreenRect>? pieces = null;
        foreach (var s in screens)
        {
            if (!Valid(s)) continue;
            valid = true;
            if (rect.X >= s.X && rect.Y >= s.Y && rect.Right <= s.Right && rect.Bottom <= s.Bottom)
                return VisibilityEdge.Inside;
            pieces ??= [rect];
            for (int i = pieces.Count - 1; i >= 0; --i)
            {
                var p = pieces[i];
                float x = Math.Max(p.X, s.X), y = Math.Max(p.Y, s.Y);
                float r = Math.Min(p.Right, s.Right), b = Math.Min(p.Bottom, s.Bottom);
                if (x >= r || y >= b) continue;
                visible = true;
                pieces.RemoveAt(i);
                if (p.Y < y) pieces.Add(new(p.X, p.Y, p.Width, y - p.Y));
                if (b < p.Bottom) pieces.Add(new(p.X, b, p.Width, p.Bottom - b));
                if (p.X < x) pieces.Add(new(p.X, y, x - p.X, b - y));
                if (r < p.Right) pieces.Add(new(r, y, p.Right - r, b - y));
            }
            if (pieces.Count == 0) return VisibilityEdge.Inside;
        }
        return !valid ? VisibilityEdge.Unknown : visible ? VisibilityEdge.Clipped : VisibilityEdge.Outside;
    }
}
