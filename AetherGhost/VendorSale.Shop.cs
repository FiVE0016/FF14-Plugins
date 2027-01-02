using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;

namespace LocalToolkit;

internal sealed unsafe partial class VendorSale
{
    private void LogShopState(string context, AtkUnitBase* shop, ShopEventHandler* h, uint proxyId)
    {
        log.Information("[自动出售] {Context}，商店 {Event}，代理一致 {Linked}，雇员 {Retainer}，购买标记 {Buy}，回购页标记 {Tab}，回购刷新 {Refresh}，交易等待 {Wait}，模式 {Mode}，交易类型 {Type}，页面选中 {List}/{Buyback}。",
            context, h->Info.EventId.Id, proxyId == 0 || proxyId == shop->Id, h->IsTradingWithRetainer,
            h->StartingBuy, h->BuybackTabActive, h->UpdatingBuybackItems, h->WaitingForTransactionToFinish,
            h->CurrentMode, h->TransactionType, TabSelected(shop, 4)?.ToString() ?? "未知", TabSelected(shop, 5)?.ToString() ?? "未知");
    }

    // Read the two tabs independently of the event handler while the shop refreshes.
    private static bool? TabSelected(AtkUnitBase* shop, uint id)
    {
        if (AtkUnitBase.MemberFunctionPointers.GetComponentByNodeId == null ||
            AtkComponentBase.MemberFunctionPointers.GetComponentType == null) return null;
        var component = shop->GetComponentByNodeId(id);
        if (component == null || component->OwnerNode == null || component->OwnerNode->NodeId != id ||
            component->GetComponentType() != ComponentType.RadioButton) return null;
        return ((AtkComponentRadioButton*)component)->IsChecked;
    }

    private static bool CanDispatch(AtkUnitBase* unit)
    {
        var stage = AtkStage.Instance();
        return stage != null && stage->CanDispatchEvents && !stage->DragDropManager.IsDragging && Ready(unit) &&
            unit->NumBlockingAddons == 0 && unit->VirtualTable != null && unit->VirtualTable->ShouldIgnoreInputs != null &&
            !unit->ShouldIgnoreInputs() && AtkStage.FilterStruct.MemberFunctionPointers.CanAddonReceiveInput != null &&
            stage->Filter.CanAddonReceiveInput(unit);
    }

    private static bool Submit(ShopEventHandler* shop, SaleSlot slot)
    {
        // The active merchant registers its own inventory callback. Only the
        // exact "Sell" entry for this handler is eligible. Never use a menu
        // index, the retainer callback, or a discard operation.
        var context = AgentInventoryContext.Instance();
        if (context == null || context->BlockingAddonId != 0) return false;
        var entry = context->ContextCallbackInfos;
        if (entry != null && entry->Handler == &shop->InventoryContextEvent && entry->LabelId == 93)
        {
            if (entry->Handler->VirtualTable == null || entry->Handler->VirtualTable->HandleCallback == null) return false;
            entry->Handler->HandleCallback((uint)slot.Slot, slot.Bag, 0, entry->CallbackParam);
            return true;
        }
        // Some hosts expose the shop's whole-stack entry directly, without
        // registering a Sell context action. Only use the host SDK's resolved
        // binding and exact ABI. Never invoke a second route after submission.
        var agent = AgentShop.Instance();
        var proxy = ShopEventHandler.AgentProxy.Instance();
        if (agent == null || proxy == null || proxy->Handler != shop || proxy->AddonId == 0 ||
            agent->AddonId != proxy->AddonId || agent->EventReceiver != &proxy->AtkEventInterface) return false;
        var action = StackAction();
        if (action == null) return false;
        action(shop, slot.Slot, slot.Bag);
        return true;
    }

    private static delegate* unmanaged<ShopEventHandler*, int, InventoryType, void> StackAction()
    {
        var sdk = typeof(ShopEventHandler);
        var context = AssemblyLoadContext.GetLoadContext(sdk.Assembly);
        var extension = context?.Assemblies.FirstOrDefault(a => a.GetName().Name == "FFXIVClientStructs.Expansion")?
            .GetType("FFXIVClientStructs.Expansion.FFXIV.Client.Game.Event.ShopEventHandler");
        if (extension == null || extension.StructLayoutAttribute?.Size != sizeof(ShopEventHandler) ||
            extension.GetField("ShopEventHandlerBase") is not { } field || field.FieldType != sdk ||
            field.GetCustomAttribute<FieldOffsetAttribute>()?.Value != 0 ||
            extension.GetMethod("SellStack", [typeof(int), typeof(InventoryType)]) is not { IsStatic: false } method ||
            method.ReturnType != typeof(void)) return null;
        var binding = extension.GetNestedType("Addresses")?.GetField("SellStack", BindingFlags.Static | BindingFlags.Public);
        if (binding?.FieldType.FullName != "InteropGenerator.Runtime.Address" || binding.GetValue(null) is not { } address ||
            binding.FieldType.GetField("Value")?.GetValue(address) is not nint resolved || resolved == 0) return null;
        return (delegate* unmanaged<ShopEventHandler*, int, InventoryType, void>)resolved;
    }

