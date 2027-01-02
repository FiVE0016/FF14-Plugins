using System.Numerics;
using Dalamud.Bindings.ImGui;
using LocalToolkit.Styling;
using Page = LocalToolkit.MaintenancePanel.PvpPage;

namespace LocalToolkit;

internal sealed partial class DredgenWindow
{
    private long copiedUntil;

    private void DrawToolbar(ImGuiWindowPtr root, Vector2 pos, float width, float height, float pad, float em, bool wide)
    {
        var draw = ImGui.GetWindowDrawList();
        var edge = pos + new Vector2(width, height);
        draw.AddRectFilled(pos, edge, Surface(UiPart.Header, Skin.Base, 176));
        draw.AddLine(new(pos.X, edge.Y - 1), edge - Vector2.UnitY, Line);
        var first = pos.Y + height * (wide ? .5f : .25f);
        var mid = wide ? first : pos.Y + height * .75f;
        var slot = Math.Clamp(width * .05f, em * 2.02f, em * 2.55f);
        var right = edge.X - pad;
        var close = new Vector2(right - slot * .5f, first);
        if (Tool(Glyph.Close, close, em, "关闭主窗口")) open = false;
        if (wide)
        {
            right -= slot;
            draw.AddLine(new(right, mid - em * .6f), new(right, mid + em * .6f), Line);
            right -= em * .28f;
        }
        else
        {
            if (Tool(Glyph.Window, close - new Vector2(2 * slot, 0), em, "切换战斗小窗", combat.QuickOpen))
                ToggleQuick();
        }
        if (Tool(Glyph.Gear, new(right - slot * (wide ? .5f : 1.5f), first), em, "主题、界面配色、透明度与鼠标穿透"))
            ImGui.OpenPopup("##appearance");
        if (wide) right -= slot;
        if (Tool(Glyph.Book, new(right - slot * .5f, mid), em, "使用说明", view == View.Manual))
            Navigate(view == View.Manual ? View.Battle : View.Manual);
        if (Tool(Glyph.Star, new(right - slot * 1.5f, mid), em, "我的收藏", view == View.Favorites))
            Navigate(view == View.Favorites ? View.Battle : View.Favorites);
        right -= slot * 2 + .38f * em;
        var left = pos.X + pad;
        var job = combat.CurrentJob;
        var name = MaintenancePanel.PvpJobName(job);
        const string label = "自动循环";
        var labelWidth = ImGui.CalcTextSize(label).X;
        // Reserve room for the switch, help button and the right toolbar first.
        // The role emblem is decorative and can disappear on a narrow window.
        var limit = wide ? right - em * 6.6f : edge.X - pad - slot * 3;
        var jobWidth = limit - left - labelWidth - ToolboxHelp.InlineWidth - 4.61f * em;
        var box = (wide ? 1.87f : 1.63f) * em;
        var nameWidth = ImGui.CalcTextSize(name).X;
        if (!wide && jobWidth >= 1.5f * em)
        {
            var badgeSize = Math.Min(jobWidth - .5f * em, 2.05f * em);
            Brand(DredgenTheme.Current, new(left + badgeSize * .5f, first), badgeSize, 0xFFFFFFFF);
            left += badgeSize + .5f * em;
            jobWidth -= badgeSize + .5f * em;
        }
        if (jobWidth >= nameWidth + box + .55f * em)
        {
            var start = new Vector2(left, first - box * .5f);
            draw.AddRectFilled(start, start + new Vector2(box), Surface(UiPart.Decoration, Skin.Hover, 168), .3f * em);
            Icon(job switch
            {
                19 or 21 or 32 or 37 => Glyph.Shield,
                24 or 28 or 33 or 40 => Glyph.Heal,
                23 or 31 or 38 => Glyph.Target,
                25 or 27 or 35 or 42 => Glyph.Flame,
                _ => Glyph.Swords,
            }, new(left + box * .5f, first), em * 1.06f, Accent);
            left += box + .55f * em;
            jobWidth -= box + .55f * em;
        }
        if (jobWidth >= nameWidth)
        {
            Text(new(left, first), name, White);
            left += nameWidth + em * .8f;
            draw.AddLine(new(left, first - .55f * em), new(left, first + .55f * em), Line);
            left += .85f * em;
        }
        var switchStart = left + labelWidth + .62f * em;
        var switchEnd = switchStart + 2.34f * em;
        if (Hit("##rotation", new(left, first - .87f * em), new(switchEnd - left, 1.74f * em)))
        {
#if JOURNAL
            combat.JournalPanel(combat.AutomationHeld ? "停止循环" : "启动循环");
#endif
            if (combat.AutomationHeld) combat.RunCommand("stop");
            else combat.StartRotation();
        }
        var held = combat.AutomationHeld;
        var hover = ImGui.IsItemHovered();
        if (hover) ImGui.SetTooltip(held ? "停止自动循环 · /dredgen stop" : "开启自动循环 · /dredgen start");
        Text(new(left, first), label, hover ? White : Soft);
        var r = em * .61f;
        var a = new Vector2(switchStart, first - r);
        var b = new Vector2(switchEnd, first + r);
        if (held) draw.AddRectFilled(a - new Vector2(2), b + new Vector2(2), Surface(UiPart.Decoration, Skin.Accent, 42), r + 2);
        draw.AddRectFilled(a, b, UiPaint.Ink(held ? UiPart.ToggleOn : UiPart.ToggleOff,
            DredgenTheme.Ink(held ? Skin.Pressed : Skin.Raised)), r);
        draw.AddRect(a, b, held ? Accent : Line, r);
        draw.AddCircleFilled(new(held ? b.X - r : a.X + r, first), .69f * r,
            UiPaint.Ink(UiPart.Knob, DredgenTheme.Ink(held ? Skin.Text : Skin.Secondary)), 18);
        ToolboxHelp.Inline(ToolboxHelp.PvpRotation);

        if (wide) left = Math.Max(switchEnd + ToolboxHelp.InlineWidth + em * .68f, right - 17f * em);
        else
        {
            left = pos.X + pad;
            var fullWidth = ImGui.CalcTextSize(InputSettingsPage.Title).X + ImGui.GetFrameHeight() + 2 * ImGui.GetStyle().FramePadding.X;
            var menuWidth = Math.Min(Math.Max(9.6f * em, fullWidth), .57f * (right - left));
            ImGui.SetCursorScreenPos(new(left, mid - ImGui.GetFrameHeight() * .5f));
            ImGui.SetNextItemWidth(menuWidth);
            var caption = view == View.Guide ? GuideTitle : view == View.Favorites ? "收藏" : view == View.Manual ? "使用说明" :
                Navigation[(int)MaintenancePanel.ActivePage].Name;
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(em * .52f));
            try
            {
                if (ImGui.BeginCombo("##page", caption, ImGuiComboFlags.HeightLarge))
                {
                    try
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, Accent);
                        try
                        {
                            if (ImGui.Selectable(GuideTitle, view == View.Guide && !Listing)) OpenGuide();
                        }
                        finally { ImGui.PopStyleColor(); }
                        ImGui.Separator();
                        foreach (var (page, _, number, title, _) in Navigation)
                        {
                            if (GroupStart(page) is { } group)
                            {
                                if (page != Page.Jobs) ImGui.Separator();
                                ImGui.TextDisabled(group);
                            }
                            if (ImGui.Selectable(number + "  " + title, IsSelected(page)))
                                SelectPage(page);
                        }
                    }
                    finally { ImGui.EndCombo(); }
                }
            }
            finally { ImGui.PopStyleVar(); }
            left += menuWidth + .42f * em;
        }
        DrawSearch(left, right, mid, em);

        // Let ImGui keep ownership of window movement and multi-viewport transitions.
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() &&
            ImGui.IsMouseHoveringRect(pos, edge) && (root.Flags & ImGuiWindowFlags.NoMove) == 0)
            ImGuiP.StartMouseMovingWindow(root);
    }

    private void DrawSearch(float left, float right, float mid, float em)
    {
        var draw = ImGui.GetWindowDrawList();
        var h = ImGui.GetFrameHeight();
        var a = new Vector2(left, mid - h * .5f);
        var b = new Vector2(right, a.Y + h);
        var reset = search.Length > 0;
        var back = !reset && returnQuery != null;
        var icon = right - left > 6 * em;
        draw.AddRectFilled(a, b, Surface(UiPart.Input, Skin.Raised, 190), .24f * em);
        if (icon) Icon(Glyph.Search, new(left + .84f * em, mid), .9f * em, Muted);
        var input = left + (icon ? 1.24f * em : 0);
        ImGui.SetCursorScreenPos(new(input, a.Y));
        ImGui.SetNextItemWidth(Math.Max(2 * em, right - input - (reset || back ? h : 0)));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero);
        try
        {
            if (focusSearch) { ImGui.SetKeyboardFocusHere(); focusSearch = false; }
            var changed = ImGui.InputTextWithHint(alternateSearch ? "##searchAlt" : "##search", right - input >= 8 * em ? "搜索功能或命令" : "搜索", ref search, 96);
            if (changed)
            {
                view = View.Battle;
                destination = null;
                scrollToStart = false;
                returnQuery = null;
            }
            else if (view != View.Favorites && !string.IsNullOrWhiteSpace(search) && search == lastQuery &&
                     (ImGui.IsItemActive() || ImGui.IsItemDeactivated()) &&
                     (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false)))
            {
                // Never open stale matches or accept the keystroke committing IME text.
                OpenResult(0);
            }
        }
        finally { ImGui.PopStyleColor(); }
        draw.AddRect(a, b, ImGui.IsItemActive() ? Accent : Line, .24f * em);
        if (reset && Tool(Glyph.Clear, new(right - h * .5f, mid), em * .73f, "清空搜索"))
            Navigate(View.Battle);
        else if (back && returnQuery is { } previous && Tool(Glyph.Back, new(right - h * .5f, mid), em * .73f, "返回搜索结果"))
        {
            Navigate(View.Battle);
            search = previous;
        }
    }

    private void DrawFooter(Vector2 pos, float width, float height, float pad, float em, bool wide)
    {
        var draw = ImGui.GetWindowDrawList();
        var mid = pos.Y + height * .5f;
        draw.AddLine(pos, pos + new Vector2(width, 0), Line);
        var right = pos.X + width - pad;
        if (wide)
        {
            var command = "/dredgen";
            var commandWidth = ImGui.CalcTextSize(command).X;
            Text(new(right - commandWidth, mid), command, Soft);
            right -= commandWidth + .85f * em;
            draw.AddLine(new(right, mid - .4f * em), new(right, mid + .4f * em), Line);
            right -= .84f * em;
        }
        var through = preferences.Current.MouseClickThrough;
        var opacity = through ? "穿透中" : wide ? $"透明度   {Transparency}%" : $"{Transparency}%";
        var opacityWidth = ImGui.CalcTextSize(opacity).X;
        right -= opacityWidth;
        if (Hit("##footerAlpha", new(right, mid - .72f * em), new(opacityWidth, 1.44f * em)))
            ImGui.OpenPopup("##appearance");
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(through ? "按住 " + preferences.Current.InteractKey.Label +
            " 可操作窗口，也可以输入 /dredgen mouse 关闭穿透。" : "调整主题、界面配色、透明度与鼠标穿透");
        Text(new(right, mid), opacity, ImGui.IsItemHovered() ? White : through ? Accent : Soft);
        right -= em * 1.45f + ToolboxHelp.InlineWidth;
        if (Tool(Glyph.Copy, new(right, mid), em * .83f,
            Environment.TickCount64 < copiedUntil ? "已复制 /dredgen start" : "复制启动宏 · /dredgen start"))
        {
            ImGui.SetClipboardText(PvpTargetPolicy.StartMacro);
            copiedUntil = Environment.TickCount64 + 2500;
        }

        ToolboxHelp.Inline(ToolboxHelp.CopyToggle);
        var preview = MaintenancePanel.RadarPreviewRequested && !combat.Awareness.Active;
        var mode = preferences.Current.PvpWhileSheathed ? "收刀也输出" : "收刀暂停";
        var status = preview ? "局外预览    ·    模拟数据，不触发战斗操作或提示音" : $"{mode}    ·    {combat.ShortStatus}";
        Icon(Glyph.Eye, new(pos.X + pad + .42f * em, mid), .9f * em, Muted);
        var text = new Vector2(pos.X + pad + 1.42f * em, mid);
        var end = new Vector2(right - em, pos.Y + height);
        draw.PushClipRect(pos, end, true);
        try { Text(text, status, Soft); }
        finally { draw.PopClipRect(); }
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, end))
            ImGui.SetTooltip(status);
    }
}
