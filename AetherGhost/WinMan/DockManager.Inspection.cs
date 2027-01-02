using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.WinMan.Core;

namespace LocalToolkit.WinMan;

internal sealed unsafe partial class DockManager
{
    private readonly record struct WindowRequest(uint Id, string Key);
    private WindowRequest? locate;
    private double locateUntil;
    internal string? InspectionResult { get; private set; }

    private static bool Inspectable(ImGuiWindowPtr w) => w.Handle != null && !w.IsFallbackWindow &&
        w.Name != null && w.NameBufLen is > 0 and <= 8192 && (w.Active || w.WasActive);

    private static ScreenRect GameArea()
    {
        var v = ImGui.GetMainViewport();
        return v.WorkSize.X > 0 && v.WorkSize.Y > 0
            ? new(v.WorkPos.X, v.WorkPos.Y, v.WorkSize.X, v.WorkSize.Y)
            : new(v.Pos.X, v.Pos.Y, v.Size.X, v.Size.Y);
    }

    // Main-viewport overlays are clipped to the game even when the desktop has
    // an additional monitor on the left. A negative desktop X alone is valid.
    private static List<ScreenRect> Screens()
    {
        var result = new List<ScreenRect>();
        if ((ImGui.GetIO().ConfigFlags & ImGuiConfigFlags.ViewportsEnable) != 0)
        {
            var screens = ImGui.GetPlatformIO().Monitors;
            for (int i = 0; i < screens.Size; ++i)
            {
                var screen = screens[i];
                if (screen.MainSize.X > 0 && screen.MainSize.Y > 0)
                    result.Add(new(screen.MainPos.X, screen.MainPos.Y, screen.MainSize.X, screen.MainSize.Y));
            }
        }
        if (result.Count == 0) result.Add(GameArea());
        return result;
    }

    private (ManagedGroup? Group, ManagedMember? Member) Membership(uint id, string name)
    {
        foreach (var group in config.Groups)
        foreach (var member in group.Members)
            if ((id != 0 && member.WindowId == id) || RestoreMatch.WindowKey(member.LiveName).SequenceEqual(RestoreMatch.WindowKey(name)))
                return (group, member);
        return (null, null);
    }

    private static bool Movable(ImGuiWindowPtr w, string name) =>
        !w.Hidden && w.DockNode.Handle == null && w.DockId == 0 && w.WindowClass.ClassId == 0 &&
        (w.Flags & (ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoMouseInputs | ImGuiWindowFlags.ChildWindow)) == 0 &&
        !WindowInspection.IsSpecial(name, w.Flags, false) &&
        !name.EndsWith(BossRadarTabTitle.WindowId, StringComparison.Ordinal);

    internal List<InspectedWindow> InspectWindows(IReadOnlyList<RestoreMatch.PluginName> plugins)
    {
        var rows = new List<InspectedWindow>();
        if (!Ready) return rows;
        var reborn = HasRebornRadar();
        var waitingRadar = reborn;
        var windows = ImGui.GetCurrentContext().Windows;
        var screens = Screens();
        ScreenRect[] game = [GameArea()];
        for (var i = 0; i < windows.Size; ++i)
        {
            var w = windows[i];
            if (!Inspectable(w)) continue;
            var name = Name(w);
            var nested = (w.Flags & ImGuiWindowFlags.ChildWindow) != 0 && w.DockNode.Handle == null;
            var root = nested && Inspectable(w.RootWindow) ? w.RootWindow : w;
            var rootName = nested ? Name(root) : name;
            var (group, member) = Membership(root.ID, rootName);
            string title = name.Split("##", 2, StringSplitOptions.None)[0].Trim();
            var liveRadar = reborn && !nested && RadarKey(name);
            if (liveRadar) waitingRadar = false;
            var reason = Exclusion(w, liveRadar);
            if (reason.Length == 0 && title.Length == 0 && !liveRadar) reason = "没有可见标题";
            var location = new ScreenRect(w.Pos.X, w.Pos.Y, w.Size.X, w.Size.Y);
            var inMain = w.Viewport.Handle != null && w.Viewport.Handle->ImGuiViewport.ID == ImGui.GetMainViewport().ID;
            var edge = WindowInspection.Visibility(location, inMain ? game : screens);
            var kind = group != null && !nested ? WindowKind.Managed
                : WindowInspection.IsSpecial(name, w.Flags, nested) ? WindowKind.Layer
                : reason.Length == 0 ? WindowKind.Available : WindowKind.Floating;
            if (kind == WindowKind.Managed) reason = "已加入 " + group!.Title;
            if (title.Length == 0) title = name.TrimStart('#') is { Length: > 0 } id ? id : $"未命名窗口 {w.ID:X8}";
            var (label, owner) = WindowInspection.Describe(rootName, title, member?.LiveOwner ?? "", plugins);
            if (nested) label = title;
            bool radar = !nested && name.EndsWith(BossRadarTabTitle.WindowId, StringComparison.Ordinal) &&
                owner == "BossMod Reborn" && group == null;
            bool hiddenRow = w.Hidden || (group != null && (!group.Open || group.Collapsed || member!.WindowId != group.SelectedMemberId));
            rows.Add(new(w.ID, name, label, owner, kind, location, edge, reason,
                group == null && Movable(w, name) && edge != VisibilityEdge.Unknown, radar, nested, hiddenRow));
        }
        if (waitingRadar)
        {
            var (group, _) = Membership(0, BossRadarTabTitle.WindowId);
            rows.Add(new(0, BossRadarTabTitle.WindowId, "战斗雷达", "BossMod Reborn",
                group == null ? WindowKind.Available : WindowKind.Managed, default, VisibilityEdge.Unknown,
                group == null ? RadarWaiting : $"已加入 {group.Title}，等待 BMR 绘制雷达",
                false, group == null, false, true));
        }
        return rows.OrderByDescending(w => w.Offscreen).ThenBy(w => w.Nested).ThenBy(w => w.Kind)
            .ThenBy(w => w.Owner).ThenBy(w => w.Title).ToList();
    }

