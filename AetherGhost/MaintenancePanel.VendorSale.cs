using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal static partial class MaintenancePanel
{
    private sealed class SaleEditor(Configuration saved)
    {
        internal static readonly string[] Comparisons = ["小于等于", "小于", "大于等于", "大于"];
        internal int NpcMode = saved.VendorNpcComparison is >= 0 and <= 3 ? saved.VendorNpcComparison : 0;
        internal int MarketMode = saved.VendorMarketComparison is >= 0 and <= 3 ? saved.VendorMarketComparison : 3;
        internal string Npc = PriceText(saved.VendorSaleLimit);
        internal string Market = PriceText(saved.VendorMarketProtection);

        private static string PriceText(int price) => price > 0 ? price.ToString(CultureInfo.InvariantCulture) : "";

        internal bool Matches(Configuration c, int npc, int market) =>
            npc == c.VendorSaleLimit && market == c.VendorMarketProtection &&
            NpcMode == c.VendorNpcComparison && MarketMode == c.VendorMarketComparison;

        internal readonly record struct Group(uint Id, string Name, int Stacks, long Quantity, uint Price);
        private SaleSlot[]? source;
        private HashSet<uint>? kept;
        private Group[] groups = [];

        // The inventory snapshot and saved preferences are replaced as a whole.
        // Quotes arrive separately and must still be read on every draw.
        internal Group[] Groups(VendorSale sale, HashSet<uint>? keep)
        {
            var rows = sale.Preview;
            if (ReferenceEquals(source, rows) && ReferenceEquals(kept, keep)) return groups;
            var list = new List<Group>();
            foreach (var group in rows.GroupBy(r => r.ItemId))
            {
                var first = group.First();
                list.Add(new(group.Key, first.Name, group.Count(), group.Sum(r => (long)r.Quantity), first.Price));
            }
            if (keep != null)
                foreach (var id in keep)
                    if (!list.Any(r => r.Id == id)) list.Add(new(id, sale.Name(id), 0, 0, 0));
            groups = list.ToArray();
            source = rows;
            kept = keep;
            return groups;
        }
    }

    private static int DrawSaleRule(string label, ref int mode, ref string price)
    {
        ImGui.PushID(label);
        try
        {
            var em = ImGui.GetFontSize();
            var width = ImGui.GetContentRegionAvail().X;
            var gap = ImGui.GetStyle().ItemSpacing.X;
            var combo = em * 4.5f + ImGui.GetFrameHeight();
            var title = ImGui.CalcTextSize("NPC 收购单价").X + gap;
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(label);
            if (width >= title + combo + gap + 7 * em)
                ImGui.SameLine(0, title - ImGui.CalcTextSize(label).X);
            ImGui.SetNextItemWidth(Math.Min(combo, width));
            if (ImGui.BeginCombo("##comparison", SaleEditor.Comparisons[mode]))
            {
                try
                {
                    for (int i = 0; i < SaleEditor.Comparisons.Length; ++i)
                    {
                        if (ImGui.Selectable(SaleEditor.Comparisons[i], mode == i)) mode = i;
                        if (mode == i) ImGui.SetItemDefaultFocus();
                    }
                }
                finally { ImGui.EndCombo(); }
            }
            if (width >= combo + gap + 7 * em) ImGui.SameLine();
            ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X, 10 * em));
            ImGui.InputTextWithHint("##price", "单价（金币）", ref price, 32,
                ImGuiInputTextFlags.CharsDecimal | ImGuiInputTextFlags.AutoSelectAll);
            return int.TryParse(price, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
                value is > 0 and <= 999999999 ? value : 0;
        }
        finally { ImGui.PopID(); }
    }

    private static void DrawVendorSale(ToolboxPreferences preferences, VendorSale sale, ref SaleEditor? editor,
        ref string? error)
    {
        var current = preferences.Current;
        editor ??= new(current);
        ImGui.TextWrapped("只从背包筛选白色普通品质物品，包括未受保护的装备。按单价判断，出售时整组卖出。");
        var npc = DrawSaleRule("NPC 收购单价", ref editor.NpcMode, ref editor.Npc);
        var market = DrawSaleRule("市场单价", ref editor.MarketMode, ref editor.Market);
        var valid = npc > 0 && market > 0;
        var dirty = !editor.Matches(current, npc, market);
        static string Amount(int price) => price > 0 ? $"{price:N0} 金币" : "（待填写）";
        ImGui.TextWrapped($"NPC 收购单价{SaleEditor.Comparisons[editor.NpcMode]} {Amount(npc)} 时入选。");
        ImGui.TextWrapped($"市场单价{SaleEditor.Comparisons[editor.MarketMode]} {Amount(market)} 时保留。");
        ImGui.TextWrapped("市场价取 Universalis 国服普通品质最低在售价。可上架但查不到可靠报价时保留，不可上架时只看 NPC 价格。");

        ImGui.BeginDisabled(!valid);
        try
        {
            if (ImGui.Button("保存并预览") && valid)
            {
                sale.SetRules(npc, editor.NpcMode, market, editor.MarketMode);
                current = preferences.Current;
                editor = new(current);
                dirty = !editor.Matches(current, npc, market);
                error = null;
            }
        }
        finally { ImGui.EndDisabled(); }
        if (dirty)
        {
            if (ImGui.GetContentRegionAvail().X > 13 * ImGui.GetFontSize()) ImGui.SameLine();
            if (ImGui.Button("撤销修改"))
            {
                editor = new(current);
                valid = current.VendorSaleLimit > 0 && current.VendorMarketProtection > 0;
                dirty = !editor.Matches(current, current.VendorSaleLimit, current.VendorMarketProtection);
                error = null;
            }
        }

        var enabled = current.AutoVendorSale;
        var canEnable = valid && !dirty && current.VendorSaleKeep != null;
        ImGui.BeginDisabled(!enabled && !canEnable);
        try
        {
            if (ToolboxUi.Toggle(MaintenanceHelpTopics.VendorSale.Title, ref enabled) && (!enabled || canEnable))
            {
                sale.SetEnabled(enabled);
                error = null;
            }
        }
        finally { ImGui.EndDisabled(); }
        ToolboxHelp.Inline(MaintenanceHelpTopics.VendorSale);
        if (!valid) ImGui.TextWrapped("两项单价都需填写 1 至 999,999,999 之间的整数。");
        if (dirty)
            ImGui.TextWrapped(enabled
                ? "修改尚未保存，当前仍按已保存规则出售。可先关闭开关，保存变更后需重新开启。"
                : "修改尚未保存。请先保存并预览，再开启自动出售。");
        else if (valid) ImGui.TextWrapped("预览不会出售。开启后，下次打开普通 NPC 金币商店时生效。保存变更后需重新开启。");
        ImGui.TextWrapped(sale.Status);
        DrawSalePreview(sale, editor.Groups(sale, current.VendorSaleKeep), current.VendorSaleKeep, dirty, ref error);
    }

    private static void DrawSalePreview(VendorSale sale, SaleEditor.Group[] groups, HashSet<uint>? kept,
        bool dirty, ref string? error)
    {
        if (groups.Length == 0) return;
        var stacks = 0;
        long total = 0;
        foreach (var row in groups)
        {
            if (row.Stacks == 0 || kept?.Contains(row.Id) == true || !sale.Included(row.Id)) continue;
            stacks += row.Stacks;
            total += row.Quantity * row.Price;
        }
        ImGui.Separator();
        ImGui.TextWrapped($"{(dirty ? "已保存规则的预览" : "背包预览")} · 已核价拟售 {stacks} 组，合计 {total:N0} 金币。");
        ImGui.TextWrapped("勾选保留会立即保存，对同一物品编号的所有组生效。");
        var shown = ImGui.BeginChild("##vendorPreview", new Vector2(0, ImGui.GetTextLineHeightWithSpacing() * 10));
        try
        {
            if (!shown) return;
            foreach (var row in groups)
            {
                var keep = kept?.Contains(row.Id) == true;
                if (ImGui.Checkbox($"保留##vendorKeep{row.Id}", ref keep))
                {
                    sale.SetKeep(row.Id, keep);
                    error = null;
                }
                ImGui.SameLine();
                if (row.Stacks == 0)
                {
                    ImGui.TextWrapped($"{row.Name} · 不在本次预览中");
                    continue;
                }
                var quote = sale.Quote(row.Id);
                if (keep) quote = quote.Replace(" · 拟售", "") + " · 手动保留";
                ImGui.TextWrapped($"{row.Name} × {row.Quantity:N0} · NPC {row.Price:N0} · {quote}");
            }
        }
        finally { ImGui.EndChild(); }
    }
}
