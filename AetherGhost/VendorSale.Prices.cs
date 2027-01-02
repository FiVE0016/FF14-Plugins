using Lumina.Excel.Sheets;

namespace LocalToolkit;

internal sealed unsafe partial class VendorSale
{
    // The NPC rule includes a stack, the market rule vetoes it. Invalid
    // comparators cannot be negated into permission to sell.
    private static bool Compare(uint value, uint target, int mode) => mode switch
    {
        0 => value <= target,
        1 => value < target,
        2 => value >= target,
        3 => value > target,
        _ => false
    };

    private readonly record struct Rule(uint Npc, int NpcComparison, int Market, int MarketComparison)
    {
        internal static Rule From(Configuration c) =>
            new((uint)c.VendorSaleLimit, c.VendorNpcComparison, c.VendorMarketProtection, c.VendorMarketComparison);
        internal bool Valid => Npc is > 0 and <= 999999999 && Market is > 0 and <= 999999999 &&
            NpcComparison is >= 0 and <= 3 && MarketComparison is >= 0 and <= 3;
        internal uint ScanLimit => NpcComparison < 2 ? Npc : uint.MaxValue;
        internal bool MatchesNpc(uint price) => Valid && price > 0 && Compare(price, Npc, NpcComparison);
    }

    internal static bool AllowPrice(uint npcPrice, uint npcLimit, bool marketable, int marketPrice,
        int protection, int npcComparison, int marketComparison) =>
        new Rule(npcLimit, npcComparison, protection, marketComparison).MatchesNpc(npcPrice) &&
        (!marketable || marketPrice > 0 && !Compare((uint)marketPrice, (uint)protection, marketComparison));

    private readonly record struct Verdict(bool Allowed, string Text);
    private readonly Dictionary<uint, Verdict> prices = [];
    private ulong previewOwner;
    private long previewDeadline;
    private int previewIndex;
    internal string Quote(uint id) => prices.TryGetValue(id, out var value) ? value.Text : "待查价";
    internal bool Included(uint id) => prices.TryGetValue(id, out var value) && value.Allowed;

    private Verdict? Evaluate(SaleSlot slot, Rule rule, long now)
    {
        if (!data.GetExcelSheet<Item>().TryGetRow(slot.ItemId, out var row) || row.PriceLow != slot.Price)
            return new(false, "价格变化，保留");
        var listed = row.ItemSearchCategory.RowId != 0;
        int price = 0;
        if (listed)
        {
            var result = market?.SaleQuote(slot.ItemId, now);
            if (ReferenceEquals(result, MarketResult.Loading)) return null;
            if (result == null || result.Message != null || result.Listings.Length == 0 ||
                result.Listings.Any(x => x.Hq || x.Price <= 0))
                return new(false, "无可靠报价，保留");
            price = result.Listings.Min(x => x.Price);
        }
        var allowed = AllowPrice(slot.Price, rule.Npc, listed, price, rule.Market, rule.NpcComparison, rule.MarketComparison);
        return new(allowed, (listed ? $"市场 {price:N0}" : "不可上架") + (allowed ? " · 拟售" : " · 保护"));
    }

    private void ClearPreview()
    {
        if (previewOwner != 0) market?.CancelSaleQuote();
        prices.Clear();
        previewRequested = false;
        previewOwner = 0;
        previewIndex = 0;
        Preview = [];
    }

    private void UpdatePreview(Rule rule, long now)
    {
        if (previewOwner != 0 && previewOwner != player.ContentId) ClearPreview();
        if (previewRequested)
        {
            ClearPreview();
            if (!rule.Valid || !inventory.TryList(rule.ScanLimit, out var preview))
            { Status = "背包正在使用或未就绪，请稍后重试。"; return; }
            Preview = preview.Where(x => rule.MatchesNpc(x.Price)).ToArray();
            if (Preview.Length == 0) { Status = "背包没有符合 NPC 条件的普通物品。"; return; }
            previewOwner = player.ContentId;
            previewDeadline = now + 10000;
        }
        while (previewIndex < Preview.Length)
        {
            var slot = Preview[previewIndex];
            if (!prices.ContainsKey(slot.ItemId))
            {
                var quote = Evaluate(slot, rule, now);
                if (quote == null && now < previewDeadline)
                {
                    Status = $"正在查询国服普通品质在售价，已核对 {previewIndex}/{Preview.Length} 组。";
                    return;
                }
                prices[slot.ItemId] = quote ?? new Verdict(false, "查价超时，保留");
                previewDeadline = now + 10000;
            }
            if (++previewIndex == Preview.Length)
                Status = "预览完成。开店时会重新检查背包和有效报价。";
        }
    }
}
