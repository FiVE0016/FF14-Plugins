using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace LocalToolkit;

internal sealed unsafe partial class QuickWorldVisit
{
    private sealed class DeskVisit(InnDesk desk, InnScript script)
    {
        internal readonly InnDesk Desk = desk;
        internal readonly InnScript Script = script;
        internal long Resting, Sent, Changed, LastClick;
        internal int Attempts;
        internal ulong Instance;
        internal bool Observed, Topic, Entry, Confirmed;
        internal string Candidate = "", Speaker = "";
        internal readonly HashSet<string> Clicked = [];

        internal bool Ready(string key, long now)
        {
            if (Candidate != key) { Candidate = key; Changed = now; return false; }
            if (now - Changed < 350 || now - LastClick < 550 || !Clicked.Add(key)) return false;
            LastClick = now;
            return true;
        }
    }

    private DeskVisit? deskVisit;

    private void BeginDesk(long now)
    {
        var desk = InnDesk.For(destinationRoom.Id);
        var warp = data.GetExcelSheet<Warp>().GetRowOrDefault(destinationRoom.Warp);
        if (warp is not { } row || row.TerritoryType.RowId != destinationRoom.Id ||
            row.WarpLogic.ValueNullable?.WarpName.ToString() is not { Length: > 0 } name ||
            !name.StartsWith("WarpInn", StringComparison.Ordinal) ||
            InnScript.Read(row, data.GetExcelSheet<RawRow>(name: "warp/" + name)) is not { } script)
        { End("未核实旅馆菜单，未操作前台。"); return; }
        deskVisit = new(desk, script);
        deadline = now + 45_000;
        Stage($"已到达{destinationRoom.Name}前台，等待站稳后办理入住。");
#if JOURNAL
        JourneyJournal.Note("抵达旅馆前台");
#endif
    }

    private AtkUnitBase* Window(string name)
    {
        var addon = gui.GetAddonByName(name);
        return addon.IsNull || !addon.IsVisible || addon.Name != name ? null : (AtkUnitBase*)addon.Address;
    }

    private static bool Visible(AtkUnitBase* unit) => unit != null && unit->IsReady && unit->Alpha != 0 &&
        unit->UiFlagsHideCount == 0 && unit->RootNode != null && unit->RootNode->IsVisible();

    private static string NodeText(AtkTextNode* node) =>
        node == null || node->NodeText.Length is 0 or > 4096 ? "" :
            InnScript.Compact(new ReadOnlySeStringSpan(node->NodeText.AsSpan()).ToString());

    private IGameObject? FindKeeper(DeskVisit visit)
    {
        IGameObject? found = null;
        foreach (var obj in objects)
        {
            if (obj.ObjectKind != ObjectKind.EventNpc || obj.Address == 0 ||
                obj.GameObjectId is 0 or 0xE0000000 or ulong.MaxValue ||
                !visit.Desk.Matches(obj.BaseId, obj.Position)) continue;
            if (visit.Instance != 0)
            {
                if (obj.GameObjectId == visit.Instance) return obj;
                continue;
            }
            if (!obj.IsTargetable) continue;
            if (found != null) return null;
            found = obj;
        }
        return found;
    }

