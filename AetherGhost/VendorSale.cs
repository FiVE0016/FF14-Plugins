using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace LocalToolkit;

// One immutable list per shop visit. Never enqueue new purchases, retry an
// uncertain sale, or advance to a different stack without both receipts.
internal sealed unsafe partial class VendorSale : IDisposable
{
    private readonly ToolboxPreferences preferences;
    private readonly IFramework framework;
    private readonly IGameGui gui;
    private readonly IClientState client;
    private readonly ICondition flags;
    private readonly IPlayerState player;
    private readonly IPluginLog log;
    private readonly IDataManager data;
    private readonly IObjectTable objects;
    private readonly VendorSaleInventory inventory;
    private readonly MarketPriceModule? market;
    private readonly record struct Visit(ulong Character, uint Territory, ushort Shop, nint Window, nint Handler,
        uint Store, nint Npc, Rule Rules);
    private Visit visit;
    private SaleSlot[] plan = [];
    private int index, beforeCount, skipped;
    private uint beforeGil;
    private long next, due, deadline, closedAt;
    private bool armed, disposed, previewRequested, sent, quantitySet, quantitySent, confirmSent;
    private bool checkingPrice;
    private bool inspectExistingShop = true;
    private int observed;
    internal SaleSlot[] Preview { get; private set; } = [];
    internal string Status { get; private set; } = "默认关闭。预览只读取背包，不会出售。";

    internal VendorSale(ToolboxPreferences preferences, IFramework framework, IGameGui gui, IClientState client,
        ICondition flags, IPlayerState player, IPluginLog log, IDataManager data, IObjectTable objects, MarketPriceModule? market)
    {
        this.preferences = preferences;
        this.framework = framework;
        this.gui = gui;
        this.client = client;
        this.flags = flags;
        this.player = player;
        this.log = log;
        this.data = data;
        this.objects = objects;
        this.market = market;
        inventory = new(data);
        if (preferences.Current.AutoVendorSale) Status = "等待下次打开 NPC 金币商店。";
        framework.Update += Update;
        log.Information("[自动出售] 已就绪，开启 {Enabled}，比价模块 {Market}。", preferences.Current.AutoVendorSale, market != null);
    }

    internal string Name(uint id) => data.GetExcelSheet<Item>().GetRowOrDefault(id)?.Name.ToString() ?? $"物品 {id}";
    internal void SetRules(int npc, int npcComparison, int market, int marketComparison)
    {
        var changed = Rule.From(preferences.Current) != new Rule((uint)npc, npcComparison, market, marketComparison);
        if (changed) preferences.Update(c =>
        {
            c.VendorSaleLimit = npc;
            c.VendorMarketProtection = market;
            c.VendorNpcComparison = npcComparison;
            c.VendorMarketComparison = marketComparison;
            c.AutoVendorSale = false;
        });
        Finish(changed ? "新规则已保存，请核对后再开启自动出售。" : "正在核对背包。");
        ClearPreview();
        previewRequested = Rule.From(preferences.Current).Valid;
    }

    internal void SetEnabled(bool enabled)
    {
        preferences.Update(c => c.AutoVendorSale = enabled && Rule.From(c).Valid);
        Finish(preferences.Current.AutoVendorSale ? "等待下次打开 NPC 金币商店。" : "自动出售已关闭。");
    }

    internal void SetKeep(uint id, bool keep)
    {
        preferences.Update(c =>
        {
            if (keep) c.VendorSaleKeep.Add(id);
            else c.VendorSaleKeep.Remove(id);
        });
        Finish("保留清单已更新，下次打开商店时生效。");
    }

    internal void CancelPending() => Finish("本次出售已停止，等待下次打开商店。");

    private void Finish(string message)
    {
        if (visit != default) log.Information("[自动出售] 已核实成交 {Count} 组。{Status}", index - skipped, message);
        else if (armed && closedAt == 0) log.Information("[自动出售] 未开始出售。{Status}", message);
        Status = message;
        if (visit != default) market?.CancelSaleQuote();
        armed = sent = quantitySet = quantitySent = confirmSent = false;
        checkingPrice = false;
        observed = 0;
        closedAt = 0;
        visit = default;
        plan = [];
        index = skipped = 0;
    }

    public void Dispose()
    {
        disposed = true;
        framework.Update -= Update;
        ClearPreview();
        Finish("插件卸载。");
    }

