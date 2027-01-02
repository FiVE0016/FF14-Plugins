using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private static bool radarPreview;
    private static int radarOptionsFrame = -5;
    private static int? radarSizeDraft;
    private static float? radarXDraft, radarYDraft, radarAngleDraft;
    private static float? radarAboveDraft, radarBelowDraft;
    private static string? radarLayoutError, radarSoundError, radarTestError;
    private static Vector2? radarDrag;
    private static Vector2 radarGrabOffset;
    private static int radarGrabFrame = -5;

    // The overlay is drawn before the settings window. Preview expires when the page closes.
    private static bool RadarOptionsVisible => ImGui.GetFrameCount() - radarOptionsFrame is 0 or 1;
    internal static bool RadarPreviewRequested => radarPreview && RadarOptionsVisible;

    // Hidden controls stay hidden during help navigation. Scroll to the prerequisite instead.
    private static void RadarPrerequisite(HelpTopic topic) => ToolboxUi.Reveal(topic);

    private static void SaveRadar(ToolboxPreferences p, Action<Configuration> change)
    {
        try
        {
            p.Update(change);
            radarLayoutError = null;
        }
        catch (Exception error)
        {
            radarLayoutError = $"雷达设置保存失败，仍沿用原设置。{DiagnosticPrivacy.Error(error)}";
        }
    }

    private static void DrawRadarOptions(PvpCombatModule combat)
    {
        var p = combat.Preferences;
        var c = p.Current;
        if (!RadarOptionsVisible)
        {
            radarPreview = false;
            radarColorDraft = null;
            radarSizeDraft = null;
            radarXDraft = radarYDraft = radarAngleDraft = null;
            radarAboveDraft = radarBelowDraft = null;
            radarTestError = null;
            // A search may already have selected a job for this first frame.
            if (ToolboxUi.Jump != ToolboxHelp.RadarRangeHelp["射程职业"]) radarEditJob = 0;
            radarOffsetDraft = radarRangeDraft = null;
            radarConfirmReset = false;
            radarRangeError = null;
        }
        radarOptionsFrame = ImGui.GetFrameCount();
        var width = MathF.Max(ImGui.GetFontSize() * 3, MathF.Min(ImGui.GetFontSize() * 13,
            ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize("雷达大小").X -
            ImGui.GetStyle().ItemInnerSpacing.X - ToolboxHelp.InlineWidth));
        if (tacticalTab == 1)
        {
            DrawRadarRange(combat, width);
            return;
        }
        if (tacticalTab == 2)
        {
            var em = ImGui.GetFontSize();
            var style = ImGui.GetStyle();
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,
                new System.Numerics.Vector2(style.ItemSpacing.X, Math.Max(style.ItemSpacing.Y, em * .56f)));
            try
            {
                CombatSection("极限技音效");
                DrawLimitSound(combat);
                ImGui.Spacing();
                CombatSection("雷达警报");
                DrawCombatOption(p, null, ToolboxHelp.PvpRadarSound, ToolboxHelp.PvpRadarSound.Title,
                    static n => n.PvpRadarSound, static (n, v) => n.PvpRadarSound = v, ref radarSoundError);
                DrawRadarAudioStatus(combat);
                ImGui.Spacing();
                CombatSection("事件与音量");
                DrawRadarSoundPicker(combat);
            }
            finally { ImGui.PopStyleVar(); }
            return;
        }
        ImGui.Separator();
        if (c.WantsTacticalMinimap)
            ImGui.TextWrapped("小地图接管时不重复显示独立浮层。下方浮层内容、大小和位置留作备用，接管范围与线宽在「地图接管」中设置。");
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("浮层内容", MapModes[c.PvpMapView]))
        {
            try
            {
                for (var i = 0; i < MapModes.Length; i++)
                {
                    var selected = i;
                    if (ImGui.Selectable(MapModes[i], c.PvpMapView == i))
                        SaveRadar(p, n => n.PvpMapView = selected);
                }
            }
            finally { ImGui.EndCombo(); }
        }
        ToolboxHelp.Inline(ToolboxHelp.RadarViewHelp["浮层内容"]);
        var canRotate = c.PvpMapView != 1 || c.WantsTacticalMinimap;
        if (!canRotate)
        {
            RadarPrerequisite(ToolboxHelp.RadarViewHelp["跟随镜头朝向"]);
            RadarPrerequisite(ToolboxHelp.RadarViewHelp["固定朝向"]);
        }
        if (c.PvpMapView == 1) ImGui.TextWrapped("全场浮层朝向由「地图接管 → 大地图跟随镜头」控制，人数按技能射程统计。");
        else ImGui.TextWrapped($"独立浮层半径 {combat.DistanceFor(c.PvpDistances.RadarMode, c.PvpDistances.Radar):0.#} 米，可在「距离设置」修改。接管小地图时跟随原版缩放。");
        var enabled = c.PvpRadar && c.PvpTacticalHud;
        if (!enabled || combat.Awareness is { Active: true }) radarPreview = false;
        if (!enabled) ImGui.TextWrapped("开启「战术地图浮层」和「显示战术浮层」后生效。");
        if (enabled && combat.Awareness is not { Active: true })
        {
            ToolboxUi.Toggle("局外预览浮层", ref radarPreview);
            ToolboxHelp.Inline(ToolboxHelp.RadarViewHelp["局外预览浮层"]);
        }
        else RadarPrerequisite(ToolboxHelp.RadarViewHelp["局外预览浮层"]);
        if (!radarPreview) RadarPrerequisite(ToolboxHelp.RadarViewHelp["预览场景"]);

        var locked = c.PvpRadarLocked;
        if (ToolboxUi.Toggle("锁定雷达位置", ref locked))
            SaveRadar(p, next => next.PvpRadarLocked = locked);
        ToolboxHelp.Inline(ToolboxHelp.PvpRadarLayout);
        if (locked)
        {
            RadarPrerequisite(ToolboxHelp.RadarViewHelp["水平位置"]);
            RadarPrerequisite(ToolboxHelp.RadarViewHelp["垂直位置"]);
        }
        if (!locked) ImGui.TextWrapped("可拖出屏幕边缘。拖动位置数值微调，或在右侧直接输入，支持负数和超过 100%。");

        DrawRadarStyle(p, width);
        var size = Math.Clamp(radarSizeDraft ?? c.PvpRadarSize, 50, 250);
        var sizeCommit = PvpNumber.Int("雷达大小", ref size, 50, 250, "%d%%", width, out var sizeActive);
        radarSizeDraft = sizeActive ? size : null;
        if (sizeCommit && size != c.PvpRadarSize)
            SaveRadar(p, next => next.PvpRadarSize = size);
        ToolboxHelp.Inline(ToolboxHelp.RadarViewHelp["雷达大小"]);

        void Adjust(string label, float current, float? max, string format, ref float? draft,
            Action<Configuration, float> write, bool height = false)
        {
            var value = draft ?? current;
            if (max is { } limit) value = Math.Clamp(value, 0, limit);
            var available = Math.Max(3 * ImGui.GetFontSize(), ImGui.GetContentRegionAvail().X -
                ImGui.CalcTextSize(label).X - ImGui.GetStyle().ItemInnerSpacing.X - ToolboxHelp.InlineWidth);
            // Leave room for small differences around one metre on a short slider.
            var commit = PvpNumber.Float(label, ref value, 0, max ?? 0, format, Math.Min(width, available),
                out var active, drag: max == null, logarithmic: height);
            draft = active ? value : null;
            if (commit && value != current)
                SaveRadar(p, next => write(next, value));
            ToolboxHelp.Inline(ToolboxHelp.RadarViewHelp[label]);
        }

        if (!locked)
        {
            Adjust("水平位置", c.PvpRadarX, null, "%.1f%%", ref radarXDraft, static (n, v) => n.PvpRadarX = v);
            Adjust("垂直位置", c.PvpRadarY, null, "%.1f%%", ref radarYDraft, static (n, v) => n.PvpRadarY = v);
        }
        else radarXDraft = radarYDraft = null;

        var follow = c.PvpRadarFollowCamera;
        if (canRotate && ToolboxUi.Toggle("跟随镜头朝向", ref follow))
            SaveRadar(p, next => next.PvpRadarFollowCamera = follow);
        if (canRotate) ToolboxHelp.Inline(ToolboxHelp.RadarViewHelp["跟随镜头朝向"]);
        if (canRotate && !follow)
        {
            Adjust("固定朝向", c.PvpRadarAngle, 360, "%.1f°", ref radarAngleDraft, static (n, v) => n.PvpRadarAngle = v);
            ImGui.TextWrapped("雷达上方指向  0° 北 · 90° 东 · 180° 南 · 270° 西");
        }
        else
        {
            radarAngleDraft = null;
            if (canRotate) RadarPrerequisite(ToolboxHelp.RadarViewHelp["固定朝向"]);
        }
        if (ImGui.Button("雷达移回屏幕中央"))
            SaveRadar(p, static n => { n.PvpRadarX = 50; n.PvpRadarY = 50; });
        ToolboxHelp.Inline(ToolboxHelp.RadarViewHelp["雷达移回屏幕中央"]);
        ToolboxHelp.SameLineIfFits(ImGui.CalcTextSize("恢复默认雷达布局").X + 2 * ImGui.GetStyle().FramePadding.X + ToolboxHelp.InlineWidth);
        if (ImGui.Button("恢复默认雷达布局"))
        {
            SaveRadar(p, static n =>
            {
                n.PvpRadarStyle = RadarStyle.Classic;
                n.PvpMapView = 0;
                n.PvpRadarSize = 100;
                n.PvpRadarLocked = true;
                n.PvpRadarX = 100;
                n.PvpRadarY = 45;
                n.PvpRadarAngle = 0;
                n.PvpRadarFollowCamera = false;
            });
        }
        ToolboxHelp.Inline(ToolboxHelp.RadarViewHelp["恢复默认雷达布局"]);
        ImGui.Spacing();
        CombatSection("玩家高差");
        Adjust("向上三角高差", c.PvpMap.TriangleAbove, PvpAwareness.MaxHeight, "%.2f 米", ref radarAboveDraft,
            static (n, v) => n.PvpMap = n.PvpMap with { TriangleAbove = v }, height: true);
        Adjust("向下三角高差", c.PvpMap.TriangleBelow, PvpAwareness.MaxHeight, "%.2f 米", ref radarBelowDraft,
            static (n, v) => n.PvpMap = n.PvpMap with { TriangleBelow = v }, height: true);
        CombatNote("比较双方脚下高度。高差在设定范围内或刚好等于边界时显示圆点。");
        if (ImGui.SmallButton("恢复默认高差"))
        {
            radarAboveDraft = radarBelowDraft = null;
            SaveRadar(p, static n => n.PvpMap = n.PvpMap with
            {
                TriangleAbove = PvpAwareness.DefaultHeight, TriangleBelow = PvpAwareness.DefaultHeight
            });
        }
        ToolboxHelp.Inline(ToolboxHelp.RadarViewHelp["恢复默认高差"]);
        if (radarLayoutError != null) ImGui.TextWrapped(radarLayoutError);
        DrawRadarColors(p);
    }

    private static bool RadarIntersectsViewport(Vector2 origin, Vector2 size)
    {
        var viewport = ImGui.GetMainViewport();
        var local = origin - viewport.Pos;
        return local.X < viewport.Size.X && local.Y < viewport.Size.Y && local.X + size.X > 0 && local.Y + size.Y > 0;
    }

    private static Vector2 DragRadar(ToolboxPreferences p, PvpRadarLayout layout, Vector2 percent, float height,
        PvpMiniLayers? layers)
    {
        var frame = ImGui.GetFrameCount();
        if (frame - radarGrabFrame != 1) radarDrag = null;
        var pos = radarDrag ?? percent;
        var origin = layout.Origin(pos.X, pos.Y);
        var size = new Vector2(layout.Width, height);
        // A saved offscreen radar must not leave an invisible input window behind.
        if (!radarDrag.HasValue)
        {
            if (!RadarIntersectsViewport(origin, size)) return origin;
            var pointer = ImGui.GetMousePos();
            if (layers != null && layers.Covered(pointer, pointer + Vector2.One)) return origin;
        }
        ImGui.SetNextWindowViewport(ImGui.GetMainViewport().ID);
        ImGui.SetNextWindowPos(origin, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav;
        if (layers != null) flags |= ImGuiWindowFlags.NoBringToFrontOnFocus;
        flags |= WindowMouse.Flags(p.Current.MouseClickThrough);
        var visible = ImGui.Begin("###LocalToolkit.Pvp.RadarDrag", flags);
        try
        {
            // The hit window must stay behind plugin windows just like the background drawing.
            if (layers != null) ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
            if (visible) ImGui.InvisibleButton("##RadarDragArea", size);
            // Keep the current grab until release even when the entire map is clipped.
            var active = visible ? ImGui.IsItemActive() : radarDrag.HasValue && ImGui.IsMouseDown(ImGuiMouseButton.Left);
            if (active || (visible && ImGui.IsItemHovered())) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
            if (active)
            {
                var mouse = ImGui.GetMousePos();
                if (!float.IsFinite(mouse.LengthSquared())) return origin;
                if (!radarDrag.HasValue) radarGrabOffset = mouse - origin;
                if (ImGui.IsMouseDragging(ImGuiMouseButton.Left))
                    pos = layout.Percentages(mouse - radarGrabOffset, percent);
                radarDrag = pos;
                radarGrabFrame = frame;
                return layout.Origin(pos.X, pos.Y);
            }
            if (radarDrag.HasValue)
            {
                radarDrag = null;
                if (ImGui.IsMouseReleased(ImGuiMouseButton.Left) && pos != percent)
                    SaveRadar(p, next => { next.PvpRadarX = pos.X; next.PvpRadarY = pos.Y; });
            }
            return origin;
        }
        finally
        {
            WindowMouse.Finish();
            ImGui.End();
            ImGui.PopStyleVar(3);
        }
    }
}