    private void PollDesk(DeskVisit visit, long now)
    {
        if (client.TerritoryType != visit.Desk.Zone) { End("已离开前台所在区域。"); return; }
        if (gui.GameUiHidden || Manual(false, true) != null || flags[ConditionFlag.Mounted] ||
            flags[ConditionFlag.Casting] || flags[ConditionFlag.MountOrOrnamentTransition])
        { visit.Resting = 0; visit.Candidate = ""; return; }
        if (Window("JournalAccept") != null || Window("JournalResult") != null || Window("Request") != null ||
            Window("Shop") != null || Window("SelectOk") != null || Window("ContentsFinderConfirm") != null ||
            Window("CutSceneSelectString") != null || Window("SelectString2") != null || Window("SelectIconString2") != null)
        { End("出现其他操作窗口，已让出旅馆交互。"); return; }
        var talk = Window("Talk");
        var list = Window("SelectString");
        var icon = Window("SelectIconString");
        var confirm = Window("SelectYesno");
        var open = talk != null || list != null || icon != null || confirm != null;
        var occupied = flags[ConditionFlag.OccupiedInEvent] || flags[ConditionFlag.OccupiedInQuestEvent] ||
            flags[ConditionFlag.Occupied];
        if (visit.Attempts == 0 && (open || occupied))
        { visit.Resting = 0; return; }
        if (visit.Attempts > 0 && open) visit.Observed = true;
        if (objects.LocalPlayer is not { Address: not 0, IsDead: false, IsCasting: false } actor ||
            FindKeeper(visit) is not { } keeper || Vector3.DistanceSquared(actor.Position, keeper.Position) > 36)
        { visit.Resting = 0; return; }
        var fw = EventFramework.Instance();
        if (fw == null) return;
        if (!open)
        {
            visit.Candidate = "";
            if (occupied || visit.Observed)
            {
                visit.Resting = 0;
                if (!occupied && now - Math.Max(visit.LastClick, visit.Sent) > 10000)
                    End("前台对话已结束，未观察到进入客房，未重复点击。");
                return;
            }
            if (visit.Attempts >= 3 && now - visit.Sent >= 3000)
            { End("前台未响应，已停止重试。"); return; }
            var map = AgentMap.Instance();
            if (map == null || map->IsPlayerMoving || !keeper.IsTargetable ||
                EventFramework.MemberFunctionPointers.CheckInteractRange == null ||
                !fw->CheckInteractRange((NativeObject*)actor.Address, (NativeObject*)keeper.Address, 1, false))
            { visit.Resting = 0; return; }
            if (visit.Resting == 0) visit.Resting = now;
            if (now - visit.Resting < 900 || !InnDesk.CanRequest(visit.Attempts, visit.Observed, now - visit.Sent)) return;
            var system = TargetSystem.Instance();
            if (system == null || TargetSystem.MemberFunctionPointers.InteractWithObject == null ||
                data.GetExcelSheet<ENpcBase>().GetRowOrDefault(keeper.BaseId) is not { } row ||
                !row.ENpcData.ToArray().Any(x => x.RowId == destinationRoom.Warp))
            { End("前台与旅馆入口不匹配，未交互。"); return; }
            visit.Instance = keeper.GameObjectId;
            visit.Speaker = InnScript.Compact(keeper.Name.TextValue);
            visit.Sent = now;
            visit.Attempts++;
            Stage($"正在与{destinationRoom.Name}前台交互，第 {visit.Attempts} 次。");
#if JOURNAL
            JourneyJournal.Note("旅馆前台交互", $"第 {visit.Attempts} 次");
#endif
            system->InteractWithObject((NativeObject*)keeper.Address, false);
            return;
        }

        if (visit.Instance == 0) return;
        var a = fw->EventState1;
        var b = fw->EventState2;
        var scene = fw->SceneGameObjectId.Id;
        bool Other(ulong id) => id is not (0 or 0xE0000000 or ulong.MaxValue) && id != visit.Instance &&
            objects.SearchById(id)?.ObjectKind is ObjectKind.EventNpc or ObjectKind.EventObj;
        if (Other(scene) || Other(a.ObjectId.Id) || Other(b.ObjectId.Id) ||
            a.EventId.Id is > 0x10000 and <= 0x1ffff || b.EventId.Id is > 0x10000 and <= 0x1ffff)
        { End("当前事件或发言人已变化，未操作其他对话。"); return; }
        var bound = a.EventId.Id == destinationRoom.Warp || b.EventId.Id == destinationRoom.Warp;
        var owner = bound || scene == visit.Instance || a.ObjectId.Id == visit.Instance || b.ObjectId.Id == visit.Instance;
        if (!owner && !occupied) return;
        if (confirm != null)
        {
            if (list == null && icon == null && talk == null && Visible(confirm))
                ConfirmRoom(visit, (AddonSelectYesno*)confirm, bound, now);
            return;
        }
        if (list != null || icon != null)
        {
            if ((list == null) != (icon == null) && Visible(list != null ? list : icon))
                ChooseRoom(visit, list, icon, owner, now);
            return;
        }
        if (!Visible(talk)) return;
        var box = (AddonTalk*)talk;
        var first = NodeText(box->AtkTextNode220);
        var second = NodeText(box->AtkTextNode228);
        if (visit.Script.Dialogue(visit.Speaker, first, second) is not { } body ||
            !visit.Ready("Talk:" + body, now)) return;
        var stage = AtkStage.Instance();
        if (stage == null) return;
        Stage(visit.Entry ? "正在推进入住后的前台对白。" : "正在推进旅馆前台对白。");
        AtkEvent click = new()
        {
            Listener = (AtkEventListener*)talk, Target = &stage->AtkEventTarget,
            State = new AtkEventState { StateFlags = (AtkEventStateFlags)0x84 },
        };
        AtkEventData payload = default;
        bool SamePage() => Window("Talk") == talk && Visible(talk) &&
            NodeText(box->AtkTextNode220) == first && NodeText(box->AtkTextNode228) == second;
        talk->ReceiveEvent(AtkEventType.MouseDown, 0, &click, &payload);
        if (SamePage()) talk->ReceiveEvent(AtkEventType.MouseClick, 0, &click, &payload);
        if (SamePage()) talk->ReceiveEvent(AtkEventType.MouseUp, 0, &click, &payload);
    }