    private AtkUnitBase* Find(string name)
    {
        var a = gui.GetAddonByName(name);
        return !a.IsNull && a.IsVisible && a.Name == name ? (AtkUnitBase*)a.Address : null;
    }

    private static bool Ready(AtkUnitBase* unit) => unit != null && unit->IsReady && unit->UiFlagsHideCount == 0 &&
        unit->Alpha != 0 && unit->RootNode != null && unit->RootNode->IsVisible();

    private void Update(IFramework _)
    {
        var now = Environment.TickCount64;
        if (disposed || now < next) return;
        next = now + 150;
        var config = preferences.Current;
        if (!previewRequested && !config.AutoVendorSale && Preview.Length == 0 && !armed && visit == default) return;
        try
        {
            if (!client.IsLoggedIn || !player.IsLoaded || player.ContentId == 0 || client.TerritoryType == 0 ||
                flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51] || flags[ConditionFlag.LoggingOut])
            {
                ClearPreview();
                Finish("等待角色和背包就绪。");
                return;
            }
            var rules = Rule.From(config);
            if (visit == default) UpdatePreview(rules, now);
            if (!config.AutoVendorSale || !rules.Valid || config.VendorSaleKeep == null)
            {
                if (armed || visit != default) Finish("自动出售已关闭。");
                return;
            }
            var shop = Find("Shop");
            if (shop == null)
            {
                inspectExistingShop = false;
                if (visit != default) Finish(sent ? "商店已关闭，最后一笔未核实，不会重发。" : "商店已关闭。");
                if (closedAt == 0) closedAt = now;
                armed = now - closedAt >= 500;
                return;
            }
            closedAt = 0;
            if (!armed)
            {
                if (inspectExistingShop && Ready(shop))
                {
                    inspectExistingShop = false;
                    var proxy = ShopEventHandler.AgentProxy.Instance();
                    if (proxy != null && proxy->Handler != null)
                        LogShopState("加载时商店已打开，仅观察", shop, proxy->Handler, proxy->AddonId);
                }
                return;
            }
            if (client.IsPvP || gui.GameUiHidden || flags[ConditionFlag.InCombat] || flags[ConditionFlag.TradeOpen] ||
                flags[ConditionFlag.OccupiedSummoningBell] || flags[ConditionFlag.WatchingCutscene] ||
                flags[ConditionFlag.WatchingCutscene78] || flags[ConditionFlag.BoundByDuty] ||
                Find("Trade") != null || Find("RetainerSell") != null || Find("Request") != null ||
                Find("SelectOk") != null || Find("ContentsFinderConfirm") != null || Find("ContextMenu") != null ||
                Find("ContextIconMenu") != null || Find("ShopExchangeCurrency") != null)
            { Finish("已让出其他窗口或交易。"); return; }
            if (!Ready(shop))
            {
                if (visit != default) Finish("商店界面已变化。");
                return;
            }
            Tick(now, rules, shop, config);
        }
        catch (Exception e)
        {
            Finish("核对失败，已停止本次出售。");
            log.Warning("[自动出售] {Reason}", DiagnosticPrivacy.Error(e));
        }
    }

    private void Tick(long now, Rule rules, AtkUnitBase* shop, Configuration config)
    {
        var manager = InventoryManager.Instance();
        var proxy = ShopEventHandler.AgentProxy.Instance();
        var h = proxy == null ? null : proxy->Handler;
        var stage = AtkStage.Instance();
        if (manager == null || stage == null || stage->DragDropManager.IsDragging ||
            !stage->CanDispatchEvents || InventoryManager.MemberFunctionPointers.GetGil == null)
        { Finish("背包或商店输入尚未就绪。"); return; }
        if (!VendorSaleInventory.TradeIdle(manager->TradeLocalState, manager->TradeRemoteState, manager->TradeIsSyncPending))
        {
            Finish($"玩家交易状态未空闲（{(int)manager->TradeLocalState}/{(int)manager->TradeRemoteState}，同步中 {manager->TradeIsSyncPending}）。");
            return;
        }
        if (h == null || proxy->AddonId != 0 && proxy->AddonId != shop->Id)
        { Finish("商店窗口与商人代理不匹配，已停止。"); return; }
        if (h->Info.EventId.ContentId != EventHandlerContent.Shop ||
            data.GetExcelSheet<GilShop>().GetRowOrDefault(h->Info.EventId.Id) == null)
        { Finish("商店事件不属于普通金币商店，已停止。"); return; }
        if (h->IsTradingWithRetainer)
        { Finish("商店处于雇员交易状态，已停止。"); return; }
        var npc = h->SceneGameObject != null ? h->SceneGameObject : h->EventGameObject;
        if (npc == null || !objects.Any(x => x.Address == (nint)npc && x.ObjectKind == ObjectKind.EventNpc))
        { Finish("未核实当前商人，已停止。"); return; }
        var actual = new Visit(player.ContentId, client.TerritoryType, shop->Id, (nint)shop,
            (nint)h, h->Info.EventId.Id, (nint)npc, rules);
        var number = Find("InputNumeric");
        var yes = Find("SelectYesno");
        var dialog = number != null || yes != null;
        var busy = h->StartingSell || h->WaitingForSellConfirm || h->WaitingForTransactionToFinish ||
            shop->NumBlockingAddons != 0;
        var refreshing = h->UpdatingBuybackItems || h->StartingBuy;
        if (visit == default)
        {
            if (dialog || busy || h->StartingBuy || h->BuybackTabActive)
            { Finish("商店已有其他操作或停留在回购页，未开始出售。"); return; }
            ClearPreview();
            visit = actual;
            due = now + 1000;
            deadline = now + 12000;
            Status = "正在核对 NPC 金币商店和背包。";
            return;
        }
        if (visit != actual) { Finish("商人、角色、区域或价格条件已变化。"); return; }
        var state = (h->StartingBuy ? 1 : 0) | (h->BuybackTabActive ? 2 : 0) | (h->UpdatingBuybackItems ? 4 : 0);
        if ((state & ~observed) != 0)
        {
            observed |= state;
            LogShopState($"第 {index + 1} 组，已提交 {sent}", shop, h, proxy->AddonId);
        }
        if (sent)
        {
            // A receipt is read-only. It can arrive during the shop's buyback refresh,
            // well before the shop is ready to accept another action.
            Settle(now, manager, h, shop, number, yes, refreshing);
            return;
        }
        // Let the previous confirmation close during the existing post-receipt delay.
        if (index > skipped && now < due) return;
        if (dialog || (index == skipped && (busy || h->StartingBuy || h->BuybackTabActive)))
        { Finish("商店已有其他操作，已停止自动出售。"); return; }
        if (now > deadline)
        {
            if (checkingPrice && !busy && !refreshing)
            {
                market?.CancelSaleQuote();
                log.Information("[自动出售] 第 {Index} 组查价超时，保留该组，继续后续物品。", index + 1);
                Advance(now, true);
            }
            else Finish($"商店未就绪，已停止。购买标记 {h->StartingBuy}，回购页标记 {h->BuybackTabActive}，回购刷新 {h->UpdatingBuybackItems}。");
            return;
        }
        if (now < due || busy || !CanDispatch(shop)) return;
        // The client can leave the buyback tab selected after selling. A confirmed
        // sale in this exact visit permits further inventory sales on that tab.
        // No shop list entry is ever selected and the batch never starts there.
        if (!SalePageReady(index > skipped, h->BuybackTabActive, TabSelected(shop, 4), TabSelected(shop, 5),
            h->StartingBuy, h->UpdatingBuybackItems)) return;
        if (plan.Length == 0)
        {
            if (!inventory.TryList(rules.ScanLimit, out var rows)) return;
            plan = rows.Where(x => rules.MatchesNpc(x.Price) && !config.VendorSaleKeep.Contains(x.ItemId)).ToArray();
            log.Information("[自动出售] 金币商店 {Shop}，背包初筛 {Rows} 组，排除保留清单及不符价格后 {Candidates} 组待核价。",
                actual.Store, rows.Length, plan.Length);
            if (plan.Length == 0) { Finish("背包中没有符合条件的待售物品。"); return; }
        }
        var slot = plan[index];
        if (config.VendorSaleKeep.Contains(slot.ItemId) || !rules.MatchesNpc(slot.Price))
        { Finish("保留清单或出售条件已变化。"); return; }
        var quote = Evaluate(slot, rules, now);
        checkingPrice = quote == null;
        if (quote == null)
        {
            Status = $"正在比价 {index + 1}/{plan.Length}，{slot.Name}。";
            return;
        }
        if (!quote.Value.Allowed) { Advance(now, true); return; }
        if (!inventory.Matches(slot, rules.ScanLimit) || !CanDispatch(shop) ||
            !preferences.Current.AutoVendorSale || Rule.From(preferences.Current) != rules ||
            preferences.Current.VendorSaleKeep?.Contains(slot.ItemId) != false)
        { Finish("物品、背包或商店的输入状态已变化。"); return; }
        beforeGil = manager->GetGil();
        beforeCount = Count(manager, slot.ItemId);
        if (beforeCount < slot.Quantity || !Fits(beforeGil, slot.Price, slot.Quantity))
        { Finish("无法核实物品数量或金币将达到上限。"); return; }
        sent = true;
        due = now + 250;
        deadline = now + 10000;
        Status = $"等待核实第 {index + 1}/{plan.Length} 组，{slot.Name} × {slot.Quantity}。";
        if (!Submit(h, slot)) Finish("未找到属于当前商店的出售操作。没有提交该组。");
    }

    private void Settle(long now, InventoryManager* manager, ShopEventHandler* h, AtkUnitBase* shop,
        AtkUnitBase* number, AtkUnitBase* yes, bool refreshing)
    {
        var slot = plan[index];
        var current = manager->GetInventorySlot(slot.Bag, slot.Slot);
        var cleared = current != null && current->ItemId == 0;
        if (cleared && Receipt(beforeCount, Count(manager, slot.ItemId), beforeGil, manager->GetGil(), slot.Quantity, slot.Price))
        {
            log.Information("[自动出售] 核实成交 {Id} × {Quantity}，单价 {Price}，进度 {Index}/{Total}。",
                slot.ItemId, slot.Quantity, slot.Price, index + 1, plan.Length);
            Advance(now, false);
            return;
        }
        if (now > deadline)
        {
            Finish($"未核实成交，已停止，不会重复提交。原槽清空 {cleared}，数量减少 {beforeCount - Count(manager, slot.ItemId)}，金币变化 {(long)manager->GetGil() - beforeGil}。");
            return;
        }
        if (now < due || refreshing || cleared || number == null && yes == null) return;
        if (!Respond(h, shop, slot, number, yes)) Finish("请自行核对当前提示。已停止本次自动出售。");
    }

    internal static bool SalePageReady(bool soldHere, bool buyback, bool? goodsSelected, bool? buybackSelected,
        bool buying, bool refreshing) =>
        !buying && !refreshing && (buyback
            ? soldHere && goodsSelected == false && buybackSelected == true
            : goodsSelected != false && buybackSelected != true);

    private void Advance(long now, bool protectedByPrice)
    {
        sent = quantitySet = quantitySent = confirmSent = checkingPrice = false;
        if (protectedByPrice) skipped++;
        if (++index == plan.Length)
        {
            Finish($"已核实卖出 {index - skipped} 组，市场保护或无报价保留 {skipped} 组。");
            return;
        }
        due = now + (protectedByPrice ? 0 : 500);
        deadline = now + 11000;
    }

    internal static bool Fits(uint gil, uint price, int quantity) =>
        price > 0 && quantity > 0 && (ulong)gil + (ulong)price * (uint)quantity <= 999999999;

    internal static bool Receipt(int oldCount, int count, uint oldGil, uint gil, int quantity, uint price) =>
        count >= 0 && oldCount >= quantity && oldCount - count == quantity && Fits(oldGil, price, quantity) &&
        oldGil + (ulong)price * (uint)quantity == gil;

    private static int Count(InventoryManager* manager, uint id)
    {
        int total = 0;
        for (var bag = InventoryType.Inventory1; bag <= InventoryType.Inventory4; ++bag)
        {
            var items = manager->GetInventoryContainer(bag);
            if (items == null || !items->IsLoaded || items->Items == null || items->Size is < 1 or > 256) return -1;
            for (int i = 0; i < items->Size; ++i)
            {
                ref var slot = ref items->Items[i];
                if (!slot.IsSymbolic && slot.ItemId == id && slot.Flags == InventoryItem.ItemFlags.None)
                    total = checked(total + slot.Quantity);
            }
        }
        return total;
    }
}
