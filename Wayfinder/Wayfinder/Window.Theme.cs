using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;

namespace Wayfinder;

public sealed partial class Plugin
{
    private enum View { Quests, All, Map, Blacklist, Settings, Manual, Records }
    private View page;
    private int manualTab;

    private static readonly SuiteColors WindowColors = new(0xBFAAFF, 0x3D2F51, 0x9762F2);
    private static uint AccentInk => UiPaint.Pack(WindowColors.Accent);
    private static uint TitleInk => SuiteColors.TitleInk;
    private static uint MutedInk => SuiteColors.MutedInk;
    private static uint LightInk => SuiteColors.TextInk;
    private static uint HoverInk => WindowColors.HoverInk;
    private static uint RuleInk => SuiteColors.Rule;
    private static readonly (View Page, string Label, string Caption, string Number)[] Pages =
    [
        (View.Quests, "已接任务", "下一步目标与执行方式", "01"),
        (View.All, "全部任务", "角色完成情况与任务检索", "02"),
        (View.Map, "当前地图", "按接取地点查看任务", "03"),
        (View.Blacklist, "任务黑名单", "查看与管理自动跳过的任务", "04"),
        (View.Settings, "设置", "对话、交付与行程偏好", "05"),
        (View.Manual, "使用说明", "入门、版本与插件推荐", "06"),
        (View.Records, "执行记录", "最近 100 条，最新记录在上方", "07"),
    ];

    private static readonly string BuildLabel = "v" + typeof(Plugin).Assembly.GetName().Version;

    // Use the current atlas at its native size. In particular, fractional
    // layout widths must not turn into fractional glyph origins or scaling.
    private static Vector2 Pixel(Vector2 p) => new(MathF.Round(p.X), MathF.Round(p.Y));

    private static void Caption(Vector2 anchor, string text, uint ink, float alignment = 0)
    {
        var size = ImGui.CalcTextSize(text);
        ImGui.GetWindowDrawList().AddText(Pixel(anchor - new Vector2(size.X * alignment, size.Y * .5f)), ink, text);
    }

    private static void Diamond(Vector2 center, float radius, uint tint)
    {
        var x = new Vector2(radius, 0);
        var y = new Vector2(0, radius);
        ImGui.GetWindowDrawList().AddQuadFilled(center - y, center + x, center + y, center - x, tint);
    }

    private static void Mark(View view, Vector2 center, float em, uint ink)
    {
        var d = ImGui.GetWindowDrawList();
        var weight = SuiteUi.IconStroke(ImGui.GetFontSize());
        Vector2 P(float x, float y) => center + new Vector2(x, y) * (em * .05f);
        void Stroke(float x1, float y1, float x2, float y2) => d.AddLine(P(x1, y1), P(x2, y2), ink, weight);
        switch (view)
        {
            case View.Quests:
                d.AddRect(P(-7,-9), P(7,9), ink, em * .10f, ImDrawFlags.None, weight);
                Stroke(-3, -10, 3, -10);
                Stroke(-4, 0, -1, 3); Stroke(-1, 3, 4, -3);
                break;
            case View.All:
                for (var side = -1; side <= 1; side += 2)
                {
                    Stroke(0, -6, side * 9, -8); Stroke(0, 8, side * 9, 6);
                    Stroke(side * 9, -8, side * 9, 6);
                }
                Stroke(0, -6, 0, 8);
                break;
            case View.Map:
                Stroke(-9, -6, -3, -9); Stroke(-3, -9, 3, -6); Stroke(3, -6, 9, -9);
                Stroke(-9, 9, -3, 6); Stroke(-3, 6, 3, 9); Stroke(3, 9, 9, 6);
                Stroke(-9,-6,-9,9); Stroke(-3,-9,-3,6); Stroke(3,-6,3,9); Stroke(9,-9,9,6);
                break;
            case View.Blacklist:
                d.AddCircle(center, em * .45f, ink, 24, weight);
                Stroke(-6, -6, 6, 6);
                break;
            case View.Settings:
                for (var i = -1; i <= 1; ++i)
                {
                    var knob = i == 0 ? -4 : 3;
                    Stroke(-9, i * 7, knob - 2, i * 7); Stroke(knob + 2, i * 7, 9, i * 7);
                    d.AddCircle(P(knob, i * 7), em * .115f, ink, 12, weight);
                }
                break;
            case View.Records:
                ClockIcon(center, em, ink);
                break;
            case View.Manual:
                Stroke(-10,-3,0,-8); Stroke(0,-8,10,-3); Stroke(10,-3,0,2); Stroke(0,2,-10,-3);
                Stroke(-6,-1,-6,5); Stroke(-6,5,0,8); Stroke(0,8,6,5); Stroke(6,5,6,-1);
                Stroke(10,-3,10,5);
                break;
        }
    }

    private static void ClockIcon(Vector2 center, float em, uint ink)
    {
        var draw = ImGui.GetWindowDrawList();
        var weight = SuiteUi.IconStroke(ImGui.GetFontSize());
        draw.AddCircle(center, em * .46f, ink, 24, weight);
        draw.AddLine(center, center - Vector2.UnitY * (.29f * em), ink, weight);
        draw.AddLine(center, center + new Vector2(.21f, .14f) * em, ink, weight);
    }

    private static void Gear(Vector2 center, float size, uint ink)
    {
        var d = ImGui.GetWindowDrawList();
        var unit = size / 24;
        var stroke = SuiteUi.IconStroke(ImGui.GetFontSize());
        for (var i = 0; i < 32; i++)
        {
            var angle = i * MathF.Tau / 32;
            d.PathLineTo(center + new Vector2(MathF.Sin(angle), -MathF.Cos(angle)) * (i % 4 < 2 ? 10.7f : 8f) * unit);
        }
        d.PathStroke(ink, ImDrawFlags.Closed, stroke);
        d.AddCircle(center, 3.65f * unit, ink, 24, stroke);
    }

    private long compassRetry;

    private void Compass(Vector2 center, float side)
    {
        var d = ImGui.GetWindowDrawList();
        var lo = Pixel(center - new Vector2(side * .5f));
        if (textures != null && Environment.TickCount64 >= compassRetry)
        {
            try
            {
                if (textures.GetFromManifestResource(typeof(Plugin).Assembly, "Wayfinder.Compass.png")
                    .GetWrapOrDefault() is { } emblem)
                {
                    d.AddImage(emblem.Handle, lo, lo + new Vector2(MathF.Round(side)), Vector2.Zero, Vector2.One, 0xFFFFFFFF);
                    return;
                }
            }
            catch (Exception) { compassRetry = Environment.TickCount64 + 10000; }
        }
        d.AddCircle(center, side * .43f, AccentInk, 36, 1.3f);
        Diamond(center, side * .32f, AccentInk);
        Diamond(center, side * .20f, UiPaint.Pack(SuiteColors.Rail));
    }

    private static void Section(string text, string? help = null) =>
        SuiteUi.Section(text, WindowColors.Accent, RuleInk, help == null ? null : () => Help(help));

    private static bool Switch(string label, ref bool value) =>
        SuiteUi.Toggle(label, ref value, WindowColors.Accent, WindowColors.ToggleOn, SuiteColors.ToggleOff);
}
