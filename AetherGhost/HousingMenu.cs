using System.Globalization;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.Text.Evaluator;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace LocalToolkit;

internal enum HousingMenuState { Waiting, Submitted, Complete, Blocked }

// Only the public ward transfer opened by the caller's crystal interaction.
// The initial menu may be reopened if it never appeared. All menu
// selections and the transfer itself are single submissions.
internal sealed unsafe class HousingMenu(IGameGui gui, IObjectTable objects, IPlayerState player,
    IClientState client, ICondition flags, IDataManager data, ISeStringEvaluator evaluator)
{
    private enum Step { Idle, Crystal, District, Ward, Verify, Prompt, Observe, Done, Failed }
    private Step step;
    private readonly CrystalOpening opening = new();
    private uint city, hubId, destination, world, place;
    private int selectedWard, previousWard;
    private ulong owner, crystal;
    private uint parentId, listId;
    private long since, next, stable;
    private (uint Id, int Row, string Text)? candidate;
    private string residential = "", choose = "", move = "", district = "", confirmation = "";
    internal string Status { get; private set; } = "";
    internal bool Submitted => step == Step.Observe;

    internal static uint HubCity(uint hub, uint territory) => (hub, territory) switch
    {
        (8, 339) => 129, (2, 340) => 132, (9, 341) => 130, (111, 641) => 628, (70, 979) => 418,
        _ => 0,
    };

    private static HousingManager* Outside()
    {
        if (HousingManager.Addresses.Instance.Value == 0 || HousingManager.MemberFunctionPointers.IsOutside == null)
            return null;
        var manager = HousingManager.Instance();
        return manager != null && manager->OutdoorTerritory != null &&
            manager->CurrentTerritory == (HousingTerritory*)manager->OutdoorTerritory &&
            manager->IsOutside() && manager->CurrentTerritory->IsLoaded() ? manager : null;
    }

    internal static int WardNumber(int index) => index is >= 0 and < 30 ? index + 1 : 0;
    internal static int CurrentWard()
    {
        var m = Outside();
        return m != null && HousingManager.MemberFunctionPointers.GetCurrentWard != null
            ? WardNumber(m->GetCurrentWard()) : 0;
    }

    internal static int CurrentDivision()
    {
        var m = Outside();
        if (m == null || HousingManager.MemberFunctionPointers.GetCurrentDivision == null) return 0;
        var division = m->GetCurrentDivision();
        return division is 1 or 2 ? division : 0;
    }

    internal void Reset()
    {
        step = Step.Idle;
        parentId = listId = city = hubId = destination = world = place = 0;
        owner = crystal = 0;
        since = next = stable = 0;
        previousWard = selectedWard = 0;
        candidate = null;
        Status = residential = choose = move = district = confirmation = "";
    }

    private HousingMenuState Block(string message)
    {
        Status = message;
#if JOURNAL
        JourneyJournal.Note("住宅菜单核验失败", step.ToString(), true);
#endif
        step = Step.Failed;
        return HousingMenuState.Blocked;
    }

    private bool Refuse(string message) { Block(message); return false; }
    private void Enter(Step state, long now, string message)
    {
        step = state;
#if JOURNAL
        JourneyJournal.Note("住宅菜单", state switch
        {
            Step.Crystal => "核对主城水晶", Step.District => "核对住宅区入口",
            Step.Ward => "核对区号列表", Step.Verify => "复核选择",
            Step.Prompt => "核实移动确认", Step.Observe => "等待换区",
            Step.Done => "换区成功", _ => "等待菜单"
        });
#endif
        Status = message;
        since = now;
        next = now + 320;
        candidate = null;
    }

    // Require two independent framework samples before each irreversible UI dispatch.
    private bool Stable(uint id, int row, string text, long now)
    {
        if (candidate == (id, row, text)) return now - stable >= 250;
        candidate = (id, row, text);
        stable = now;
        return false;
    }

    private AtkUnitBase* Window(string name, int index = 1)
    {
        var handle = gui.GetAddonByName(name, index);
        return handle.IsNull || !handle.IsVisible || handle.Name != name ? null : (AtkUnitBase*)handle.Address;
    }

    private static bool Ready(AtkUnitBase* unit) => unit != null && unit->Id != 0 && unit->IsReady &&
        unit->UiFlagsHideCount == 0 && unit->Alpha != 0 && unit->RootNode != null;

    private static readonly string[] ForeignWindows =
        ["Talk", "SelectOk", "SelectIconString", "Request", "ContentsFinderConfirm", "WorldTravelSelect",
         "TelepotTown"];
    private static readonly string[] SingleWindows = ["SelectYesno", "SelectString", "HousingSelectBlock"];
    private string? Conflict()
    {
        foreach (var name in ForeignWindows) if (Window(name) != null) return name;
        foreach (var name in SingleWindows) if (Window(name, 2) != null) return name + " ×2";
        return null;
    }

    private bool Loading => flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51] ||
        client.TerritoryType == 0 || objects.LocalPlayer == null;

    private bool Unsafe => Loading || !client.IsLoggedIn || gui.GameUiHidden || flags[ConditionFlag.LoggingOut] ||
        client.IsPvP || flags[ConditionFlag.InCombat] || flags[ConditionFlag.Unconscious] ||
        flags[ConditionFlag.BoundByDuty] || flags[ConditionFlag.BoundByDuty56] || flags[ConditionFlag.BoundByDuty95] ||
        flags[ConditionFlag.Mounted] || flags[ConditionFlag.RidingPillion] || flags[ConditionFlag.InFlight] ||
        flags[ConditionFlag.Mounting] || flags[ConditionFlag.Mounting71] || flags[ConditionFlag.MountOrOrnamentTransition] ||
        flags[ConditionFlag.Casting] || flags[ConditionFlag.Casting87] ||
        flags[ConditionFlag.WatchingCutscene] || flags[ConditionFlag.WatchingCutscene78] ||
        flags[ConditionFlag.OccupiedInCutSceneEvent] || objects.LocalPlayer is not { IsDead: false, IsCasting: false };

    private bool SameCrystal(bool entering)
    {
        if (client.TerritoryType != city || player.ContentId != owner || player.CurrentWorld.RowId != world ||
            objects.LocalPlayer is not { Address: not 0 } actor ||
            objects.SearchById(crystal) is not { Address: not 0, ObjectKind: ObjectKind.Aetheryte } obj ||
            obj.BaseId != hubId || obj.GameObjectId != crystal || EventFramework.Addresses.Instance.Value == 0)
            return false;
        var fw = EventFramework.Instance();
        if (fw == null) return false;
        if (entering)
            return obj.IsTargetable && EventFramework.MemberFunctionPointers.CheckInteractRange != null &&
                fw->CheckInteractRange((NativeObject*)actor.Address, (NativeObject*)obj.Address, 1, false);
        bool Different(ulong id) => id is not (0 or 0xE0000000 or ulong.MaxValue) && id != crystal &&
            objects.SearchById(id)?.ObjectKind is ObjectKind.Aetheryte or ObjectKind.EventObj or ObjectKind.EventNpc;
        return !Different(fw->SceneGameObjectId.Id) && !Different(fw->EventState1.ObjectId.Id) &&
            !Different(fw->EventState2.ObjectId.Id);
    }

    // Bind the live object now. Poll rechecks it and waits for a stable scene before opening.
    internal bool Begin(uint hub, uint territory, int ward, ulong crystalObjectId, long now, CrystalPage page = CrystalPage.None)
    {
        if (step is not (Step.Idle or Step.Done or Step.Failed)) return false;
        Reset();
        city = HubCity(hub, territory);
        hubId = hub;
        destination = territory;
        selectedWard = ward;
        owner = player.ContentId;
        world = player.CurrentWorld.RowId;
        crystal = crystalObjectId;
        var reuse = page is CrystalPage.Root or CrystalPage.District or CrystalPage.Ward;
        var parent = Window("SelectString");
        var list = Window("HousingSelectBlock");
        if (city == 0 || ward is < 1 or > 30 || owner == 0 || world == 0 ||
            crystal is 0 or 0xE0000000 or ulong.MaxValue || Unsafe || !SameCrystal(!reuse))
            return Refuse("未核实本次住宅区、区号、所在主城或大水晶。");
        if (Conflict() != null || Window("SelectYesno") != null ||
            (reuse ? (page == CrystalPage.Ward ? !Ready(list) : list != null || !Ready(parent)) :
                flags[ConditionFlag.Occupied] || flags[ConditionFlag.OccupiedInEvent] ||
                flags[ConditionFlag.OccupiedInQuestEvent] || parent != null || list != null))
            return Refuse("已有交互窗口，未接管。");
        if (data.GetExcelSheet<Aetheryte>().GetRowOrDefault(hub) is not { IsAetheryte: true, Invisible: false } a ||
            a.Territory.RowId != city || data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory) is not { } zone ||
            zone.TerritoryIntendedUse.RowId != 13 || zone.PlaceName.RowId == 0)
            return Refuse("国服大水晶或住宅区数据不符。");
        place = zone.PlaceName.RowId;
        district = zone.PlaceName.Value.Name.ToString().Trim();
        residential = data.GetExcelSheet<RawRow>(name: "transport/Aetheryte").GetRow(2).ReadStringColumn(1).ToString().Trim();
        var addon = data.GetExcelSheet<Addon>();
        choose = addon.GetRow(6349).Text.ToString().Trim();
        move = addon.GetRow(6354).Text.ToString().Trim();
        confirmation = Evaluate(6355, ward);
        if (residential.Length == 0 || choose.Length == 0 || move.Length == 0 ||
            !MatchesPrompt(district, ward, confirmation, confirmation))
            return Refuse("未能核实国服住宅区传送文本。");
        opening.Begin(crystal, now, reuse);
        if (reuse)
        {
            parentId = parent == null ? 0u : parent->Id;
            listId = list == null ? 0u : list->Id;
            Enter(page == CrystalPage.Ward ? Step.Ward : page == CrystalPage.District ? Step.District : Step.Crystal,
                now, "沿用已打开的大水晶菜单，核对住宅区入口和区号。");
        }
        else Enter(Step.Crystal, now, opening.WaitingFor("主城大水晶菜单"));
        return true;
    }

    private string Evaluate(uint id, int ward) =>
        evaluator.EvaluateFromAddon(id, [place, (uint)ward]).ToString();

    private static string Compact(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
    private static string Label(string district, int ward) =>
        $"{district}第{ward.ToString(CultureInfo.InvariantCulture)}区";
    internal static bool MatchesPrompt(string district, int ward, string expected, string text) =>
        ward is >= 1 and <= 30 && !string.IsNullOrWhiteSpace(district) &&
        Compact(expected) == $"要移动到{Label(district, ward)}吗？" && Compact(text) == Compact(expected);

    internal HousingMenuState Poll(long now, long lastStateError = 0)
    {
        if (step == Step.Done) return HousingMenuState.Complete;
        if (step is Step.Idle or Step.Failed) return HousingMenuState.Blocked;
        if (flags[ConditionFlag.LoggingOut] || player.ContentId != 0 && player.ContentId != owner ||
            player.CurrentWorld.RowId != 0 && player.CurrentWorld.RowId != world)
            return Block("角色或服务器已改变，已停止住宅区传送。");
        if (step == Step.Prompt && (Loading || client.TerritoryType == destination))
            Enter(Step.Observe, now, "正在核实住宅区落点。");
        if (step == Step.Observe) return Observe(now);
        if (now < next) return HousingMenuState.Waiting;
        next = now + 120;
        if (now - since > 15000) return Block(step switch
        {
            Step.Crystal when opening.Seen => "大水晶菜单已出现，但内容未稳定，未选择。",
            Step.Crystal when opening.Attempts == 0 => "未确认角色已站稳并可与大水晶交互，未点击。",
            Step.Crystal => $"大水晶交互 {opening.Attempts} 次仍未显示菜单。" +
                (opening.StateError ? "期间收到 579「当前状态无法使用」。" : ""),
            Step.District => "未能核实「移动到指定小区」菜单，未重复选择。",
            Step.Ward or Step.Verify => "未核实住宅区列表或选中区号，未提交移动。",
            _ => "等待住宅区确认框超时，未重复提交移动。"
        });
        if (Unsafe) return Block("角色当前处于读条、骑乘、过场或受限状态，停止住宅交互。");
        if (!SameCrystal(false)) return Block("大水晶对象或当前交互对象已改变，停止住宅交互。");
        if (opening.ForeignEvent(flags[ConditionFlag.OccupiedInQuestEvent], crystal))
            return Block("打开大水晶前已有其他事件，未接管。");
        if (Conflict() is { } other) return Block($"住宅行程检测到其他窗口 {other}，未继续。");
        var menu = Window("SelectString");
        var list = Window("HousingSelectBlock");
        var yes = Window("SelectYesno");
        if (yes != null && step != Step.Prompt ||
            menu != null && step is not (Step.Crystal or Step.District) && menu->Id != parentId ||
            list != null && listId != 0 && list->Id != listId)
            return Block("出现非本次住宅区行程的窗口，未操作。");
        if (step == Step.Crystal)
        {
            var agent = AgentWorldTravel.Instance();
            if (agent == null || agent->IsInQueue) return Block("跨服状态变化，未打开住宅区菜单。");
            var decision = opening.Poll(now, flags, objects, menu != null || list != null, lastStateError);
            if (decision == CrystalOpening.Decision.Stop) return Block("大水晶或交互归属已改变，未接管菜单。");
            if (decision != CrystalOpening.Decision.Observe)
            {
                Status = opening.WaitingFor("主城大水晶菜单");
                return HousingMenuState.Waiting;
            }
            Status = "已看到大水晶菜单，正在核实住宅区入口。";
        }
        // Another helper may already have expanded the housing category.
        // Require the same interaction and exact city/ward header below.
        if (list != null && step is Step.Crystal or Step.District)
        {
            if (!Ready(list)) return HousingMenuState.Waiting;
            parentId = menu == null ? 0u : menu->Id;
            listId = list->Id;
            Enter(Step.Ward, now, "已出现选区窗口，正在核实住宅区和区号。");
            return HousingMenuState.Waiting;
        }
        if (step is Step.Crystal or Step.District && Ready(menu)) return Select((AddonSelectString*)menu, now);
        if (step is Step.Ward or Step.Verify && Ready(list)) return SelectWard(list, now);
        if (step == Step.Prompt && Ready(yes)) return Confirm((AddonSelectYesno*)yes, now);
        candidate = null;
        return HousingMenuState.Waiting;
    }

    internal static int Unique(string option, IReadOnlyList<string> labels)
    {
        if (string.IsNullOrWhiteSpace(option)) return -1;
        int index = -1;
        for (var i = 0; i < labels.Count; i++)
        {
            if (!string.Equals(labels[i].Trim(), option, StringComparison.Ordinal)) continue;
            if (index >= 0) return -1;
            index = i;
        }
        return index;
    }

    private HousingMenuState Select(AddonSelectString* dialog, long now)
    {
        var menu = &dialog->PopupMenu.PopupMenu;
        if (menu->List == null || menu->EntryNames == null || menu->EntryCount is < 1 or > 32)
            return HousingMenuState.Waiting;
        var labels = new string[menu->EntryCount];
        for (var i = 0; i < labels.Length; i++)
        {
            if (menu->EntryNames[i].Value == null) return HousingMenuState.Waiting;
            labels[i] = MemoryHelper.ReadSeStringNullTerminated((nint)menu->EntryNames[i].Value).TextValue;
        }
        var first = step == Step.Crystal;
        var index = Unique(first ? residential : choose, labels);
        if (first && !labels.Any(s => s.Trim() == residential) && Unique(choose, labels) >= 0)
        {
            first = false;
            index = Unique(choose, labels);
        }
        if (index < 0 && !first && Unique(residential, labels) >= 0 && dialog->AtkUnitBase.Id == parentId)
            return HousingMenuState.Waiting;
        if (index < 0 || index >= menu->List->GetItemCount() || menu->List->GetItemDisabledState(index))
            return Block("没有唯一可用的住宅区传送选项，请核实主城传送是否已解锁。");
        if (!Stable(dialog->AtkUnitBase.Id, index, string.Join('\n', labels), now)) return HousingMenuState.Waiting;
        parentId = dialog->AtkUnitBase.Id;
        Enter(first ? Step.District : Step.Ward, now, first ? "已选择住宅区传送，等待指定小区选项。" : "正在核对住宅区区号。");
        AtkValue value = new() { Type = AtkValueType.Int, Int = index };
        dialog->AtkUnitBase.FireCallback(1, &value, true);
#if JOURNAL
        JourneyJournal.Note("已提交住宅菜单选择");
#endif
        return HousingMenuState.Waiting;
    }

    private static string Text(AtkTextNode* node)
    {
        if (node == null || node->NodeText.Length is 0 or > 1024) return "";
        return new ReadOnlySeStringSpan(node->NodeText.AsSpan()).ToString().Trim();
    }

    internal static bool WardLabel(int number, string label) =>
        number is >= 1 and <= 30 && label.Trim().Length is 1 or 2 &&
        int.TryParse(label.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var actual) && actual == number;

    // CN HousingSelectBlock.uld uses radio nodes 3..32 under group 2.
    // Only button 34 is the ward transfer. The tabs and listing are unrelated.
    private HousingMenuState SelectWard(AtkUnitBase* unit, long now)
    {
        listId = unit->Id;
        int current = 0;
        for (int i = 1; i <= 30; i++)
        {
            uint nodeId = (uint)(i + 2);
            var component = unit->GetComponentByNodeId(nodeId);
            if (component == null || component->GetComponentType() != ComponentType.RadioButton ||
                component->OwnerNode == null || component->OwnerNode->NodeId != nodeId ||
                component->OwnerNode->ParentNode == null || component->OwnerNode->ParentNode->NodeId != 2)
                return Block("住宅区选区布局已改变，未选择。");
            var button = (AtkComponentRadioButton*)component;
            if (button->IsChecked)
            {
                if (current != 0) return Block("选区窗口同时标记了多个区，未选择。");
                current = i;
            }
            if (i != selectedWard && !button->IsChecked) continue;
            var label = Text(button->ButtonTextNode);
            if (label.Length == 0) return HousingMenuState.Waiting;
            if (!WardLabel(i, label) || !button->OwnerNode->AtkResNode.IsVisible() ||
                i == selectedWard && !button->IsEnabled && !button->IsChecked)
                return Block("对应区号不可用或按钮文本不符，未选择。");
        }
        if (current == 0) return HousingMenuState.Waiting;
        if (step == Step.Verify && current != selectedWard)
            return current == previousWard ? HousingMenuState.Waiting : Block("选中的区号已改变，未继续。");
        var header = Text(unit->GetTextNodeById(36));
        if (Compact(header) != Compact(Evaluate(6364, current)) || Compact(header) != Label(district, current))
            return HousingMenuState.Waiting;
        if (!Stable(listId, current, header, now)) return HousingMenuState.Waiting;
        if (current != selectedWard)
        {
            previousWard = current;
            Enter(Step.Verify, now, $"等待游戏核实{Label(district, selectedWard)}。");
            AtkValue* values = stackalloc AtkValue[2];
            values[0] = new() { Type = AtkValueType.Int, Int = 1 };
            values[1] = new() { Type = AtkValueType.Int, Int = selectedWard - 1 };
            unit->FireCallback(2, values, true);
#if JOURNAL
            JourneyJournal.Note("已提交住宅区号选择");
#endif
            return HousingMenuState.Waiting;
        }
        var go = unit->GetComponentButtonById(34);
        if (go == null || go->GetComponentType() != ComponentType.Button || go->OwnerNode == null ||
            go->OwnerNode->NodeId != 34 || !go->OwnerNode->AtkResNode.IsVisible() || !go->IsEnabled ||
            Text(go->ButtonTextNode) != move) return HousingMenuState.Waiting;
        Enter(Step.Prompt, now, $"正在核对{Label(district, selectedWard)}的移动确认。");
        unit->FireCallbackInt(0);
#if JOURNAL
        JourneyJournal.Note("已发出住宅区移动请求");
#endif
        return HousingMenuState.Waiting;
    }

    private HousingMenuState Confirm(AddonSelectYesno* box, long now)
    {
        var text = Text(box->PromptText);
        if (text.Length == 0 || box->YesButton == null || !box->YesButton->IsEnabled ||
            box->YesButton->OwnerNode == null || !box->YesButton->OwnerNode->AtkResNode.IsVisible())
            return HousingMenuState.Waiting;
        if (!MatchesPrompt(district, selectedWard, confirmation, text))
            return Block("确认框与所选住宅区或区号不一致，未确认。");
        if (!Stable(box->AtkUnitBase.Id, selectedWard, text, now)) return HousingMenuState.Waiting;
        var e = box->YesButton->OwnerNode->AtkResNode.AtkEventManager.Event;
        for (int i = 0; e != null && i < 16; i++, e = e->NextEvent)
        {
            if (e->Listener != (AtkEventListener*)box || e->State.EventType is not (AtkEventType.ButtonClick or AtkEventType.MouseClick))
                continue;
            Enter(Step.Observe, now, $"已请求前往{Label(district, selectedWard)}，等待换区。");
            box->AtkUnitBase.ReceiveEvent(e->State.EventType, (int)e->Param, e, null);
#if JOURNAL
            JourneyJournal.Note("已提交住宅区移动确认");
#endif
            return HousingMenuState.Submitted;
        }
        return Block("未找到本次住宅区移动的确认按钮。");
    }

    private HousingMenuState Observe(long now)
    {
        if (now - since > 60000) Status = "正在等待已提交的住宅区传送落点。";
        if (Loading || !client.IsLoggedIn || player.ContentId == 0 || player.CurrentWorld.RowId == 0 ||
            client.TerritoryType == city) return HousingMenuState.Submitted;
        if (client.TerritoryType != destination) return Block("实际到达区域与指定住宅区不符。");
        var actual = CurrentWard();
        if (actual == 0) return HousingMenuState.Submitted;
        if (actual != selectedWard) return Block("实际到达区号与本次选择不符。");
        Enter(Step.Done, now, $"已确认抵达{Label(district, selectedWard)}。");
        return HousingMenuState.Complete;
    }
}
