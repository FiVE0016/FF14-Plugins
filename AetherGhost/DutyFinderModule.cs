using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace LocalToolkit;

internal sealed unsafe partial class DutyFinderModule : IDisposable
{
    private const string Name = "ContentsFinder";
    private readonly IDalamudPluginInterface pi;
    private readonly ToolboxPreferences prefs;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPlayerState player;
    private readonly IGameGui gui;
    private readonly IAddonLifecycle lifecycle;
    private readonly ICondition condition;
    private readonly IPluginLog log;
    private readonly DutyFinderBar bar;
    private readonly HashSet<nint> hidden = [];
    private nint window;
    private uint windowId;
    private bool disposed, faulted, logged, reportedMismatch;
    private static readonly AddonEvent[] Events =
    [
        AddonEvent.PreReceiveEvent, AddonEvent.PostReceiveEvent, AddonEvent.PreRequestedUpdate,
        AddonEvent.PreRefresh, AddonEvent.PreHide, AddonEvent.PreFinalize, AddonEvent.PreDraw
    ];

    internal DutyFinderModule(IDalamudPluginInterface pi, ToolboxPreferences prefs, IFramework framework,
        IClientState client, IPlayerState player, IGameGui gui, IAddonLifecycle lifecycle, ICondition condition,
        IPluginLog log, IGameConfig gameConfig, IDataManager data, ITextureProvider textures)
    {
        this.pi = pi;
        this.prefs = prefs;
        this.framework = framework;
        this.client = client;
        this.player = player;
        this.gui = gui;
        this.lifecycle = lifecycle;
        this.condition = condition;
        this.log = log;
        bar = new(gui, condition, log, gameConfig, data, textures);
        try
        {
            foreach (var phase in Events) lifecycle.RegisterListener(phase, Name, OnEvent);
            pi.UiBuilder.Draw += Draw;
            framework.Update += Tick;
            log.Information("[任务界面优化] 已接入任务搜索器，开关 {Enabled}。仅响应主动点击任务名。", prefs.Current.OptimizeDutyFinder);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private bool Enabled => !disposed && !faulted && prefs.Current.OptimizeDutyFinder && client.IsLoggedIn &&
        !condition[ConditionFlag.LoggingOut] && !condition[ConditionFlag.BetweenAreas] && !condition[ConditionFlag.BetweenAreas51];

    private AddonContentsFinder* Current(bool visible = true)
    {
        var view = gui.GetAddonByName(Name);
        if (view.IsNull || !view.IsReady || view.Id == 0 || view.Name != Name || (visible && !view.IsVisible)) return null;
        var addon = (AddonContentsFinder*)view.Address;
        return visible && (addon->UiFlagsHideCount != 0 || addon->RootNode == null ||
            !addon->RootNode->IsVisible()) ? null : addon;
    }

    private bool SameWindow(AddonContentsFinder* addon) =>
        addon != null && (nint)addon == window && addon->Id == windowId;

    private void Attach(AddonContentsFinder* addon)
    {
        if (SameWindow(addon)) return;
        if (window != 0) Detach(null);
        window = (nint)addon;
        windowId = addon->Id;
    }

    private void Draw()
    {
        if (disposed || framework.IsFrameworkUnloading) return;
        try
        {
            var addon = Enabled ? Current() : null;
            if (addon == null)
            {
                if (window != 0) Detach(Current(false));
                return;
            }
            Attach(addon);
            bar.Draw(addon);
        }
        catch (Exception ex) { Fail(ex); }
    }

    private void OnEvent(AddonEvent phase, AddonArgs args)
    {
        if (disposed || framework.IsFrameworkUnloading || args.Addon.IsNull) return;
        try
        {
            var addon = (AddonContentsFinder*)args.Addon.Address;
            if (phase is AddonEvent.PreHide or AddonEvent.PreFinalize)
            {
                if (SameWindow(addon)) Detach(addon);
                return;
            }
            if (!Enabled || !args.Addon.IsReady || !args.Addon.IsVisible)
            {
                if (SameWindow(addon)) Detach(addon);
                return;
            }
            if (phase is AddonEvent.PreRefresh or AddonEvent.PreRequestedUpdate)
            {
                if (SameWindow(addon)) RestoreRows(addon);
                return;
            }
            if (phase == AddonEvent.PreDraw)
            {
                if (addon->Id == 0 || addon->RootNode == null || addon->UiFlagsHideCount != 0) return;
                Attach(addon);
                if (Registration(addon)) HideRows(addon);
                else RestoreRows(addon);
                return;
            }
            if (args is AddonReceiveEventArgs input && SameWindow(addon)) OnInput(phase, addon, input);
        }
        catch (Exception ex) { Fail(ex); }
    }

    // The same slots mean Withdraw / Status in a queue, and have other meanings
    // in a duty. Do not change them unless both the live labels and state match.
    private bool Registration(AddonContentsFinder* addon)
    {
        if (condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.InDutyQueue] || gui.GameUiHidden)
            return false;
        var state = ContentsFinder.Instance();
        if (state == null || state->QueueInfo.QueueState != ContentsFinderQueueState.None || Agent(addon) == null)
            return false;
        if (Button(addon->JoinButton, 74, "参加"u8) && Button(addon->ClearSelectionButton, 73, "解除选择"u8) &&
            addon->DutyList != null && addon->DutyList->OwnerNode != null &&
            addon->DutyList->OwnerNode->AtkResNode.NodeId == 52) return true;
        if (!reportedMismatch && addon->JoinButton != null && addon->ClearSelectionButton != null)
        {
            reportedMismatch = true;
            log.Debug("[任务界面优化] 当前窗口的操作按钮或列表与报名页不符，保留原生操作。");
        }
        return false;
    }

    private static bool Button(AtkComponentButton* b, uint id, ReadOnlySpan<byte> label) =>
        b != null && b->OwnerNode != null && b->OwnerNode->AtkResNode.NodeId == id && b->ButtonTextNode != null &&
        b->ButtonTextNode->NodeText.AsSpan().SequenceEqual(label);

    private void Hide(AtkResNode* node)
    {
        if (node == null || !node->IsVisible()) return;
        hidden.Add((nint)node);
        node->ToggleVisibility(false);
    }

    private void Reveal(AtkResNode* node)
    {
        if (node != null && hidden.Remove((nint)node)) node->ToggleVisibility(true);
    }

    private static AtkResNode* CheckBox(AtkComponentListItemRenderer* renderer)
    {
        if (renderer == null) return null;
        var node = renderer->GetNodeById(5);
        if (node == null || node->Type < NodeType.Component || node->ParentNode == null ||
            node->ParentNode->NodeId != 2 || renderer->GetTextNodeById(6) == null) return null;
        var component = ((AtkComponentNode*)node)->Component;
        return component != null && component->GetComponentType() == ComponentType.CheckBox ? node : null;
    }

    private void WalkRows(AtkComponentTreeList* list, bool hide)
    {
        if (list == null || list->Items.Count is <= 0 or > 4096) return;
        var count = hide ? Math.Min(list->ItemCount, list->Items.Count) : list->Items.Count;
        for (int i = 0; i < count; ++i)
        {
            var item = list->Items[i].Value;
            if (item == null || item->Renderer == null || ((int)item->Type & 6) != 0) continue;
            // Offscreen rows can reference a renderer now displaying another item.
            if (hide && (item->IsHidden || item->Renderer->ListItemIndex != i)) continue;
            var node = CheckBox(item->Renderer);
            if (hide) Hide(node);
            else
            {
                Reveal(node);
                if (hidden.Count == 0) break;
            }
        }
    }

    private void HideRows(AddonContentsFinder* addon)
    {
        Hide((AtkResNode*)addon->JoinButton->OwnerNode);
        Hide((AtkResNode*)addon->ClearSelectionButton->OwnerNode);
        WalkRows(addon->DutyList, true);
        if (logged) return;
        logged = true;
        log.Information("[任务界面优化] 已核对报名按钮和任务树，记录 {Count} 行。", addon->DutyList->Items.Count);
    }

    // Always resolve live nodes through their owner. Never dereference a saved
    // renderer address: scrolling, changing tabs and refreshing rebuild the tree.
    private void RestoreRows(AddonContentsFinder* addon)
    {
        if (hidden.Count == 0) return;
        if (addon->JoinButton != null) Reveal((AtkResNode*)addon->JoinButton->OwnerNode);
        if (addon->ClearSelectionButton != null) Reveal((AtkResNode*)addon->ClearSelectionButton->OwnerNode);
        WalkRows(addon->DutyList, false);
        hidden.Clear();
    }

    private void Detach(AddonContentsFinder* addon)
    {
        pending = null;
        captured = null;
        if (!SameWindow(addon)) addon = null;
        if (addon != null) RestoreRows(addon);
        hidden.Clear();
        window = 0;
        windowId = 0;
        inputEvent = 0;
        logged = reportedMismatch = false;
        bar.Restore(addon);
    }

    private void Fail(Exception ex)
    {
        if (faulted) return;
        faulted = true;
        log.Warning("[任务界面优化] 已停止接管并还原窗口。{Error}", DiagnosticPrivacy.Error(ex));
        if (window != 0) Detach(Current(false));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        framework.Update -= Tick;
        pi.UiBuilder.Draw -= Draw;
        lifecycle.UnregisterListener(OnEvent);
        void Cleanup()
        {
            try { Detach(framework.IsFrameworkUnloading ? null : Current(false)); }
            finally { bar.Dispose(); }
        }
        if (framework.IsInFrameworkUpdateThread || framework.IsFrameworkUnloading) Cleanup();
        else _ = framework.RunOnFrameworkThread(Cleanup);
    }
}
