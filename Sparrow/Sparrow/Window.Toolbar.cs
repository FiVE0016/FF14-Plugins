using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace Sparrow;

public sealed partial class Plugin
{
    private enum ToolIcon { Close, Stop, Expand, Restore, Fit, ZoomIn, ZoomOut, Info, Reload, Alert, Back }

    private void TopBar(Vector2 start, float width, float em, SuiteUi.Layout layout, bool wide, bool expanded)
    {
        var d = ImGui.GetWindowDrawList();
        var end = start + new Vector2(width,layout.Bar);
        d.AddRectFilled(start,end,SuiteColors.Header);
        d.AddLine(new(start.X,end.Y-1),end-Vector2.UnitY,EdgeInk);
        var left = start.X + layout.Inset;
        var right = end.X - layout.Inset;
        var y = layout.FirstY;
        bool Tool(ToolIcon icon, string tip)
        {
            var center = new Vector2(right - layout.Slot * .5f,y);
            right -= layout.Slot;
            return ToolButton(icon,center,em,tip);
        }
        if (Tool(ToolIcon.Close,"关闭窗口，保留当前行程")) open = false;
        if (wide || expanded)
        {
            d.AddLine(new(right,y-.6f*em),new(right,y+.6f*em),EdgeInk);
            right -= .28f * em;
        }
        if (Busy && Tool(ToolIcon.Stop,preview ? "停止预览" : external ?
            "停止当前路段。要结束整个行程，请在发起插件中停止。" : "停止导航并清除待恢复的目标"))
            RequestStop(true);
        if (Tool(ToolIcon.Info,panel == Panel.Review ? "回放诊断" : "导航诊断"))
            ImGui.OpenPopup("##routeInfo");
        var firstEnd = right;
        if (!wide && !expanded)
        {
            y = layout.MidY;
            right = end.X - layout.Inset;
        }
        if (panel is Panel.Navigation or Panel.Review)
        {
            if (Tool(expanded ? ToolIcon.Restore : ToolIcon.Expand,expanded ? "还原" : "放大地图"))
                ToggleMap();
            if (panel == Panel.Navigation)
            {
                if (Tool(ToolIcon.Fit,"适应路线")) ResetMapView();
                if (Tool(ToolIcon.ZoomIn,"放大比例")) Zoom(1);
                if (Tool(ToolIcon.ZoomOut,"缩小比例")) Zoom(-1);
            }
            else
            {
                if (Tool(ToolIcon.Reload,"刷新记录")) OpenReplay();
                if (historyTapes.FirstOrDefault(t => t.Fault) is { } recent &&
                    Tool(ToolIcon.Alert,"最近异常")) SelectReplay(recent);
                if (expanded && Tool(ToolIcon.Back,"返回导航")) Open();
            }
        }
        else if (Tool(ToolIcon.Back,"返回路线导航")) Open();

        if (!wide && !expanded)
        {
            var chooseWidth = Math.Min(12 * em, right - left - .48f * em);
            ImGui.SetCursorScreenPos(Pixel(new(left,layout.MidY - ImGui.GetFrameHeight() * .5f)));
            ImGui.SetNextItemWidth(Math.Max(1,chooseWidth));
            if (ImGui.BeginCombo("##SparrowPages",Pages[(int)panel].Title))
            {
                try
                {
                    foreach (var page in Pages)
                        if (ImGui.Selectable(page.Title,page.Page == panel)) PickPage(page.Page);
                }
                finally { ImGui.EndCombo(); }
            }
        }
        else firstEnd = right;

        var state = personal != null && !ActiveLeg ? "等待恢复" : Busy ?
            external ? "外部导航" : preview ? "计算预览" : "自主导航" : route?.ReadyPreview == true ? "路线预览" : "空闲";
        var title = expanded ? Pages[(int)panel].Title : "SPARROW";
        var mid = layout.FirstY;
        if (!wide)
        {
            Emblem(new(left + .8f * em,mid),.8f * em);
            left += 2.08f * em;
        }
        var label = wide ? state : title;
        if (wide)
        {
            d.AddCircleFilled(new(left+.24f*em,mid),.16f*em,Busy ? AccentInk : MutedInk,16);
            left += .86f * em;
        }
        if (left + ImGui.CalcTextSize(label).X <= firstEnd)
        {
            Label(new(left,mid),label,wide && Busy ? AccentInk : TitleInk);
            left += ImGui.CalcTextSize(label).X + em;
            var context = !wide ? state : panel == Panel.Review
                ? settings.RecordRoutes ? "只读回放" : "只读回放 · 记录已关闭"
                : panel == Panel.Navigation && route != null ? route.Mode switch
                    { TravelMode.Dive => "潜水", TravelMode.Flight => "飞行", _ => surface ? "水面" : "地面" } : "";
            if (context.Length > 0 && left + ImGui.CalcTextSize(context).X + em <= firstEnd)
            {
                d.AddLine(new(left,mid-.45f*em),new(left,mid+.45f*em),EdgeInk);
                Label(new(left+.84f*em,mid),context,MutedInk);
            }
        }
        Diagnostics(em);
        var root = ImGuiP.GetCurrentWindow();
        if ((root.Flags & ImGuiWindowFlags.NoMove) == 0 && ImGui.IsWindowHovered() &&
            ImGui.IsMouseHoveringRect(start,end + Vector2.UnitY * (expanded ? 0 : layout.Heading)) &&
            !ImGui.IsAnyItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            ImGuiP.StartMouseMovingWindow(root);
    }

    private static bool ToolButton(ToolIcon icon, Vector2 center, float em, string tip)
    {
        var d = ImGui.GetWindowDrawList();
        var offset = new Vector2(em * .94f);
        ImGui.SetCursorScreenPos(Pixel(center - offset));
        var clicked = ImGui.InvisibleButton("##Sparrow" + icon,offset * 2);
        var hover = SuiteUi.Highlighted();
        if (hover)
            d.AddRectFilled(center - offset,center + offset,WindowColors.ControlFill(false, hover),.22f*em);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
        var ink = icon is ToolIcon.Stop or ToolIcon.Alert ? AccentInk : hover ? TitleInk : TextInk;
        var weight = SuiteUi.IconStroke(em);
        Vector2 P(float x,float y) => center + new Vector2(x,y) * em;
        void Line(float x,float y,float u,float v) => d.AddLine(P(x,y),P(u,v),ink,weight);
        switch (icon)
        {
            case ToolIcon.Close:
                Line(-.35f,-.35f,.35f,.35f); Line(-.35f,.35f,.35f,-.35f); break;
            case ToolIcon.Stop:
                d.AddRectFilled(P(-.38f,-.38f),P(.38f,.38f),ink,.09f*em); break;
            case ToolIcon.ZoomIn:
            case ToolIcon.ZoomOut:
                Line(-.43f,0,.43f,0);
                if (icon == ToolIcon.ZoomIn) Line(0,-.43f,0,.43f);
                break;
            case ToolIcon.Expand:
            case ToolIcon.Restore:
            case ToolIcon.Fit:
                var corner = icon == ToolIcon.Restore ? .14f : .49f;
                var inner = .63f - corner;
                for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                {
                    Line(corner*x,corner*y,inner*x,corner*y);
                    Line(corner*x,corner*y,corner*x,inner*y);
                }
                if (icon == ToolIcon.Fit) d.AddCircleFilled(center,.16f * em,ink,12);
                break;
            case ToolIcon.Back:
                Line(-.45f,0,.48f,0); Line(-.45f,0,-.06f,-.39f); Line(-.45f,0,-.06f,.39f); break;
            case ToolIcon.Info:
                d.AddCircle(center,.5f*em,ink,24,weight);
                d.AddCircleFilled(P(0,-.21f),.068f*em,ink,12); Line(0,-.05f,0,.28f); break;
            case ToolIcon.Reload:
                d.PathArcTo(center,.44f*em,-.22f,5.26f,22);
                d.PathStroke(ink,ImDrawFlags.None,weight);
                Line(.26f,-.34f,.21f,-.61f); Line(.26f,-.34f,-.04f,-.29f); break;
            case ToolIcon.Alert:
                d.AddTriangle(P(0,-.55f),P(.54f,.44f),P(-.54f,.44f),ink,weight);
                Line(0,-.2f,0,.13f); d.AddCircleFilled(P(0,.27f),.062f*em,ink,10); break;
        }
        return clicked;
    }

    private void Zoom(int steps)
    {
        if (!(viewScale > 0)) return;
        viewScale = Math.Clamp(viewScale * MathF.Pow(1.24f,steps),.01f,360);
        manualView = true;
    }
}
