using System.Buffers;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace Sparrow;

public sealed partial class Plugin
{
    private bool mapOnly, restoreWindow, manualView;
    private Vector2 normalPos, normalSize, viewCenter, lastMapOrigin, lastMapSize;
    private float viewScale;

    private void ResetMapView() => manualView = false;

    private void ToggleMap()
    {
        mapOnly = !mapOnly;
        restoreWindow = !mapOnly;
        ResetMapView();
    }

    private void Draw()
    {
        if (disposed) return;
        drive.CaptureTyping(ImGui.GetIO().WantTextInput);
        if (guide?.TryAutoOpen() == true) OpenGuide();
        radiusActive = marginActive = false;
        if (!open) { FinishDistanceEdits(); return; }
        var viewport = ImGui.GetMainViewport();
        float em = ImGui.GetFontSize();
        if (mapOnly)
        {
            ImGui.SetNextWindowViewport(viewport.ID);
            ImGui.SetNextWindowPos(viewport.WorkPos);
            ImGui.SetNextWindowSize(viewport.WorkSize);
        }
        else
        {
            var min=Vector2.Min(viewport.WorkSize,new Vector2(22*em,18*em));
            ImGui.SetNextWindowSizeConstraints(min, new(float.MaxValue));
            if (restoreWindow && normalSize.X > 0)
            {
                ImGui.SetNextWindowPos(normalPos);
                ImGui.SetNextWindowSize(normalSize);
            }
            else ImGui.SetNextWindowSize(Vector2.Min(new(65*em,42*em),viewport.WorkSize*.92f), ImGuiCond.FirstUseEver);
            restoreWindow=false;
        }
        using var appearance=new UiPaint.Scope(settings.UiColors,0,colors);
        using var style=new SuiteUi.Style(em);
        using (new SuiteColors.Palette(WindowColors))
        {
            var flags=ImGuiWindowFlags.NoCollapse|ImGuiWindowFlags.NoTitleBar|ImGuiWindowFlags.NoScrollbar|
                ImGuiWindowFlags.NoScrollWithMouse;
            if(mapOnly) flags|=ImGuiWindowFlags.NoResize|ImGuiWindowFlags.NoMove|ImGuiWindowFlags.NoSavedSettings;
            bool visible=ImGui.Begin(mapOnly?"SPARROW###SparrowMap":"SPARROW###Sparrow",ref open,flags);
            try
            {
                if(visible)
                {
                    if(!mapOnly)
                    {
                        normalPos=ImGui.GetWindowPos();
                        normalSize=ImGui.GetWindowSize();
                    }
                    Shell(em);
                }
            }
            finally { ImGui.End(); }
            if(!open)
            {
                panel=Panel.Navigation;
                manualTab=0;
                playAt=0;
                if(mapOnly) ToggleMap();
            }
        }
        FinishDistanceEdits();
    }

    private void Navigation()
    {
        var atlas=AtlasDisplay();
        var plan=route is { State:Phase.Active } or { ReadyPreview:true }?route:null;
        var here=route?.State==Phase.Active || trail.Count==0 ? position : trail.Here;
        remaining=route==null?default:RouteDistance.Measure(plan==null?here:position,route.Goal,
            plan==null?null:atlas.FullPath,atlas.Next);
        Map(here,plan,atlas,remaining.Planned);
    }

    // Do not expose intermediate typed values to the live threat map or restart
    // a route search on every drag frame. Each field has its own edit lifetime.
    private float? radiusDraft, marginDraft;
    private bool radiusActive, marginActive;