    private void ChooseRoom(DeskVisit visit, AtkUnitBase* text, AtkUnitBase* icon, bool owner, long now)
    {
        if (visit.Entry) return;
        var popup = icon != null ? &((AddonSelectIconString*)icon)->PopupMenu.PopupMenu :
            &((AddonSelectString*)text)->PopupMenu.PopupMenu;
        if (popup->List == null || popup->EntryNames == null || popup->EntryCount is < 1 or > 32 ||
            popup->EntryCount != popup->List->GetItemCount()) return;
        var labels = new string[popup->EntryCount];
        for (int i = 0; i < labels.Length; i++)
        {
            if (popup->EntryNames[i].Value == null) return;
            labels[i] = InnScript.Compact(MemoryHelper.ReadSeStringNullTerminated((nint)popup->EntryNames[i].Value).TextValue);
        }
        var index = visit.Script.Select(labels, owner && !visit.Topic);
        if (index < 0 || popup->List->GetItemDisabledState(index) || !owner && visit.LastClick == 0) return;
        if (!visit.Ready("Menu:" + string.Join('\n', labels), now)) return;
        if (labels[index] == visit.Script.Entry) visit.Entry = true;
        else visit.Topic = true;
        Stage(visit.Entry ? $"已选择「{visit.Script.Entry}」，等待实际进入客房。" : "已选择旅馆前台的对话入口。");
#if JOURNAL
        JourneyJournal.Note("前台菜单已选择", visit.Entry ? "办理入住" : "进入对话");
#endif
        AtkValue value = new() { Type = AtkValueType.Int, Int = index };
        (icon != null ? icon : text)->FireCallback(1, &value, true);
    }

    private void ConfirmRoom(DeskVisit visit, AddonSelectYesno* dialog, bool bound, long now)
    {
        if (visit.Confirmed || dialog->PromptText == null || dialog->YesButton == null ||
            !dialog->YesButton->IsEnabled || dialog->YesButton->OwnerNode == null ||
            !dialog->YesButton->OwnerNode->AtkResNode.IsVisible()) return;
        var prompt = NodeText(dialog->PromptText);
        if (!visit.Script.Confirms(prompt, visit.Entry, bound) || !visit.Ready("Confirm:" + prompt, now)) return;
        visit.Confirmed = true;
#if JOURNAL
        JourneyJournal.Note("旅馆入住确认通过", "请求进入");
#endif
        Stage("已核实本次入住确认，等待换区。");
        AtkValue yes = new() { Type = AtkValueType.Int, Int = 0 };
        dialog->AtkUnitBase.FireCallback(1, &yes, true);
    }
}
