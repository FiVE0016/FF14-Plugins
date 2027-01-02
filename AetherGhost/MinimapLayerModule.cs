using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using static LocalToolkit.NativeUiLayers;
using Unit = LocalToolkit.JobGaugeOrder.Unit;

namespace LocalToolkit;

public enum MinimapLayer { Original, Top, Bottom }

internal sealed class MinimapLayerModule : IDisposable
{
    private const string Name = "_NaviMap";
    private const string RestoreKey = "LocalToolkit.Minimap.Restore.v1";
    private long[]? carry = AppDomain.CurrentDomain.GetData(RestoreKey) as long[];
    private bool firstMap = true;
    private const string Native = "由游戏管理原生小地图的显示顺序。";
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IGameGui gameGui;
    private readonly IAddonLifecycle lifecycle;
    private readonly IPluginLog log;
    private Move? owned;
    private MinimapTail? submittedTail;
    private MinimapLayer mode;
    private long nextCheck, nextAudit, nextWrite, nextLayerSample;
    private int failures;
    private bool disposed;
    private string? reported, layerSample;
    private Unit observed;
    private ushort observedParent;
    private MinimapFrame drawing;
    private static readonly string[] References = [Name, "ChatLog", "ChatLogPanel_0", "_ActionBar", "_PartyList",
        "_ActionBar01", "_ActionBar02", "_ActionBar03", "_ActionBar04", "_ActionBar05", "_ActionBar06",
        "_ActionBar07", "_ActionBar08", "_ActionBar09", "_ActionCross", "_ParameterWidget", "_MainCommand", "_TargetInfo",
        "AreaMap", "Inventory", "Character", "Journal", QuickPanelOrder.AddonName];
    internal ToolboxPreferences Preferences { get; }
    internal string Status { get; private set; } = Native;

    internal MinimapLayerModule(ToolboxPreferences preferences, IFramework framework, IClientState client,
        IGameGui gameGui, IAddonLifecycle lifecycle, IPluginLog log)
    {
        Preferences = preferences;
        this.framework = framework;
        this.client = client;
        this.gameGui = gameGui;
        this.lifecycle = lifecycle;
        this.log = log;
        try
        {
            lifecycle.RegisterListener(AddonEvent.PreFinalize, Name, OnFinalize);
            lifecycle.RegisterListener(AddonEvent.PostSetup, Name, OnReady);
            lifecycle.RegisterListener(AddonEvent.PostShow, Name, OnReady);
            lifecycle.RegisterListener(AddonEvent.PreDraw, References, OnDraw);
            mode = Preferences.Current.MinimapOrder;
            PublishPreference();
            framework.Update += Update;
        }
        catch
        {
            MinimapLayerLink.Clear();
            lifecycle.UnregisterListener(OnFinalize);
            lifecycle.UnregisterListener(OnReady);
            lifecycle.UnregisterListener(OnDraw);
            throw;
        }
    }

    // The options panel can publish immediately. Only the framework update
    // owns native placement, even if the setting changes during a draw.
    internal void PublishPreference()
    {
        if (disposed) return;
        MinimapLayerLink.Publish(Preferences.Current.MinimapOrder switch
        {
            MinimapLayer.Top => 3,
            MinimapLayer.Bottom => 5,
            _ => 4,
        });
    }

    private void OnReady(AddonEvent evt, AddonArgs args) => Recheck();

    private void Recheck()
    {
        drawing = default;
        submittedTail = null;
        reported = null;
        layerSample = null;
        nextLayerSample = 0;
        failures = 0;
        nextCheck = nextAudit = nextWrite = 0;
    }

    private unsafe void OnDraw(AddonEvent evt, AddonArgs args)
    {
        if (disposed || mode == MinimapLayer.Original || observed == default) return;
        var addon = (AtkUnitBase*)args.Addon.Address;
        if (addon == null) return;
        var unit = new Unit((nint)addon, addon->Id);
        drawing.Record(unit, addon->DepthLayer, addon->DrawOrderIndex, unit == observed);
    }

    private void OnFinalize(AddonEvent evt, AddonArgs args)
    {
        if (owned?.Target.Address == args.Addon.Address || carry is { Length: 10 } && carry[0] == (long)args.Addon.Address)
            Remember(null);
        observed = default;
        Recheck();
    }