    private static bool ShopDialog(AtkUnitBase* shop, AtkUnitBase* box)
    {
        var agent = AgentShop.Instance();
        var proxy = ShopEventHandler.AgentProxy.Instance();
        var ui = RaptureAtkModule.Instance();
        if (agent == null || proxy == null || ui == null || box->Id == 0 ||
            agent->AddonId != shop->Id && proxy->AddonId != shop->Id ||
            box->BlockedParentId != 0 && box->BlockedParentId != shop->Id) return false;
        if (agent->DialogAddonId != 0)
            return agent->DialogAddonId == box->Id && agent->AddonId == shop->Id;
        return ui->AddonCallbackMapping.TryGetValuePointer((uint)box->Id, out var callback) &&
            callback != null && (callback->EventInterface == &proxy->AtkEventInterface ||
                agent->AddonId == shop->Id && callback->EventInterface == &agent->AgentInterface.AtkEventInterface);
    }

    private static string Prompt(AtkTextNode* text) => text == null ? "" :
        new ReadOnlySeStringSpan(text->NodeText.AsSpan()).ToString().Trim();

    internal static bool SalePrompt(string text, string name, int quantity, uint unitPrice)
    {
        if (!Fits(0, unitPrice, quantity) || string.IsNullOrWhiteSpace(name)) return false;
        var total = (ulong)unitPrice * (uint)quantity;
        var formatted = total.ToString("N0", CultureInfo.InvariantCulture);
        return text == $"确定要以{total}\uE049的价格出售{name}×{quantity}吗？" ||
            text == $"确定要以{formatted}\uE049的价格出售{name}×{quantity}吗？";
    }

    private bool Respond(ShopEventHandler* h, AtkUnitBase* shop, SaleSlot slot,
        AtkUnitBase* number, AtkUnitBase* yes)
    {
        if (number != null && yes != null) return false;
        var box = number == null ? yes : number;
        if (!Ready(box)) return true;
        if (number != null && quantitySent || yes != null && confirmSent) return true;
        if (!ShopDialog(shop, box) || !CanDispatch(box) ||
            h->SellInventoryType != slot.Bag || h->SellInventorySlot != slot.Slot ||
            h->TransactionItemId != slot.ItemId || h->SellPrice != slot.Price || h->SellIsUnique ||
            h->SellIsUntradeable || h->SellIsWithMateria || h->SellIsFullySpiritbound || h->SellIsCollectible ||
            !inventory.Matches(slot, visit.Rules.ScanLimit, confirming: true) ||
            InventoryManager.Instance()->GetGil() != beforeGil ||
            !preferences.Current.AutoVendorSale || Rule.From(preferences.Current) != visit.Rules ||
            preferences.Current.VendorSaleKeep?.Contains(slot.ItemId) != false) return false;
        var quote = Evaluate(slot, visit.Rules, Environment.TickCount64);
        if (quote == null) return true;
        if (!quote.Value.Allowed) return false;
        if (number != null)
        {
            var input = (AddonInputNumeric*)number;
            var values = input->TypedAtkValues;
            if (confirmSent || !h->StartingSell || input->NumericInput == null || input->AtkValuesCount < 7 ||
                values == null || values->MaxValue.Type != AtkValueType.UInt || values->MinValue.Type != AtkValueType.UInt ||
                values->MaxValue.UInt != slot.Quantity || values->MinValue.UInt != 1 ||
                Prompt(input->PromptText) != data.GetExcelSheet<Addon>().GetRow(354).Text.ToString()) return false;
            if (input->NumericInput->Value != slot.Quantity)
            {
                if (quantitySet || AtkComponentNumericInput.MemberFunctionPointers.SetValue == null) return false;
                quantitySet = true;
                input->NumericInput->SetValue(slot.Quantity);
                return true;
            }
            quantitySent = true;
            return AutoRepair.Press(number, input->OkButton);
        }
        var prompt = (AddonSelectYesno*)yes;
        if (!h->WaitingForSellConfirm || h->TransactionItemCount != slot.Quantity ||
            !SalePrompt(Prompt(prompt->PromptText), slot.Name, slot.Quantity, slot.Price)) return false;
        confirmSent = true;
        return AutoRepair.Press(yes, prompt->YesButton);
    }
}