    private static WindowRequest RequestFor(InspectedWindow w) => new(w.Id, RestoreMatch.WindowKey(w.Name).ToString());
    private static ImGuiWindowPtr LocateWindow(WindowRequest key)
    {
        var window = ImGuiP.FindWindowByID(key.Id);
        return Inspectable(window) && RestoreMatch.WindowKey(Name(window)).SequenceEqual(key.Key) ? window : default;
    }

    internal void MarkWindow(InspectedWindow row)
    {
        if (row.Kind == WindowKind.Managed) RevealWindow(row.Name);
        locate = RequestFor(row);
        locateUntil = ImGui.GetTime() + 3;
        InspectionResult = row.Edge == VisibilityEdge.Outside
            ? "窗口完全在屏幕外，请使用该窗口的复位操作。" : "已请求标出窗口边界，标记将显示 3 秒。";
    }

    private void DrawWindowMarker()
    {
        if (locate is not { } id) return;
        if (ImGui.GetTime() > locateUntil) { locate = null; return; }
        var w = LocateWindow(id);
        if (w.Handle == null || w.Hidden || w.Viewport.Handle == null) return;
        ImGuiViewportPtr view = &w.Viewport.Handle->ImGuiViewport;
        var min = Vector2.Max(view.Pos, w.Pos) + new Vector2(2);
        var max = Vector2.Min(view.Pos + view.Size, w.Pos + w.Size) - new Vector2(2);
        if (max.X <= min.X || max.Y <= min.Y) return;
        var draw = ImGui.GetForegroundDrawList(view);
        draw.AddRect(min, max, 0xff111111, 0, ImDrawFlags.None, 5);
        draw.AddRect(min, max, 0xff36e2ff, 0, ImDrawFlags.None, 3);
    }

    // Never retain ImGui pointers outside their frame. Recheck identity, flags,
    // group ownership and (for a scan) location just before applying an action.
    internal void CenterWindows(InspectedWindow[] rows, bool onlyOffscreen)
    {
        var requests = rows.Where(w => w.CanCenter && (!onlyOffscreen || w.Offscreen)).Select(RequestFor).ToArray();
        actions.Enqueue(() =>
        {
            int moved = 0;
            var area = GameArea();
            if (area.Width <= 0 || area.Height <= 0 || hidden) return;
            var screens = Screens();
            foreach (var request in requests)
            {
                var w = LocateWindow(request);
                if (w.Handle == null || !Movable(w, Name(w)) || Membership(w.ID, Name(w)).Group != null) continue;
                var rect = new ScreenRect(w.Pos.X, w.Pos.Y, w.Size.X, w.Size.Y);
                bool inMain = w.Viewport.Handle != null && w.Viewport.Handle->ImGuiViewport.ID == ImGui.GetMainViewport().ID;
                var edge = WindowInspection.Visibility(rect, inMain ? [area] : screens);
                if (edge == VisibilityEdge.Unknown || onlyOffscreen && edge == VisibilityEdge.Inside) continue;
                var offset = new Vector2(18 * (moved % 8));
                var pos = area.Center - rect.Size / 2 + offset;
                var fit = ScreenGeometry.RecoverToWorkArea(rect with { X = pos.X, Y = pos.Y }, area, Vector2.One);
                ImGuiP.SetWindowPos(w, fit.Position, ImGuiCond.Always);
                moved++;
            }
            InspectionResult = moved == 0 ? "窗口已变化，未执行复位。" : $"已请求将 {moved} 个窗口移回游戏内。若位置回跳，请在所属插件中调整。";
        });
    }
}