    private void Update(IFramework sender)
    {
        if (disposed || sender.IsFrameworkUnloading) return;
        var requested = Preferences.Current.MinimapOrder;
        if (mode != requested)
        {
            mode = requested;
            PublishPreference();
            Recheck();
        }
        // Keep the previous frame intact. Never combine separate HUD passes.
        var frame = drawing;
        drawing = default;
        if (mode == MinimapLayer.Original && owned == null && carry == null) { Status = Native; return; }
        var now = Environment.TickCount64;
        if (now < nextCheck) return;
        nextCheck = mode == MinimapLayer.Original ? now + 200 : 0;
        try { Refresh(mode, now, frame); }
        catch (Exception ex)
        {
            nextCheck = now + 1500;
            Status = "小地图层级暂时不可用，稍后自动重试。";
            log.Warning("小地图层级调整暂停。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    private void Remember(Move? value, ushort parent = 0)
    {
        owned = value;
        carry = value != null ? PackMinimap(value, parent) : null;
        AppDomain.CurrentDomain.SetData(RestoreKey, carry);
    }

    private void Wait(string reason)
    {
        submittedTail = null;
        nextAudit = nextWrite = 0;
        failures = 0;
        Status = reason;
        if (reported == reason) return;
        reported = reason;
        log.Information("[小地图层级] {Mode}，{Reason}", mode, reason);
    }

    private unsafe void Report(string stage, string status, RaptureAtkUnitManager* manager,
        AtkUnitBase* map, uint referenceDepth = 0, ushort referenceDraw = 0)
    {
        Status = status;
        if (reported == stage) return;
        reported = stage;
        LocateMinimap(manager->DepthLayers, new((nint)map, map->Id), map->DepthLayer,
            out var source, out var position);
        log.Information("[小地图层级] {Mode} {Stage}，ID {Id}，层/绘序 {Depth}/{Draw}，列表/位置 {List}/{Index}，父/宿主 {Parent}/{Host}，参照 {RefDepth}/{RefDraw}，{Status}",
            mode, stage, map->Id, map->DepthLayer, map->DrawOrderIndex, source, position,
            map->ParentId, map->HostId, referenceDepth, referenceDraw, status);
    }

    // SetAddonDepthLayerAndOrder rejects a move within the current layer on CN.
    // Record the intermediate location as well, in case the HUD is rebuilt.
    private unsafe bool LeaveLayer(RaptureAtkUnitManager* manager, AtkUnitBase* addon, Move snapshot,
        int index, uint depth, bool top, out uint temporary)
    {
        var layers = manager->DepthLayers;
        var adjacent = index + (top ? -1 : 1);
        temporary = top ? depth - 1 : depth + 1;
        if ((uint)adjacent >= layers.Length || layers[adjacent].Count >= layers[adjacent].Entries.Length ||
            AtkUnitManager.MemberFunctionPointers.SetAddonDepthLayer == null || observed != snapshot.Target ||
            !manager->SetAddonDepthLayer(snapshot.Target.Id, temporary) || observed != snapshot.Target) return false;
        Remember(snapshot with { DestinationDepth = temporary }, addon->ParentId);
        return true;
    }

    private unsafe void Refresh(MinimapLayer requested, long now, MinimapFrame frame = default)
    {
        if (!client.IsLoggedIn)
        {
            if (owned != null || carry != null) Remember(null);
            observed = default;
            Wait("等待角色登录。");
            return;
        }
        var ui = RaptureAtkModule.Instance();
        if (ui == null || !ui->IsHudInitialized) { Wait("等待游戏界面就绪。"); return; }
        var manager = &ui->RaptureAtkUnitManager;
        if (manager->IsEditingHudLayout || manager->IsUiFading)
        {
            Wait("编辑界面或转场期间暂停调整。");
            return;
        }
        var map = gameGui.GetAddonByName(Name);
        var addon = (AtkUnitBase*)map.Address;
        if (map.IsNull || !map.IsReady || map.Id == 0 || !addon->Name.StartsWith("_NaviMap\0"u8))
        {
            Wait("等待原生小地图就绪。");
            return;
        }
        var target = new Unit(map.Address, map.Id);
        if (observed != target || observedParent != addon->ParentId)
        {
            // A setup event can precede list registration. Keep the saved
            // restore position until the live unit has settled into one list.
            if (!LocateMinimap(manager->DepthLayers, target, addon->DepthLayer, out var source, out _) ||
                !JobGaugeOrder.TryBackLayer(source, addon->DepthLayer, out _))
            { Wait("等待原生小地图加入界面列表。"); return; }
            observed = target;
            observedParent = addon->ParentId;
            Recheck();
            frame = default;
            var previous = ResumeMinimap(manager->DepthLayers, target, addon->DepthLayer, addon->ParentId, carry,
                firstMap && requested != MinimapLayer.Original);
            firstMap = false;
            if (previous != null)
            {
                log.Information("[小地图层级] {Origin}，当前层 {Layer}，原始层 {Original}。",
                    carry == null ? "接续旧版残留层级，保留原生层，不猜测邻居" : "接续同一小地图的还原位置",
                    addon->DepthLayer, previous.OriginalPlace.Layer);
                Remember(previous, addon->ParentId);
            }
            else if (owned != null || carry != null) Remember(null);
        }
        if (owned != null && addon->DepthLayer != owned.DestinationDepth && requested == MinimapLayer.Original) Remember(null);
        if (requested == MinimapLayer.Original)
        {
            if (owned == null) { Status = Native; return; }
            if (!MinimapRestore(manager->DepthLayers, owned, out var prior, out var aligned))
            {
                Report("待还原", "等待恢复小地图原有的层级和邻居。", manager, addon);
                return;
            }
            if (!aligned && owned.DestinationDepth == prior.Layer &&
                (AtkUnitManager.MemberFunctionPointers.SetAddonDepthLayerAndOrder == null ||
                 !LeaveLayer(manager, addon, owned, owned.OriginalLayerIndex, prior.Layer, false, out _) ||
                 owned == null || !MinimapRestore(manager->DepthLayers, owned, out prior)))
            {
                Report("待还原", "等待恢复小地图原有的同层位置。", manager, addon);
                return;
            }
            var restored = aligned || AtkUnitManager.MemberFunctionPointers.SetAddonDepthLayerAndOrder != null &&
                manager->SetAddonDepthLayerAndOrder(addon, prior.Layer, prior.Before.Id, prior.After.Id);
            if (!restored && observed == target && owned is { } current && current.DestinationDepth != prior.Layer &&
                AtkUnitManager.MemberFunctionPointers.SetAddonDepthLayer != null &&
                MinimapRestore(manager->DepthLayers, current, out _))
                restored = manager->SetAddonDepthLayer(target.Id, prior.Layer);
            if (observed != target) return;
            if (restored)
            {
                Remember(null);
                Report("还原", Native, manager, addon);
            }
            else Report("待还原", "等待恢复小地图原有的层级和邻居。", manager, addon);
            return;
        }

        if (gameGui.GameUiHidden || !map.IsVisible || !MinimapShown(addon))
        { Wait("等待原生小地图显示。"); return; }
        bool top = requested == MinimapLayer.Top;
        var depth = addon->DepthLayer;
        if (!top && now >= nextLayerSample)
        {
            nextLayerSample = now + 5000;
            var sample = MinimapLayerSample(manager->DepthLayers);
            if (sample != layerSample)
                log.Information("[小地图层级] 置底实测（层/列表/位置）{Sample}", sample);
            layerSample = sample;
        }
        var changing = (manager->Flags & AtkUnitManagerFlags.UnitListsChanged) != 0;
        // Both endpoints are checked every frame. The diagnostic scan is
        // independent of positioning and never triggers an extra write.
        if (top || submittedTail?.Matches(manager->DepthLayers, target, depth) != true) submittedTail = null;
        if (now < nextAudit && (submittedTail != null || AtMinimapEndpoint(manager->DepthLayers, target, depth, top))) return;
        if (reported == null) Report("初始", "核对当前顺序。", manager, addon);
        if (!MinimapPlacement(manager->DepthLayers, target, depth, top, out var move,
            out var destination, out var placed))
        {
            submittedTail = null;
            Report("未定位", "小地图所在的原生列表暂时无法调整。", manager, addon);
            return;
        }
        // The first check is on a later tick. Revalidate every sibling between
        // full audits, and never bypass an explicit field-label anchor.
        if (submittedTail != null && !placed && destination.Layer == DepthThree && destination.After == default)
        {
            failures = 0;
            nextWrite = 0;
            nextAudit = now + 500;
            Status = "原生第 3 层，游戏保留在位置 1。列表变化时重新核对。";
            if (reported != Status) log.Information("[小地图层级] {Status}", Status);
            reported = Status;
            return;
        }
        submittedTail = null;
        if (placed)
        {
            failures = 0;
            nextWrite = 0;
            var endpoint = top ? "置顶" : "置底";
            var slot = top ? "首位" : destination.After.Id != 0 ? "，位于场地文字上方" : "末位";
            nextAudit = now + (changing || !frame.HasMap(target, depth) ? 100 : 500);
            var stage = endpoint + "位置已核对";
            var audit = InspectIndices(manager->DepthLayers, addon);
            var callbacks = changing ? "列表刷新中" : !frame.HasMap(target, depth) ? "等待小地图回调" :
                !frame.HasReference ? "仅小地图回调" : frame.AfterHud(target, depth) switch
                {
                    true => "小地图回调较晚",
                    false => "小地图回调较早",
                    _ => "回调交错",
                };
            Status = $"原生第 {depth} 层{slot}。{callbacks}。绘制索引较大 {audit.Later}，较小 {audit.Earlier}，未知 {audit.Unknown}。";
            if (stage != reported) Report(stage, Status, manager, addon, frame.ReferenceDepth, frame.ReferenceDraw);
            return;
        }
        // Recheck on the next tick even when further writes are rate-limited.
        if (now < nextWrite) return;
        nextAudit = 0;
        var snapshot = owned == null ? move : owned with { DestinationDepth = destination.Layer };
        var canMove = AtkUnitManager.MemberFunctionPointers.SetAddonDepthLayer != null;
        var canPlace = AtkUnitManager.MemberFunctionPointers.SetAddonDepthLayerAndOrder != null;
        var byId = depth != destination.Layer && canMove &&
            (destination.Before.Id == 0 && destination.After.Id == 0 && failures == 0 || failures == 1 || !canPlace);
        var accepted = byId ? manager->SetAddonDepthLayer(target.Id, destination.Layer) :
            canPlace && manager->SetAddonDepthLayerAndOrder(addon, destination.Layer, destination.Before.Id, destination.After.Id);
        // The CN client can reject same-layer changes. Reinsert only the
        // minimap, via its adjacent list, before this framework update ends.
        // Re-read both lists after changing layers; never reuse a stale peer.
        if (depth == destination.Layer && (!accepted || failures != 0) &&
            canMove && canPlace && observed == target &&
            MinimapPlacement(manager->DepthLayers, target, depth, top, out var currentMove, out _, out var settled) && !settled)
        {
            var layers = manager->DepthLayers;
            if (LeaveLayer(manager, addon, snapshot, currentMove.OriginalLayerIndex, depth, top, out var temporary))
            {
                accepted = MinimapPlacement(layers, target, temporary, top,
                    out _, out var fresh, out _) && fresh.Layer == depth &&
                    manager->SetAddonDepthLayerAndOrder(addon, depth, fresh.Before.Id, fresh.After.Id);
                if (accepted) destination = fresh;
            }
        }
        if (accepted && observed == target)
        {
            Remember(snapshot, addon->ParentId);
            if (!top && !byId) submittedTail = MinimapTail.AfterSubmission(manager->DepthLayers, target, destination);
        }
        failures = Math.Min(failures + 1, 3);
        nextWrite = failures >= 3 ? now + 150 : 0;
        if (observed == target)
            Report((byId ? "跨层" : "按邻居排序") + (accepted ? "已提交" : "被拒绝"),
                accepted ? $"等待核对第 {destination.Layer} 层的实际位置。" : "游戏暂未接受调整，将重新核对。", manager, addon);
    }

    private void Restore()
    {
        if (carry == null || framework.IsFrameworkUnloading ||
            !ReferenceEquals(carry, AppDomain.CurrentDomain.GetData(RestoreKey))) return;
        try { Refresh(MinimapLayer.Original, Environment.TickCount64); }
        catch (Exception ex) { log.Warning("小地图顺序恢复失败。{Error}", DiagnosticPrivacy.Error(ex)); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        MinimapLayerLink.Clear();
        framework.Update -= Update;
        try
        {
            lifecycle.UnregisterListener(OnFinalize);
            lifecycle.UnregisterListener(OnReady);
            lifecycle.UnregisterListener(OnDraw);
        }
        finally
        {
            if (framework.IsInFrameworkUpdateThread) Restore();
            else if (!framework.IsFrameworkUnloading && carry != null) _ = framework.RunOnFrameworkThread(Restore);
        }
    }
}