    private static bool DistanceSlider(string label, float value, ref float? draft, float min, float max)
    {
        var preview = draft ?? value;
        if (ImGui.SliderFloat(label, ref preview, min, max, "%.1f 米", ImGuiSliderFlags.AlwaysClamp))
            draft = float.IsFinite(preview) ? Math.Clamp(preview, min, max) : null;
        if (draft == null) return false;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) draft = null;
        return ImGui.IsItemActive() && !ImGui.IsKeyPressed(ImGuiKey.Enter, false) &&
            !ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false);
    }

    // Changing tabs or closing the window can skip a slider's deactivation frame.
    private void FinishDistanceEdits()
    {
        static bool Commit(bool active, ref float? draft, ref float value)
        {
            if (active || draft is not { } next) return false;
            draft = null;
            if (value == next) return false;
            value = next;
            return true;
        }

        if (Commit(radiusActive, ref radiusDraft, ref settings.Radius) |
            Commit(marginActive, ref marginDraft, ref settings.Margin))
        {
            refresh = true;
            savedAt = Environment.TickCount64 + 350;
        }
    }

    private void Options()
    {
        var em = ImGui.GetFontSize();
        Section("避怪策略");
        bool changed = Switch("自动避开怪物仇恨范围", ref settings.Avoid);
        SuiteUi.Help("优先绕开敌人。终点在危险区或没有安全通道时，尽量缩短暴露路程。主动前往的目标自身不计入避怪。");
        var spacing = ImGui.GetStyle();
        var fieldWidth = Math.Max(4 * em, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize("额外安全距离").X
            - SuiteUi.HelpWidth - spacing.ItemSpacing.X - spacing.ItemInnerSpacing.X - 2);
        if (settings.Avoid)
        {
            ImGui.SetNextItemWidth(fieldWidth);
            radiusActive = DistanceSlider("估算半径", settings.Radius, ref radiusDraft, 3, 40);
            SuiteUi.Help("用这个距离估算怪物可能发现你的范围。调大后路线会离怪物更远。松开滑块、按回车或移开焦点后生效。");
            ImGui.SetNextItemWidth(fieldWidth);
            marginActive = DistanceSlider("额外安全距离", settings.Margin, ref marginDraft, 0, 15);
            SuiteUi.Help("在估算半径外再留一段距离，给怪物移动留出余量。调得过大时可能造成绕路。");
            changed |= Switch("参考远处可能出现的怪物", ref settings.UseSites);
            SuiteUi.Help("在野外参考远处可能的怪物位置。灰圈代表推测范围，靠近后以实际观察为准。");
        }
        int preference = Enum.IsDefined(settings.Preference) ? (int)settings.Preference : 0;
        ImGui.SetNextItemWidth(fieldWidth);
        if (ImGui.Combo("路线偏好", ref preference, new[] { "优先省时", "优先省钱", "优先安全" }, 3))
        {
            settings.Preference = (RoutePreference)preference;
            changed = true;
        }
        SuiteUi.Help("SPARROW 自主跨区只走免费出口。费用相同时按全程耗时选路。优先安全会在开启避怪后进一步比较沿途威胁。");
        ImGui.Spacing();
        Section("联动与操作");
        bool ipcChanged = Switch("允许 WAYFINDER 等插件请求导航", ref settings.AllowIpc);
        SuiteUi.Help("AETHER GHOST 和 WAYFINDER 等插件可请求快雀寻路和移动。要结束整趟行程，请在发起插件中停止。");
        if(Switch("在本机记录寻路与故障回放",ref settings.RecordRoutes))
            savedAt=Environment.TickCount64+350;
        SuiteUi.Help("仅记录导航期间的坐标、路线及移动事件。最多保留 16 段，关闭后停止采集，已有文件仍可回看。输入 /sparrow replay 打开。");
        if (changed || ipcChanged)
        {
            settings.Radius = Math.Clamp(settings.Radius, 3, 40);
            settings.Margin = Math.Clamp(settings.Margin, 0, 15);
            refresh |= changed;
            savedAt = Environment.TickCount64 + 350;
        }
        ImGui.Spacing();
        Section("路线图");
        if (Switch("显示地形采样点", ref settings.ShowMapSamples))
            savedAt = Environment.TickCount64 + 350;
        SuiteUi.Help("用于排查寻路问题。绿色表示同层地面采样，橙色表示网格边缘。显示或隐藏采样点不改变寻路精度。");
        SuiteUi.Section("外观", Amber, EdgeInk, () => SuiteUi.Help("调整配色与透明度。预览满意后点击「保存配色」。"));
        colors.Draw(settings.UiColors,0,value=>{ settings.UiColors=value; savedAt=Environment.TickCount64+350; });
    }

    private static void MapPointer(ImDrawListPtr draw, Vector2 at, float rotation, float em)
    {
        // World +Z points south. Rotation zero faces +Z in the client.
        var front = new Vector2(MathF.Sin(rotation), MathF.Cos(rotation));
        var side = new Vector2(-front.Y, front.X);
        void Arrow(float scale, uint color)
        {
            var tip = at + front * scale;
            var notch = at - front * (.31f * scale);
            var tail = at - front * (.71f * scale);
            var wing = side * (.65f * scale);
            draw.AddTriangleFilled(tip, tail + wing, notch, color);
            draw.AddTriangleFilled(tip, notch, tail - wing, color);
        }
        var radius = Math.Max(8, em * .69f);
        Arrow(radius + 3, 0xff151311);
        Arrow(radius, 0xffffffff);
    }

    private void Map(Vector3 here, RouteSession? plan, in AtlasView atlas, bool full)
    {
        var draw = ImGui.GetWindowDrawList();
        var low = lastMapOrigin = ImGui.GetCursorScreenPos();
        var size = lastMapSize = Vector2.Max(Vector2.One, ImGui.GetContentRegionAvail());
        var high = low + size;
        ImGui.InvisibleButton("##SparrowRouteMap", size);

        // While following the global path only the immediate steering leg
        // is local. A temporary detour has its own path and stays visible.
        int localEnd = plan == null ? 0 : full && ReferenceEquals(plan.Path, atlas.FullPath)
            ? Math.Min(plan.Index + 1, plan.Path.Count) : plan.Path.Count;
        int localCount = plan == null ? 0 : localEnd - plan.Index;
        int fullCount = full ? atlas.FullPath.Count - atlas.Next : 0;
        const uint walked = 0xffe4d149, ink = 0xff171310;
        const uint ground = 0xb17fc673, wall = 0xcf638bff, destination = 0xff92eead;
        const uint surfaceInk = 0xff413b36, contourInk = 0xff8a817b;
        var routeInk = AccentInk;
        var tile = atlas.Region is { } region && this.atlas?.OnSheet(region, here) == true ? region : null;
        bool samples = settings.ShowMapSamples && tile?.Debug == true;
        ReadOnlySpan<(bool Visible, uint Tint, string Text)> keys =
        [
            (full || localCount > 0, routeInk, "规划路线"),
            (trail.Count > 1, walked, "已走轨迹"),
            (route != null, destination, "终点"),
            (trail.Count > 0 || route != null, 0xffffffff, "自己"),
            (tile != null, 0xff615850, "同层地面"),
            (tile is { Edges.Length: > 0 }, contourInk, "网格边界"),
            (samples && tile!.Floors.Length > 0, ground, "地面采样"),
            (samples && tile!.Walls.Length > 0, wall, "边界采样"),
            (route != null && risk.LiveCount > 0, 0xff5766ff, Busy ? "实时威胁" : "威胁快照"),
            (route != null && risk.StaticCount > 0, 0xff979a9e, "推测范围"),
        ];
        int keyCount = 0;
        foreach (var key in keys) if (key.Visible) keyCount++;
        var height = ImGui.GetTextLineHeight();
        var keyWidth = ImGui.CalcTextSize("全程规划").X + 24;
        int columns = Math.Max(1, (int)((size.X - 12) / keyWidth));
        // Leave room for wrapped legends. At the smallest window size,
        // prioritize the route and goal over the caption and secondary keys.
        bool compact = size.Y < 98;
        int rows = compact ? 0 : Math.Min((keyCount + columns - 1) / columns,
            1 + (int)((size.Y - 98) / (height + 4)));
        float inset = Math.Max(0, rows - 1) * (height + 4);
        var chartSize = size - new Vector2(0, inset);
        var middle = low + chartSize * .5f;
        if (!manualView)
        {
            var view = new RouteView(here);
            // Keep street context even when stationary, without zooming out
            // to the entire tile or jumping as a worker publishes a new one.
            view.Include(here - new Vector3(21, 0, 21));
            view.Include(here + new Vector3(21, 0, 21));
            for (var i = 0; i < trail.Count; i++) view.Include(trail[i]);
            if (route != null) view.Include(route.Goal);
            if (full)
                for (var i = atlas.Next; i < atlas.FullPath.Count; ++i) view.Include(atlas.FullPath[i]);
            if (plan != null)
            {
                view.Include(position);
                for (var i = plan.Index; i < localEnd; ++i) view.Include(plan.Path[i]);
            }
            viewCenter = view.Center;
            viewScale = view.Scale(chartSize, compact ? 36 : 72);
        }
        if (ImGui.IsItemHovered())
        {
            var wheel = ImGui.GetIO().MouseWheel;
            if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) ToggleMap();
            else if (wheel != 0)
            {
                var next = Math.Clamp(viewScale * MathF.Pow(1.24f, wheel), .01f, 360);
                viewCenter += (ImGui.GetMousePos() - middle) * (1 / viewScale - 1 / next);
                viewScale = next;
                manualView = true;
            }
        }
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            viewCenter -= ImGui.GetIO().MouseDelta / viewScale;
            manualView = true;
        }

        Vector2 At(Vector3 p) => middle + (RouteView.Flat(p) - viewCenter) * viewScale;
        Vector2 Project(Vector2 p) => middle + (p - viewCenter) * viewScale;
        draw.AddRectFilled(low, high, 0xff201d19, 5);
        draw.PushClipRect(low, high, true);
        try
        {
            if (tile != null)
            {
                // Adjacent strips share the same rounded screen coordinate,
                // preventing hairline cracks when panning or zooming.
                foreach (var row in tile.Ground)
                {
                    var a = Vector2.Max(low, Pixel(Project(row.Start)));
                    var b = Vector2.Min(high, Pixel(Project(row.End)));
                    if (b.X > a.X && b.Y > a.Y) draw.AddRectFilled(a, b, surfaceInk);
                }
                foreach (var edge in tile.Edges)
                {
                    var a = Pixel(Project(edge.Start));
                    var b = Pixel(Project(edge.End));
                    if (b.X < low.X || b.Y < low.Y || a.X > high.X || a.Y > high.Y || a == b) continue;
                    draw.AddLine(a, b, contourInk);
                }
            }
            var grid = RouteView.Grid(viewScale);
            var step = grid * viewScale;
            var origin = At(Vector3.Zero) - low;
            for (var x = origin.X % step; x < size.X; x += step)
                draw.AddLine(low + new Vector2(x,0), low + new Vector2(x,size.Y), 0x12ffffff);
            for (var y = origin.Y % step; y < size.Y; y += step)
                draw.AddLine(low + new Vector2(0,y), low + new Vector2(size.X,y), 0x12ffffff);
            if (samples && tile != null)
            {
                var radius = new Vector2(Math.Clamp(viewScale * .27f, .85f, 3f));
                void Samples(Vector2[] points, uint color)
                {
                    foreach (var point in points)
                    {
                        var p = Project(point);
                        if (p.X < low.X || p.X > high.X || p.Y < low.Y || p.Y > high.Y) continue;
                        draw.AddRectFilled(p - radius, p + radius, color);
                    }
                }
                Samples(tile.Floors, ground);
                Samples(tile.Walls, wall);
            }
            if (route != null)
            {
                foreach (var (center, radius, live) in risk.Markers())
                {
                    var p = At(center);
                    var r = radius * viewScale;
                    if (p.X+r < low.X || p.Y+r < low.Y || p.X-r > high.X || p.Y-r > high.Y) continue;
                    int segments = Math.Clamp((int)(r * .5f), 12, 64);
                    draw.AddCircleFilled(p, r, live ? 0x304248f5u : 0x077b817fu, segments);
                    draw.AddCircle(p, r, live ? 0x995766ffu : 0x555e6269u, segments);
                    draw.AddCircleFilled(p, 2.6f, live ? 0xff5766ffu : 0xff797d82u);
                }
            }

            // One projected polyline per layer. Retain the final point and
            // skip only subpixel steps. Never draw a line to a guessed goal.
            var line = ArrayPool<Vector2>.Shared.Rent(1 + Math.Max(trail.Count, Math.Max(localCount, fullCount)));
            try
            {
                int count = 0;
                void Append(Vector3 point, bool last = false)
                {
                    var p = At(point);
                    if (count == 0 || Vector2.DistanceSquared(line[count - 1], p) >= (last ? .01f : 1f))
                        line[count++] = p;
                }
                void Stroke(uint tint, float thickness)
                {
                    if (count >= 2 && (tint >> 24) != 0)
                    {
                        draw.AddPolyline(ref line[0], count, ink, ImDrawFlags.None, thickness + 2);
                        draw.AddPolyline(ref line[0], count, tint, ImDrawFlags.None, thickness);
                    }
                    count = 0;
                }
                if (trail.Count > 0)
                {
                    for (int i = 0; i < trail.Count; ++i) Append(trail[i]);
                    Append(here, true);
                    Stroke(walked, 1.75f);
                }
                if (full)
                {
                    Append(position);
                    for (int i = atlas.Next; i < atlas.FullPath.Count; ++i)
                        Append(atlas.FullPath[i], i == atlas.FullPath.Count - 1);
                    Stroke(routeInk, 3);
                }
                if (plan != null && localCount > 0)
                {
                    Append(position);
                    for (int i = plan.Index; i < localEnd; ++i)
                        Append(plan.Path[i], i == localEnd - 1);
                    Stroke(routeInk, full ? 4 : 3);
                }
            }
            finally { ArrayPool<Vector2>.Shared.Return(line); }
            if (route != null)
            {
                var goal = At(route.Goal);
                draw.AddCircle(goal, 10, ink, 28, 5);
                draw.AddCircle(goal, 10, destination, 28, 2.5f);
                var label = "终点";
                var text = ImGui.CalcTextSize(label);
                var offset = new Vector2(goal.X + text.X + 20 > high.X ? -text.X - 15 : 15, -text.Y / 2);
                draw.AddText(goal + offset + Vector2.One, ink, label);
                draw.AddText(goal + offset, destination, label);
            }
            if (trail.Count > 0 || route != null)
            {
                var at = At(here);
                if (objects.LocalPlayer is { } me && float.IsFinite(me.Rotation))
                    MapPointer(draw, at, me.Rotation, ImGui.GetFontSize());
                else
                    draw.AddCircle(at, 5, 0xffffffff, 16, 2);
            }
            if (compact) return;
            var caption = $"上方为北   ·   每格 {grid:0.##} 米";
            if (tile == null && size.X >= 21 * height) caption += "   ·   暂无同层地形";
            draw.AddText(low + new Vector2(10, 8), 0xffdfd9d4, caption);
            if (ImGui.IsItemHovered() && !ImGui.IsMouseDragging(ImGuiMouseButton.Left) &&
                ImGui.GetMousePos().Y<=low.Y+height+10)
                ImGui.SetTooltip("滚轮缩放，左键拖动，双击切换大图");
            int order = 0;
            foreach (var key in keys)
            {
                if (order >= rows * columns) break;
                if (!key.Visible) continue;
                var textAt = new Vector2(low.X + 10 + order % columns * keyWidth,
                    high.Y - height - 8 - (rows - 1 - order / columns) * (height + 4));
                ++order;
                if (textAt.Y < low.Y + height + 12) continue;
                draw.AddRectFilled(textAt - new Vector2(3, 1), textAt + new Vector2(keyWidth - 6, height + 1), 0xd0201d19);
                draw.AddCircleFilled(textAt + new Vector2(4, height / 2), 3.5f, key.Tint);
                draw.AddText(textAt + new Vector2(13, 0), 0xfff2ede7, key.Text);
            }
        }
        finally { draw.PopClipRect(); }
    }
}

