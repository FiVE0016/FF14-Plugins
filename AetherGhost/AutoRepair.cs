using System.Globalization;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using Filter = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentRepair.ItemFilter;

namespace LocalToolkit;

// Only a newly opened mender menu or a live NPC repair agent can start a visit.
// Never invoke the all-tabs operation: it also repairs the ordinary inventory.
internal sealed unsafe class AutoRepair : IDisposable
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
    private enum Phase { Settle, Switching, Prompt, Receipt, Done }
    private Phase phase;
    private long next, stable, deadline, menuAt;
    private uint area;
    private ulong owner, menuNpc;
    private ushort repairId, menuId;
    private int page, menuHash, amount;
    private uint service;
    private bool switched;
    private string label = "", button = "", template = "";
    private bool menuSent, armed, disposed;
    private string status = "与修理工交互后，自动修理身上和兵装库中的装备。";
    private readonly record struct Gear(int Count, int Ceiling, int Hash);
    private Gear before;
    private static readonly InventoryType[][] Pages =
    [
        [InventoryType.EquippedItems],
        [InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand],
        [InventoryType.ArmoryHead, InventoryType.ArmoryBody, InventoryType.ArmoryHands],
        [InventoryType.ArmoryLegs, InventoryType.ArmoryFeets],
        [InventoryType.ArmoryNeck, InventoryType.ArmoryEar],
        [InventoryType.ArmoryWrist, InventoryType.ArmoryRings],
    ];

    internal AutoRepair(ToolboxPreferences preferences, IFramework framework, IGameGui gui,
        IClientState client, ICondition flags, IPlayerState player, IPluginLog log, IDataManager data, IObjectTable objects)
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
        framework.Update += Update;
        log.Information("[自动修理] NPC 修理已就绪，开启 {Enabled}。", Enabled);
    }

    internal bool Enabled => preferences.Current.AutoRepairAtNpc;
    internal string Status => Enabled ? status : "自动修理已关闭。";
    internal void SetEnabled(bool enabled)
    {
        preferences.Update(c => c.AutoRepairAtNpc = enabled);
        Reset(false);
        status = "等待下次打开修理窗口。";
    }

    public void Dispose()
    {
        disposed = true;
        framework.Update -= Update;
    }

    private void Reset(bool allow)
    {
        armed = allow;
        repairId = menuId = 0;
        owner = menuNpc = 0;
        menuSent = false;
        phase = Phase.Settle;
    }

    internal void CancelPending()
    {
        Reset(false);
        status = "已停止本次修理，等待下次打开修理窗口。";
    }

    private void RecheckCategory(long now, string message)
    {
        phase = Phase.Settle;
        before = default;
        amount = 0;
        stable = now + 1500;
        status = message;
    }

    private void Finish(string message)
    {
        phase = Phase.Done;
        status = message;
        log.Information("[自动修理] {Result}", message);
    }

    private AtkUnitBase* Find(string name)
    {
        var a = gui.GetAddonByName(name);
        return !a.IsNull && a.IsVisible && a.Name == name ? (AtkUnitBase*)a.Address : null;
    }

    private static bool Ready(AtkUnitBase* unit) =>
        unit != null && unit->IsReady && unit->UiFlagsHideCount == 0 && unit->Alpha != 0 &&
        unit->RootNode != null && unit->RootNode->IsVisible();

    private void Update(IFramework _)
    {
        var now = Environment.TickCount64;
        if (disposed || !Enabled || now < next) return;
        next = now + 125;
        try
        {
            if (!client.IsLoggedIn || !player.IsLoaded || player.ContentId == 0 || client.TerritoryType == 0 ||
                client.IsPvP || flags[ConditionFlag.InCombat] || flags[ConditionFlag.BetweenAreas] ||
                flags[ConditionFlag.BetweenAreas51] || flags[ConditionFlag.LoggingOut] ||
                flags[ConditionFlag.Unconscious] || flags[ConditionFlag.WatchingCutscene] ||
                flags[ConditionFlag.WatchingCutscene78] || flags[ConditionFlag.OccupiedInCutSceneEvent])
            { Reset(false); return; }
            var gear = Find("Repair");
            var icon = Find("SelectIconString");
            var text = Find("SelectString");
            if (gear == null && icon == null && text == null) { Reset(true); return; }
            if (!armed || phase == Phase.Done) return;
            if (owner == 0) { owner = player.ContentId; area = client.TerritoryType; }
            if (owner != player.ContentId || area != client.TerritoryType || gui.GameUiHidden ||
                Find("Shop") != null || Find("Trade") != null || Find("RepairAuto") != null ||
                Find("Request") != null || Find("SelectOk") != null || Find("JournalAccept") != null ||
                Find("JournalResult") != null || Find("ContentsFinderConfirm") != null)
            { Reset(false); return; }
            var yes = Find("SelectYesno");
            if (gear == null)
            {
                if (repairId != 0 || yes != null || menuSent || icon != null && text != null) return;
                Menu(icon != null ? icon : text, icon != null, now);
                return;
            }
            if (!Ready(gear)) return;
            if (yes != null && phase is not (Phase.Prompt or Phase.Receipt))
            { status = "等待当前确认窗口关闭，随后重新核对修理分类。"; return; }
            if (icon != null || text != null) return;
            Visit((AddonRepair*)gear, yes, now);
        }
        catch (Exception ex)
        {
            Reset(false);
            status = "修理信息暂时不可用，已停止本次操作。";
            log.Warning("[自动修理] 当前窗口已让行。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    private bool Service()
    {
        if (service != 0) return true;
        var addon = data.GetExcelSheet<Addon>();
        label = addon.GetRow(850).Text.ToString();
        button = addon.GetRow(855).Text.ToString();
        template = addon.GetRow(861).Text.ToString();
        var entry = data.GetExcelSheet<CustomTalk>().SingleOrDefault(x =>
            x.Name.ToString().StartsWith("CmnDefNpcRepair_", StringComparison.Ordinal) &&
            x.MainOption.ToString() == label);
        if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(button) || !template.EndsWith('\uE049'))
            return false;
        service = entry.RowId;
        return service != 0;
    }

    internal static int MenuChoice(string[] names, string expected)
    {
        if (string.IsNullOrWhiteSpace(expected)) return -1;
        var index = Array.IndexOf(names, expected);
        return index >= 0 && index == Array.LastIndexOf(names, expected) ? index : -1;
    }

    private void Menu(AtkUnitBase* unit, bool icon, long now)
    {
        if (!Ready(unit) || !flags[ConditionFlag.OccupiedInEvent] && !flags[ConditionFlag.Occupied] &&
            !flags[ConditionFlag.OccupiedInQuestEvent] || Find("Talk") != null) return;
        var pop = icon ? &((AddonSelectIconString*)unit)->PopupMenu.PopupMenu :
            &((AddonSelectString*)unit)->PopupMenu.PopupMenu;
        if (pop->EntryNames == null || pop->List == null || pop->EntryCount is 0 or > 32 ||
            pop->List->GetItemCount() != pop->EntryCount) return;
        var names = new string[pop->EntryCount];
        for (var i = 0; i < names.Length; i++)
        {
            if (pop->EntryNames[i].Value == null) return;
            names[i] = MemoryHelper.ReadSeStringNullTerminated((nint)pop->EntryNames[i].Value).TextValue.Trim();
        }
        if (!Service()) return;
        var choice = MenuChoice(names, label);
        if (choice < 0 || pop->List->GetItemDisabledState(choice)) return;
        var fw = EventFramework.Instance();
        if (fw == null || objects.LocalPlayer is not { } me) return;
        var target = TargetSystem.Instance();
        var focus = target == null || target->Target == null ? 0UL : target->Target->GetGameObjectId().Id;
        ulong id = 0;
        foreach (var candidate in new[] { fw->SceneGameObjectId.Id, fw->EventState1.ObjectId.Id,
                     fw->EventState2.ObjectId.Id, focus })
        {
            if (candidate is 0 or 0xE0000000 or ulong.MaxValue ||
                objects.SearchById(candidate) is not { ObjectKind: ObjectKind.EventNpc } npc) continue;
            if (id != 0 && id != candidate || !(Vector3.DistanceSquared(me.Position, npc.Position) <= 36) ||
                data.GetExcelSheet<ENpcBase>().GetRowOrDefault(npc.BaseId) is not { } row ||
                !row.ENpcData.Any(x => x.RowId == service && x.RowType == typeof(CustomTalk))) return;
            id = candidate;
        }
        if (id == 0 || fw->EventState1.EventId.ContentId == EventHandlerContent.Quest ||
            fw->EventState2.EventId.ContentId == EventHandlerContent.Quest) return;
        var hash = HashCode.Combine(choice, string.Join('\n', names));
        if (menuId != unit->Id || menuHash != hash || menuNpc != id)
        {
            menuId = unit->Id;
            menuHash = hash;
            menuNpc = id;
            menuAt = now;
            return;
        }
        if (now - menuAt < 650 || Find(icon ? "SelectIconString" : "SelectString") != unit) return;
        menuSent = true;
        status = "已选择修理，等待 NPC 修理窗口。";
        AtkValue value = new() { Type = AtkValueType.Int, Int = choice };
        unit->FireCallback(1, &value, true);
    }

    internal static bool InPage(int index, InventoryType type) =>
        (uint)index < Pages.Length && Array.IndexOf(Pages[index], type) >= 0;

    internal static bool CanPay(int index, int count, int ceiling, int amount, uint wallet) =>
        (uint)index < Pages.Length && count is > 0 and <= 160 && amount > 0 && amount <= ceiling && amount <= wallet;

    internal static bool MatchesFee(string pattern, string prompt, int cost)
    {
        if (cost <= 0 || !pattern.EndsWith('\uE049')) return false;
        var prefix = pattern[..^1].Replace("\r", "").Replace("\n", "");
        var text = prompt.Replace("\r", "").Replace("\n", "");
        return prefix.Length > 0 && (text == prefix + cost.ToString(CultureInfo.InvariantCulture) + '\uE049' ||
            text == prefix + cost.ToString("N0", CultureInfo.InvariantCulture) + '\uE049');
    }

    internal static bool Outstanding(bool npc, bool self, bool auto, int filter, int expected, int dialogId, int windowId) =>
        npc && !self && !auto && (uint)filter < Pages.Length && filter == expected && windowId > 0 && dialogId == windowId;

    private static bool VerifiedCategory(AgentRepair* agent, int index)
    {
        if (agent->Filter != (Filter)index || agent->FilterItemCount < 1 ||
            agent->FilterItemCount > agent->InventoryItemEntries.Length) return false;
        foreach (ref readonly var item in agent->InventoryItemEntries[..agent->FilterItemCount])
            if (!InPage(index, item.InventoryType)) return false;
        return true;
    }

    private Gear? ReadGear(InventoryManager* inventory, int index)
    {
        var hash = new HashCode();
        int count = 0, ceiling = 0;
        foreach (var type in Pages[index])
        {
            var bag = inventory->GetInventoryContainer(type);
            if (bag == null || !bag->IsLoaded || bag->Size is < 1 or > 100) return null;
            for (var slot = 0; slot < bag->Size; slot++)
            {
                var item = bag->GetInventorySlot(slot);
                if (item == null) return null;
                if (item->ItemId == 0 || item->IsSymbolic || item->Condition >= 30000) continue;
                if (data.GetExcelSheet<Item>().GetRowOrDefault(item->ItemId) is not { } row) return null;
                if (row.ItemRepair.RowId == 0 || row.ClassJobRepair.RowId == 0) continue;
                if (data.GetExcelSheet<ItemRepairPrice>().GetRowOrDefault(row.LevelEquip) is not { } price) return null;
                hash.Add(type); hash.Add(slot); hash.Add(item->ItemId); hash.Add(item->Condition);
                // Never estimate the amount to pay. The full repair price is an
                // upper bound; the exact server quote can include discounts.
                ceiling += price.Unknown0;
                count++;
            }
        }
        return new(count, ceiling, hash.ToHashCode());
    }

    private static string Node(AtkTextNode* text) =>
        text == null ? "" : new ReadOnlySeStringSpan(text->NodeText.AsSpan()).ToString().Trim();

    internal static bool Press(AtkUnitBase* unit, AtkComponentButton* button)
    {
        if (button == null || !button->IsEnabled || button->OwnerNode == null ||
            !button->OwnerNode->AtkResNode.IsVisible()) return false;
        var e = button->OwnerNode->AtkResNode.AtkEventManager.Event;
        for (var i = 0; e != null && i < 16; i++, e = e->NextEvent)
        {
            if (e->Listener != (AtkEventListener*)unit ||
                e->State.EventType is not (AtkEventType.MouseClick or AtkEventType.ButtonClick)) continue;
            unit->ReceiveEvent(e->State.EventType, (int)e->Param, e, null);
            return true;
        }
        return false;
    }

    private void Visit(AddonRepair* window, AtkUnitBase* yes, long now)
    {
        var agent = AgentRepair.Instance();
        var fw = EventFramework.Instance();
        if (agent == null || agent->IsSelfRepairOpen || agent->UseSelfRepair || agent->NpcRepairCallback == null ||
            !agent->IsAgentActive() || agent->AddonId != window->Id || !Service() || fw == null ||
            EventFramework.MemberFunctionPointers.GetEventHandlerById == null ||
            agent->NpcRepairCallback->EventHandler == null ||
            (nint)fw->GetEventHandlerById(service) != (nint)agent->NpcRepairCallback->EventHandler)
        { if (repairId != 0) Finish("NPC 修理会话已结束。"); return; }
        if (repairId == 0)
        {
            repairId = window->Id;
            stable = now + 750;
            page = 0;
            status = "正在检查装备和兵装库。";
        }
        if (repairId != window->Id)
        { Finish("原修理窗口已更换。"); return; }
        if (now < stable || agent->IsAddonRefreshPending) return;
        var inventory = InventoryManager.Instance();
        if (inventory == null || InventoryManager.MemberFunctionPointers.GetGil == null) return;
        var current = (int)agent->Filter;
        if (phase == Phase.Switching)
        {
            if (current == page) { phase = Phase.Settle; stable = now + 350; return; }
            // Some builds ignore list clicks while the dropdown is collapsed.
            // Ask the same repair agent to rebuild that page once, then verify
            // all its container types again before even opening a quote.
            if (!switched && now >= deadline - 2200 && window->Dropdown != null && !window->Dropdown->IsOpen &&
                AgentRepair.MemberFunctionPointers.ChangeRepairInventory != null &&
                AtkComponentDropDownList.MemberFunctionPointers.SelectItem != null)
            {
                switched = true;
                window->Dropdown->SelectItem(page);
                if (agent->Filter != (Filter)page)
                {
                    agent->Filter = (Filter)page;
                    agent->ChangeRepairInventory(true);
                }
                return;
            }
            if (now >= deadline) RecheckCategory(now, "等待修理分类刷新后重新选择。");
            return;
        }
        if (phase == Phase.Settle)
        {
            while (page < Pages.Length)
            {
                var gear = ReadGear(inventory, page);
                if (gear == null) return;
                if (gear.Value.Count == 0) { page++; continue; }
                if (current != page)
                {
                    var drop = window->Dropdown;
                    if (drop == null || drop->List == null || drop->List->GetItemCount() <= page ||
                        drop->IsOpen || drop->OpenStateChangePending || drop->List->GetItemDisabledState(page)) return;
                    switched = false;
                    phase = Phase.Switching;
                    deadline = now + 3500;
                    status = $"正在切换修理分类 {page + 1}。";
                    drop->List->DispatchItemEvent(page, AtkEventType.ListItemClick);
                    return;
                }
                if (!VerifiedCategory(agent, page) || window->RepairAllButton == null || !window->RepairAllButton->IsEnabled ||
                    Node(window->RepairAllButton->ButtonTextNode) != button || agent->ShownRepairEntryAmount <= 0) return;
                if (before != gear.Value || amount != agent->TotalRepairCost)
                {
                    before = gear.Value;
                    amount = agent->TotalRepairCost;
                    stable = now + 300;
                    return;
                }
                if (!CanPay(page, before.Count, before.Ceiling, amount, inventory->GetGil()))
                { RecheckCategory(now, "等待修理报价或余额更新。"); return; }
                phase = Phase.Prompt;
                deadline = now + 5000;
                status = $"正在核实修理费用 {amount} 金币。";
                if (!Press((AtkUnitBase*)window, window->RepairAllButton)) RecheckCategory(now, "等待修理按钮就绪。");
                return;
            }
            Finish("身上和兵装库中的装备均已检查，无需继续修理。");
            return;
        }
        if (current != page) { Finish("修理分类已改变，停止自动确认。"); return; }
        var live = ReadGear(inventory, page);
        if (live == null) return;
        if (live.Value.Count == 0 && yes == null)
        {
            // Another helper may also have completed the repair.
            page++;
            phase = Phase.Settle;
            before = default;
            amount = 0;
            stable = now + 400;
            return;
        }
        if (now > deadline)
        {
            if (phase == Phase.Receipt) { status = "正在核对已提交的修理结果。"; return; }
            if (yes == null) { RecheckCategory(now, "未收到报价，重新核对当前装备。"); return; }
        }
        if (phase != Phase.Prompt || !Ready(yes)) return;
        var prompt = (AddonSelectYesno*)yes;
        if (!Outstanding(agent->NpcRepairCallback != null, agent->IsSelfRepairOpen || agent->UseSelfRepair,
                Find("RepairAuto") != null, current, page, agent->DialogAddonId, yes->Id) ||
            !VerifiedCategory(agent, page) ||
            amount != agent->TotalRepairCost || before != live.Value ||
            !CanPay(page, before.Count, before.Ceiling, amount, inventory->GetGil()) ||
            !MatchesFee(template, Node(prompt->PromptText), amount))
        { Finish("确认框或修理费用已改变，未付款。"); return; }
        if (prompt->YesButton == null || !prompt->YesButton->IsEnabled) return;
        phase = Phase.Receipt;
        deadline = now + 12000;
        stable = now + 350;
        status = $"等待修理结果，费用 {amount} 金币。";
        if (!Press(yes, prompt->YesButton))
        {
            phase = Phase.Prompt;
            status = "等待修理确认按钮就绪。";
        }
    }
}
