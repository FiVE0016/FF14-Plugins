using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace LocalToolkit;

internal sealed unsafe partial class DutyFinderModule
{
    private readonly record struct Request(ulong Owner, byte Tab, int Index, uint Row, FinderDuty Duty,
        long Deadline, FinderStage Stage = FinderStage.Initial);
    private Request? captured, pending;
    private nint inputEvent;
    private long lastJoin;

    private static FinderDuty Key(ContentsId id) => new((byte)id.ContentType, id.Id);

    private static AgentContentsFinder* Agent(AddonContentsFinder* addon)
    {
        var agent = AgentContentsFinder.Instance();
        return agent != null && agent->IsAgentActive() && agent->GetAddonId() == addon->Id ? agent : null;
    }

    // Column 1 is the one-based position in the agent's content vector. A visual
    // tree index includes headers, and a roulette can share its numeric ID with a duty.
    private static bool Row(AtkComponentTreeList* list, AgentContentsFinder* agent, int index,
        out uint row, out uint flags, out FinderDuty duty, out AtkComponentListItemRenderer* renderer)
    {
        row = flags = 0;
        duty = default;
        renderer = null;
        if (list == null || agent == null || list->LayoutRefreshPending || index < 0 ||
            index >= list->ItemCount || index >= list->Items.Count) return false;
        var item = list->Items[index].Value;
        if (item == null || item->IsHidden || item->UIntValues.Count < 6) return false;
        row = item->UIntValues[1];
        flags = item->UIntValues[5];
        if (!DutyFinderDecision.Leaf((int)item->Type, row, flags) || row > agent->ContentList.Count) return false;
        var contents = agent->ContentList[(int)row - 1].Value;
        if (contents == null) return false;
        duty = Key(contents->Id);
        renderer = item->Renderer;
        return duty.Valid && renderer != null && renderer->ListItemIndex == index;
    }

    private bool DialogOpen() => gui.GetAddonByName("ContentsFinderSetting").IsVisible ||
        gui.GetAddonByName("ContentsFinderConfirm").IsVisible || gui.GetAddonByName("SelectYesno").IsVisible ||
        gui.GetAddonByName("SelectOk").IsVisible || gui.GetAddonByName("ContextMenu").IsVisible;

    private void OnInput(AddonEvent phase, AddonContentsFinder* addon, AddonReceiveEventArgs args)
    {
        var kind = (AtkEventType)args.AtkEventType;
        if (phase == AddonEvent.PreReceiveEvent &&
            kind is AtkEventType.MouseDown or AtkEventType.ButtonClick or AtkEventType.ListItemClick)
            pending = null;
        if (kind != AtkEventType.ListItemClick || args.EventParam != 0 || args.AtkEvent == 0) return;
        if (phase == AddonEvent.PostReceiveEvent)
        {
            if (inputEvent != args.AtkEvent) return;
            inputEvent = 0;
            if (!args.PreventOriginalRequested && captured != null) pending = captured;
            captured = null;
            return;
        }

        captured = null;
        inputEvent = 0;
        var now = Environment.TickCount64;
        if (args.PreventOriginalRequested || args.AtkEventData == 0 || now - lastJoin < 800 ||
            player.ContentId == 0 || !Registration(addon) || DialogOpen()) return;
        var click = ((AtkEventData*)args.AtkEventData)->ListItemData;
        var agent = Agent(addon);
        if (click.MouseButtonId != 0 || !Row(addon->DutyList, agent, click.SelectedIndex,
            out var row, out _, out var duty, out var renderer) || renderer != click.ListItemRenderer ||
            click.ListItem != addon->DutyList->Items[click.SelectedIndex].Value || CheckBox(renderer) == null) return;

        var game = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        var name = renderer->GetTextNodeById(6);
        if (game == null || !game->CursorInputs.IsGameWindowFocused || name == null || !name->AtkResNode.IsVisible()) return;
        var node = &name->AtkResNode;
        var scale = node->Transform;
        if (!(scale.M11 > 0 && scale.M22 > 0)) return;
        ref var cursor = ref game->CursorInputs;
        var x = (cursor.PositionX - node->ScreenX) / scale.M11 + node->X;
        var y = (cursor.PositionY - node->ScreenY) / scale.M22 + node->Y;
        var hit = renderer->EventNode == null ? 0 : renderer->EventNode->NodeId;
        if (!DutyFinderDecision.NameClick(click.MouseButtonId, hit, x, y)) return;

        // Leave the native details/selection handler intact. Match its post event
        // before doing anything. No name click means no pending registration.
        inputEvent = args.AtkEvent;
        captured = new(player.ContentId, agent->SelectedTab, click.SelectedIndex, row, duty, now + 1500);
    }

    private void Tick(IFramework _)
    {
        if (disposed || framework.IsFrameworkUnloading) return;
        try
        {
            if (window == 0) return;
            if (!Enabled)
            {
                Detach(Current(false));
                return;
            }
            if (pending is not { } request) return;
            var now = Environment.TickCount64;
            var addon = Current();
            if (!SameWindow(addon) || player.ContentId != request.Owner ||
                !Registration(addon) || DialogOpen())
            {
                pending = null;
                return;
            }
            if (now > request.Deadline)
            {
                Stop("等待游戏更新勾选或参加状态超时", request);
                return;
            }
            var agent = Agent(addon);
            if (agent == null || agent->SelectedTab != request.Tab)
            {
                pending = null;
                return;
            }
            if (addon->DutyList->LayoutRefreshPending || agent->ListChanged) return;
            if (!Row(addon->DutyList, agent, request.Index, out var row, out var flags, out var duty, out var renderer)
                || row != request.Row || duty != request.Duty)
            {
                Stop("任务列表已变化", request);
                return;
            }
            var box = CheckBox(renderer);
            if (box == null) { Stop("无法确认任务行", request); return; }
            var count = agent->SelectedContent.Count;
            var selected = count == 1 ? Key(agent->SelectedContent[0]) : default;
            var action = DutyFinderDecision.Next(request.Stage, duty, Key(agent->SelectedDuty), flags,
                (box->NodeFlags & NodeFlags.Enabled) != 0, count, selected,
                addon->ClearSelectionButton->IsEnabled, addon->JoinButton->IsEnabled);
            switch (action)
            {
                case FinderAction.Stop:
                    Stop("当前详情或勾选内容已变化", request);
                    break;
                case FinderAction.Clear:
                    pending = request with { Stage = FinderStage.Clearing };
                    addon->FireCallbackInt(13);
                    break;
                case FinderAction.Select:
                    pending = request with { Stage = FinderStage.Selecting };
                    AtkValue* args = stackalloc AtkValue[2];
                    args[0] = new() { Type = AtkValueType.Int, Int = 3 };
                    args[1] = new() { Type = AtkValueType.UInt, UInt = row };
                    addon->FireCallback(2, args, false);
                    break;
                case FinderAction.Join:
                    // Action 5 is the client's own Join command. Never send the
                    // multiplexed bottom-button action, which can also withdraw.
                    pending = null;
                    lastJoin = now;
                    log.Information("[任务界面优化] 点击任务名，已核对唯一选择 {Type}/{Id}，请求参加。", duty.Type, duty.Id);
                    addon->FireCallbackInt(5);
                    break;
            }
        }
        catch (Exception ex) { Fail(ex); }
    }

    private void Stop(string reason, Request request)
    {
        pending = null;
        log.Information("[任务界面优化] {Reason}，未提交报名。任务 {Type}/{Id}，阶段 {Stage}。",
            reason, request.Duty.Type, request.Duty.Id, request.Stage);
    }
}
