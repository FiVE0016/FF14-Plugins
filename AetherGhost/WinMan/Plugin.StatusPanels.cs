using System.Numerics;
using Dalamud.Bindings.ImGui;
using static LocalToolkit.WinMan.GhostUi;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private bool expandEvents;

    private void DrawStatusPanels()
    {
        ImGui.TextUnformatted("插件联动");
        ToolboxHelp.Inline(MaintenanceHelpTopics.Activity);
        ImGui.TextWrapped(DalamudRuntime.Current);
        var state = Player;
        static string Flag(bool loaded) => loaded ? "已加载" : "未加载";
        ImGui.TextWrapped(state.PluginsKnown
            ? $"BossMod {Flag(state.BossMod)}    BMR {Flag(state.Reborn)}    WrathCombo {Flag(state.WrathCombo)}"
            : "暂时无法确认插件加载状态。");
        var width = Math.Max(1, ImGui.GetContentRegionAvail().X);
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var split = width >= Em * 48;
        var w = split ? (width - gap) * .5f : width;
        var height = Em * 14.05f;
        if (PanelHeading("统一寻路", 5, "设置", new Vector2(w, height), out var p))
            GoToTopic(ToolboxHelp.Navigation);
        DrawEngines(p, w);

        if (split) ImGui.SameLine(0, gap);
        var events = overviewStatus?.Events ?? Array.Empty<OverviewStatus.Entry>();
        var n = expandEvents ? events.Count : Math.Min(events.Count, 4);
        var h = Math.Max(height, Em * (3.55f + n * 1.9f));
        if (PanelHeading("最近事件", 14, expandEvents ? "收起" : "查看全部", new Vector2(w, h), out p))
            expandEvents = !expandEvents;
        var f = Em;
        if (n == 0) Label(p + new Vector2(1.2f, 5f) * f, "本次运行暂无事件", Muted, w - 2 * f);
        var draw = ImGui.GetWindowDrawList();
        for (var i = 0; i < n; i++)
        {
            var entry = events[i];
            var point = p + new Vector2(1.18f, 4.4f + 1.9f * i) * f;
            var color = entry.Category switch { "开关" => Ice, "战斗" => Gold, "联动" => Green, _ => Text };
            if (i + 1 < n) draw.AddLine(point, point + new Vector2(0, 1.9f * f), Line);
            draw.AddCircleFilled(point, f * .15f, color);
            var compact = w < 21 * f;
            Label(point + new Vector2(f * .64f, 0), compact ? entry.Time[..5] : entry.Time, Muted, f * 4.7f);
            Label(point + new Vector2(f * (compact ? 3.46f : 5.25f), 0), entry.Category, color, f * 2.35f);
            var offset = f * (compact ? 5.83f : 7.65f);
            Label(point + new Vector2(offset, 0), entry.Message, Text, w - offset - 1.7f * f);
        }
        if (n != 0 && ImGui.IsItemHovered())
        {
            var i = (int)MathF.Floor(((ImGui.GetMousePos().Y - p.Y) / f - 3.45f) / 1.9f);
            if ((uint)i < (uint)n) ImGui.SetTooltip($"{events[i].Time}  {events[i].Message}");
        }
    }

    private bool PanelHeading(string name, int icon, string action, Vector2 size, out Vector2 p)
    {
        p = ImGui.GetCursorScreenPos();
        var clicked = Hit("##" + name, size);
        var hot = ImGui.IsItemHovered() || ImGui.IsItemFocused();
        var f = Em;
        Surface(p, size, Panel, hot ? Edge : Line);
        art?.Symbol(icon, p + new Vector2(1.52f, 1.6f) * f, f * 1.15f, Ice);
        Label(p + new Vector2(2.72f, 1.6f) * f, name, White, size.X - 8 * f);
        var side = ImGui.CalcTextSize(action).X * .83f + f;
        Label(p + new Vector2(size.X - side, 1.6f * f), action, hot ? Ice : Muted, side);
        ImGui.GetWindowDrawList().AddLine(p + new Vector2(1, 3.08f) * f, p + new Vector2(size.X - f, f * 3.08f), Line);
        return clicked;
    }

    private void DrawEngines(Vector2 p, float width)
    {
        if (navigation == null)
        {
            Label(p + new Vector2(1.1f, 5f) * Em, "寻路管理未就绪", Muted, width - Em * 2);
            return;
        }
        var f = Em;
        var s = navigation.Snapshot;
        var mode = navigation.Mode;
        var compass = width >= 25.5f * f;
        if (compass)
        {
            var center = p + new Vector2(4.06f, 8.52f) * f;
            var draw = ImGui.GetWindowDrawList();
            draw.AddCircle(center, f * 2.94f, Edge);
            draw.AddCircle(center, f * 3.15f, Line);
            art?.Glyph(7, center, f * 5.62f);
        }
        void Row(int row, string label, string modeLabel, NavigationStatus entry)
        {
            var left = compass ? f * 7.9f : f;
            var start = p + new Vector2(left, (4.7f + row * 2.55f) * f);
            var state = entry.State switch
            {
                NavigationState.Missing => "未加载", NavigationState.Loading => "准备中",
                NavigationState.Idle => "空闲", NavigationState.Calculating => "算路中",
                NavigationState.Moving => "移动中", NavigationState.Paused => "已暂停", _ => "未知",
            };
            var tint = entry.State switch
            {
                NavigationState.Idle => Green, NavigationState.Moving or NavigationState.Calculating => Ice,
                NavigationState.Missing => Muted, _ => Gold,
            };
            var roleX = p.X + width - 7.9f * f;
            var statusX = p.X + width - 3.75f * f;
            Label(start, label, White, roleX - start.X);
            Label(new(roleX, start.Y), modeLabel, modeLabel == "首选" ? Ice : Muted, f * 3.3f);
            ImGui.GetWindowDrawList().AddCircleFilled(new(statusX - .51f * f, start.Y), f * .16f, tint);
            Label(new(statusX, start.Y), state, Text, 3.5f * f);
            if (row != 3)
                ImGui.GetWindowDrawList().AddLine(start + new Vector2(0, 1.23f * f), new(p.X + width - f, start.Y + f * 1.23f), Line);
            if (ImGui.IsItemHovered() && Math.Abs(ImGui.GetMousePos().Y - start.Y) < f * 1.17f)
                ImGui.SetTooltip($"{label}   {state}   {entry.Detail}\n点击打开统一寻路管理");
        }
        Row(0, "SPARROW", mode == NavigationMode.PreferRealm ? "首选" : "监测", s.Sparrow);
        Row(1, "Navex", mode == NavigationMode.PreferRealm ? "回退" : "监测", s.Navex);
        Row(2, "vnavmesh", mode switch { NavigationMode.VnavOnly => "仅用", NavigationMode.RealmOnly => "监测", _ => "回退" }, s.Vnav);
        Row(3, width < 25.5f * f ? "MTR" : "MappingTheRealm",
            mode switch { NavigationMode.VnavOnly => "监测", NavigationMode.RealmOnly => "仅用", _ => "长距" }, s.Realm);
    }
}
