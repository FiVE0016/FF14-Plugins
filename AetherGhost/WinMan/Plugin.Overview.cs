using System.Numerics;
using Dalamud.Bindings.ImGui;
using static LocalToolkit.WinMan.GhostUi;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private OverviewActions.Item[]? shownCards;
    private string[]? lastCardIds;
    private OverviewActions? lastModel;
    private List<string>? editCards;
    private string? actionError;

    // Existing profiles can still open their own shortcuts. A new or stale profile
    // must not acquire a second, implicit list of favorites.
    private bool DrawSavedShortcuts()
    {
        if (overviewActions is not { } actions || preferences?.Current.OverviewTools is not { Length: > 0 } saved)
            return false;
        if (shownCards == null || lastModel != actions || !ReferenceEquals(lastCardIds, saved))
        {
            shownCards = ResolveCards(actions.Items, saved);
            lastCardIds = saved;
            lastModel = actions;
        }
        if (shownCards.Length == 0 || !ImGui.CollapsingHeader("自定义快捷项")) return false;

        var f = Em;
        var width = Math.Max(1, ImGui.GetContentRegionAvail().X);
        DrawCardEditor(actions.Items, shownCards, width);
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var columns = width >= 48 * f ? 3 : width >= 24.6f * f ? 2 : 1;
        var cell = new Vector2(Math.Max(1, (width - (columns - 1) * gap) / columns), f * (width < 42 * f ? 4.2f : 5.1f));
        for (var i = 0; i < shownCards.Length; ++i)
        {
            if (i % columns != 0) ImGui.SameLine(0, gap);
            DrawCard(shownCards[i], cell);
            if (!ShowingFavorites) return true;
        }
        if (actionError != null) ImGui.TextWrapped(actionError);
        return false;
    }

    private static OverviewActions.Item[] ResolveCards(OverviewActions.Item[] options, string[]? ids)
    {
        if (ids is { Length: > 0 })
        {
            var cards = new List<OverviewActions.Item>(6);
            foreach (var id in ids)
            {
                if (Array.Find(options, o => o.Id == id) is { } card && !cards.Contains(card)) cards.Add(card);
                if (cards.Count == 6) break;
            }
            if (cards.Count != 0) return cards.ToArray();
        }
        return [];
    }

    private void DrawCardEditor(OverviewActions.Item[] options, OverviewActions.Item[] shown, float width)
    {
        var f = Em;
        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        var p = ImGui.GetCursorScreenPos();
        art?.Symbol(1, p + new Vector2(.58f * f, ImGui.GetFrameHeight() * .5f), f * 1.08f, Ice);
        ImGui.Dummy(new Vector2(1.33f * f, 1));
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("常用功能");
        if (preferences == null) return;
        ImGui.SameLine(Math.Max(6.4f * f, width - f * 5.45f));
        if (ImGui.Button("编辑常用"))
        {
            editCards = shown.Select(x => x.Id).ToList();
            ImGui.OpenPopup("##editTools");
        }
        if (!ImGui.BeginPopup("##editTools")) return;
        try
        {
            if (editCards == null) { ImGui.CloseCurrentPopup(); return; }
            ImGui.TextColored(ToolboxUi.Accent, $"选择 1 至 6 项    {editCards.Count}/6");
            ImGui.TextDisabled("按勾选顺序排列，取消后重选可移至末尾。");
            ImGui.Separator();
            foreach (var option in options)
            {
                var rank = editCards.IndexOf(option.Id);
                var selected = rank >= 0;
                ImGui.BeginDisabled(!selected && editCards.Count >= 6);
                try
                {
                    var caption = selected ? $"{rank + 1}   {option.Title}" : option.Title;
                    if (ImGui.Checkbox(caption + "###" + option.Id, ref selected))
                    {
                        if (selected) editCards.Add(option.Id);
                        else editCards.Remove(option.Id);
                    }
                }
                finally { ImGui.EndDisabled(); }
            }
            ImGui.Separator();
            if (ImGui.Button("恢复默认")) editCards = options.Take(6).Select(x => x.Id).ToList();
            ImGui.SameLine();
            if (ImGui.Button("取消")) ImGui.CloseCurrentPopup();
            ImGui.SameLine();
            ImGui.BeginDisabled(editCards.Count == 0);
            try
            {
                if (ImGui.Button("保存") && StoreAppearance(c => c.OverviewTools = editCards.ToArray()))
                    ImGui.CloseCurrentPopup();
            }
            finally { ImGui.EndDisabled(); }
            if (appearanceError != null) ImGui.TextWrapped(appearanceError);
        }
        finally { ImGui.EndPopup(); }
    }

    private void DrawCard(OverviewActions.Item item, Vector2 size)
    {
        var f = Em;
        var p = ImGui.GetCursorScreenPos();
        var toggle = Math.Min(f * 3.25f, size.X * .25f);
        var available = item.Available;
        var needsDredgen = !available && item.Topic == null;
        var missing = needsDredgen ? PluginNotice.PanelMissing(pi, PluginNeed.Dredgen) : null;
        var on = item.Enabled;
        var commandOnly = on && item.Id == "rotation";
        ImGui.PushID(item.Id);
        ImGui.BeginGroup();
        try
        {
            var openDetails = Hit("##details", new Vector2(size.X - toggle, size.Y));
            var hover = ImGui.IsItemHovered() || ImGui.IsItemFocused();
            if (hover) ImGui.SetTooltip(missing ?? $"{item.Title}   ·   点击查看设置\n{item.Description}");
            ImGui.SameLine(0, 0);
            ImGui.BeginDisabled(!available);
            bool clicked, overSwitch;
            try
            {
                clicked = Hit("##switch", new Vector2(toggle, size.Y));
                overSwitch = ImGui.IsItemHovered() || ImGui.IsItemFocused();
                if (overSwitch) ImGui.SetTooltip(commandOnly ? item.Description : (on ? "关闭" : "开启") + item.Title);
            }
            finally { ImGui.EndDisabled(); }
            if (openDetails)
            {
                if (item.Topic is { } topic) GoToTopic(topic);
                else OpenDredgen(item.Id);
            }
            if (clicked && available && !commandOnly)
            {
                try
                {
                    item.Toggle();
                    on = item.Enabled;
                    actionError = null;
                    overviewStatus?.Record("开关", "请求切换" + item.Title);
                }
                catch (Exception ex)
                {
                    actionError = item.Title + "切换失败，请打开详细设置检查。";
                    log?.Warning("快捷开关切换失败。{Error}", DiagnosticPrivacy.Error(ex));
                }
            }
            var d = ImGui.GetWindowDrawList();
            Surface(p, size, hover ? Light : Panel, hover || overSwitch ? Edge : Line);
            var cy = p.Y + size.Y * .5f;
            var slim = size.X < f * 15.6f;
            var hasIcon = size.X >= f * 12;
            var textX = p.X + f * (hasIcon ? (slim ? 2.83f : 4.06f) : .64f);
            var span = size.X - toggle - (textX - p.X);
            if (hasIcon)
            {
                var center = new Vector2(p.X + f * (slim ? 1.43f : 2.1f), cy);
                if (item.Icon >= 0) art?.Glyph(item.Icon, center, f * (slim ? 2.48f : 3.43f));
                else art?.Symbol(item.Id switch { "stance" => 19, "attack" => 2, "sprint" => 9, _ => 3 }, center, f * 1.95f, Ice);
            }
            Label(new(textX, cy - .73f * f), item.Title, White, span);
            var detail = available ? item.Description : missing == null ? "模块未就绪" :
                missing.Contains("下载") ? "请下载 DREDGEN" : "请启用 DREDGEN";
            if (slim && available && ImGui.CalcTextSize(detail).X * .78f > span)
                detail = commandOnly ? "/dredgen stop" : on ? "已开启" : "已关闭";
            Label(new(textX, cy + .75f * f), detail, Muted, span);
            var right = p.X + size.X - f * .56f;
            if (commandOnly)
            {
                Label(new(p.X + size.X - toggle, cy), "运行", Ice, toggle);
                return;
            }
            var r = Math.Min(f * .58f, toggle * .2f);
            var pad = new Vector2(right - r * 3.85f, cy - r);
            d.AddRectFilled(pad, new(right, cy + r), !available ? Line : on ? Track : TrackOff, r);
            d.AddRect(pad, new(right, cy + r), overSwitch || on ? Ice : Inactive, r);
            d.AddCircleFilled(new(on ? right - r : pad.X + r, cy), r * .69f, on ? Knob : available ? Muted : Inactive);
        }
        finally { ImGui.EndGroup(); ImGui.PopID(); }
    }
}
