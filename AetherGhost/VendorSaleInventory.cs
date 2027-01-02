using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using CabinetRow = Lumina.Excel.Sheets.Cabinet;
using ItemRow = Lumina.Excel.Sheets.Item;
using QuestRow = Lumina.Excel.Sheets.Quest;

namespace LocalToolkit;

// The client exposes a slot address, not an immutable item serial. Never
// dereference a saved address. Compare the live slot and all its details.
internal readonly record struct SaleSlot(InventoryType Bag, int Slot, uint ItemId, int Quantity,
    uint Price, string Name, ulong Instance)
{
    internal ulong Crafter { get; init; }
    internal ushort Condition { get; init; }
}

internal sealed unsafe class VendorSaleInventory(IDataManager data)
{
    private static readonly InventoryType[] Bags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];
    private HashSet<uint>? cabinet;

    internal static bool Eligible(uint ceiling, uint price, byte rarity, int quantity, uint maxStack, bool protectedItem) =>
        !protectedItem && rarity == 1 && price > 0 && price <= ceiling && quantity > 0 && quantity <= maxStack;

    internal static bool SafeSlot(InventoryType bag, int slot, bool symbolic, byte flags, ushort spiritbond,
        bool modified, bool locked) =>
        Bags.Contains(bag) && slot is >= 0 and < 35 && !symbolic && flags == 0 && spiritbond == 0 &&
        !modified && !locked;

    // The CN client can leave both player-trade fields at zero in a working NPC shop.
    // NotTrading is 1 in the SDK. Never treat an active or syncing trade as idle.
    internal static bool TradeIdle(TradeState local, TradeState remote, bool syncing) =>
        !syncing && local == remote && local is 0 or TradeState.NotTrading;

    internal bool TryList(uint ceiling, out SaleSlot[] slots) => Read(ceiling, null, false, out slots);

    internal bool Matches(SaleSlot expected, uint ceiling, bool confirming = false) =>
        expected.Instance != 0 && expected.ItemId != 0 && Bags.Contains(expected.Bag) &&
        expected.Slot is >= 0 and < 35 && Read(ceiling, expected, confirming, out var slots) &&
        slots.Length == 1 && slots[0] == expected;

    private bool Read(uint ceiling, SaleSlot? expected, bool confirming, out SaleSlot[] slots)
    {
        slots = [];
        if (ceiling == 0 || InventoryManager.MemberFunctionPointers.GetInventoryContainer == null) return false;
        try
        {
            var inventory = InventoryManager.Instance();
            var sets = RaptureGearsetModule.Instance();
            var quests = QuestManager.Instance();
            var context = AgentInventoryContext.Instance();
            if (inventory == null || sets == null || quests == null || context == null ||
                !TradeIdle(inventory->TradeLocalState, inventory->TradeRemoteState, inventory->TradeIsSyncPending)) return false;
            cabinet ??= StorageInventory.CabinetItemIds(data.GetExcelSheet<CabinetRow>());
            if (cabinet.Count == 0) return false;
            var keep = StorageInventory.GetRegisteredGear(sets);
            if (!ProtectDeliveries(quests, keep)) return false;
            HashSet<(InventoryType, int)> locked = [];
            if (!ReadLocks(inventory, context, locked, keep)) return false;
            if (confirming && expected is { } target && Selling(target))
                locked.Remove((target.Bag, target.Slot));

            // An operation in flight is independent of the shop's own lock.
            foreach (ref readonly var op in inventory->PendingOperations)
            {
                if (op.IsEmpty) continue;
                locked.Add((op.SourceInventoryType, op.SourceInventorySlot));
                locked.Add((op.DestinationInventoryType, op.DestinationInventorySlot));
            }

            var items = data.GetExcelSheet<ItemRow>();
            List<SaleSlot> result = [];
            foreach (var bag in Bags)
            {
                if (expected is { } requested && requested.Bag != bag) continue;
                var container = inventory->GetInventoryContainer(bag);
                if (container == null || !container->IsLoaded || container->Type != bag || container->Items == null ||
                    container->Size is < 1 or > 35) return false;
                for (var index = 0; index < container->Size; index++)
                {
                    if (expected is { } one && one.Slot != index) continue;
                    var item = container->Items + index;
                    if (item->IsSymbolic || item->ItemId is 0 or >= StorageInventory.ItemVariantRange ||
                        item->Quantity <= 0) continue;
                    if (item->Container != bag || item->Slot != index) return false;
                    var id = item->ItemId;
                    if (!SafeSlot(bag, index, item->IsSymbolic, (byte)item->Flags, item->SpiritbondOrCollectability,
                        item->EventId.Id != 0 || item->GlamourId != 0 || StorageInventory.HasDyeOrMateria(item),
                        locked.Contains((bag, index))) || cabinet.Contains(id) || keep.Contains(id)) continue;
                    if (!items.TryGetRow(id, out var row)) return false;
                    // IsCollectable can also describe an ordinary NQ material.
                    // Actual collectability is checked on the live item above.
                    if (!Eligible(ceiling, row.PriceLow, row.Rarity, item->Quantity, row.StackSize,
                        row.IsUnique || row.IsUntradable || row.IsIndisposable || row.AlwaysCollectable)) continue;
                    var name = row.Name.ToString();
                    if (string.IsNullOrWhiteSpace(name)) return false;
                    result.Add(new(bag, index, id, item->Quantity, row.PriceLow, name, (ulong)item)
                        { Crafter = item->CrafterContentId, Condition = item->Condition });
                }
            }
            slots = result.ToArray();
            return true;
        }
        catch (Exception)
        {
            // Never submit a partial list if the current sheets or native
            // containers could not be read in full.
            return false;
        }
    }

    private bool ProtectDeliveries(QuestManager* journal, HashSet<uint> keep)
    {
        var rows = data.GetExcelSheet<QuestRow>();
        foreach (ref readonly var work in journal->NormalQuests)
        {
            if (work.QuestId == 0 || work.Sequence == 0) continue;
            if (!rows.TryGetRow(0x10000u | work.QuestId, out var row)) return false;
            foreach (var p in row.QuestParams)
                if (p.ScriptArg is > 0 and < StorageInventory.ItemVariantRange &&
                    p.ScriptInstruction.ToString().Contains("ITEM", StringComparison.Ordinal))
                    keep.Add(p.ScriptArg);
        }
        return true;
    }

    private static bool ReadLocks(InventoryManager* inventory, AgentInventoryContext* context,
        HashSet<(InventoryType, int)> locked, HashSet<uint> keep)
    {
        if (context->BlockingAddonId != 0)
            locked.Add((context->BlockedInventoryId, context->BlockedInventorySlotId));
        var blocked = inventory->GetInventoryContainer(InventoryType.BlockedItems);
        if (blocked == null || blocked->Size is < 0 or > ushort.MaxValue ||
            blocked->Size > 0 && blocked->Items == null) return false;
        for (var i = 0; i < blocked->Size; ++i)
        {
            var entry = blocked->Items + i;
            if (entry->IsSymbolic)
                locked.Add(((InventoryType)entry->LinkedInventoryType, entry->LinkedItemSlot));
            else if (entry->ItemId != 0 && entry->Quantity > 0)
                keep.Add(entry->ItemId % StorageInventory.ItemVariantRange);
        }
        return true;
    }

    private static bool Selling(SaleSlot target)
    {
        var proxy = ShopEventHandler.AgentProxy.Instance();
        if (proxy == null || proxy->Handler == null) return false;
        var handler = proxy->Handler;
        return !handler->IsTradingWithRetainer && (handler->WaitingForSellConfirm || handler->StartingSell) &&
            handler->SellInventoryType == target.Bag && handler->SellInventorySlot == target.Slot;
    }
}
