using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using Gearsets = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule;

namespace LocalToolkit;

// Observe ordinary native clicks. No callbacks, input hooks or events are added to CharacterClass.
internal sealed unsafe partial class CharacterGearsetModule : IDisposable
{
    private readonly IUiBuilder ui;
    private readonly ToolboxPreferences preferences;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly IPluginLog log;
    private readonly IDataManager data;
    private readonly IGameGui gui;
    private bool disposed, failed;
    private long lastFreeDraw, pressedAt;
    private Click? pressed;
    internal string Status { get; private set; } = "在角色的职业等级页左键点击职业可切换套装。";

    // The previous switch can finish between down and up. Job is not part of row identity.
    private readonly record struct Click(ulong Owner, uint Territory, nint Page, ushort Id, int Tab,
        nint Row, nint Hit, string Name);
    internal bool Pressing => pressed.HasValue;

    internal CharacterGearsetModule(IUiBuilder ui, ToolboxPreferences preferences, IFramework framework,
        IClientState client, ICondition condition, IObjectTable objects, IPluginLog log, IDataManager data,
        IGameGui gui)
    {
        this.ui = ui;
        this.preferences = preferences;
        this.framework = framework;
        this.client = client;
        this.condition = condition;
        this.objects = objects;
        this.log = log;
        this.data = data;
        this.gui = gui;
        ui.Draw += Capture;
        try { framework.Update += Update; }
        catch { ui.Draw -= Capture; throw; }
        log.Information("[点击切职] 职业等级页已就绪，开启 {Enabled}。", preferences.Current.ClickClassGearset);
    }

    private bool drawHeld, wasHeld;
    private uint drawRelease, releaseAtPress;

    // Draw is the only place that reads ImGui. The game can consume the
    // release flag before Update. Stamp releases, don't reuse a previous click.
    private void Capture()
    {
        if (disposed || failed || !preferences.Current.ClickClassGearset) return;
        if (ImGui.GetIO().WantCaptureMouse)
        {
            lastFreeDraw = 0;
            pressed = null;
            return;
        }
        lastFreeDraw = Environment.TickCount64;
        drawHeld = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left)) ++drawRelease;
        if (!buttonUnavailable)
        {
            try { DrawRowButton(); }
            catch (Exception error)
            {
                buttonUnavailable = true;
                log.Warning("[点击切职] 本次加载已停用按钮外观，仍可点击职业行。{Error}", DiagnosticPrivacy.Error(error));
            }
        }
    }

    internal static int ReleaseSource(bool nativeUp, bool drawUp, bool wasHeld, bool held, bool drawHeld,
        bool sameRow, bool blocked, long elapsed)
    {
        if (!sameRow || blocked || elapsed is < 0 or > 1500) return -1;
        if (nativeUp) return 1;
        if (held) return 0;
        if (drawUp) return 2;
        if (wasHeld && !drawHeld) return 3;
        return 0;
    }

    private void Update(IFramework _)
    {
        if (disposed || failed || framework.IsFrameworkUnloading) return;
        try
        {
            var now = Environment.TickCount64;
            if (!preferences.Current.ClickClassGearset || !client.IsLoggedIn || lastFreeDraw == 0 || now - lastFreeDraw > 250)
            {
                pressed = null;
                return;
            }
            var input = UIInputData.Instance();
            var game = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
            if (input == null || game == null || !game->CursorInputs.IsGameWindowFocused)
            {
                pressed = null;
                return;
            }
            ref var raw = ref game->CursorInputs;
            ref var cursor = ref input->CursorInputs;
            const MouseButtonFlags left = MouseButtonFlags.LBUTTON;
            var downs = raw.MouseButtonPressedFlags | cursor.MouseButtonPressedFlags;
            var down = (downs & left) != 0;
            if (!down && pressed == null) return;
            var up = ((raw.MouseButtonReleasedFlags | cursor.MouseButtonReleasedFlags) & left) != 0;
            var buttons = raw.MouseButtonHeldFlags | cursor.MouseButtonHeldFlags;
            var held = (buttons & left) != 0;
            var other = ((buttons | downs) & ~left) != 0;
            if (down)
            {
                pressed = null;
                if (other || Resolve(raw.PositionX, raw.PositionY) is not { } initial) return;
                pressed = initial;
                pressedAt = now;
                wasHeld = held;
                releaseAtPress = drawRelease;
                // A very short click may arrive in one sample. Do not combine
                // an old release on one input stream with a new press on the other.
                if (held || !up || ((raw.MouseButtonPressedFlags & raw.MouseButtonReleasedFlags |
                    cursor.MouseButtonPressedFlags & cursor.MouseButtonReleasedFlags) & left) == 0) return;
            }

            if (pressed is not { } first) return;
            var same = Resolve(raw.PositionX, raw.PositionY, first) == first;
            var source = ReleaseSource(up, drawRelease != releaseAtPress, wasHeld, held, drawHeld,
                same, other, now - pressedAt);
            if (source == 0)
            {
                wasHeld |= held || drawHeld;
                return;
            }
            pressed = null;
            if (source < 0)
            {
                log.Debug("[点击切职] 取消，同行 {Same} 其他按键 {Other} 已按住 {Held}。", same, other, wasHeld);
                return;
            }
            // Revalidate the text as well as the native instance at release.
            if (Resolve(raw.PositionX, raw.PositionY) != first) return;
            Equip(first);
            log.Information("[点击切职] {Source}，{Status}", source switch
                { 1 => "游戏松开", 2 => "界面松开", _ => "按住结束" }, Status);
        }
        catch (Exception ex)
        {
            pressed = null;
            failed = true;
            Status = "职业页换装已暂停，请查看卫月日志。";
            log.Warning("[职业页换装] 已暂停。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    private AtkCollisionNode* HitTest(int x, int y, out AddonCharacterClass* page)
    {
        page = null;
        if (x is < 0 or > short.MaxValue || y is < 0 or > short.MaxValue) return null;
        page = (AddonCharacterClass*)gui.GetAddonByName("CharacterClass").Address;
        if (page == null || !page->IsVisible || !page->IsReady || gui.GameUiHidden) return null;
        var parent = (AtkUnitBase*)gui.GetAddonByName("Character").Address;
        var stage = AtkStage.Instance();
        var manager = stage == null ? null : stage->RaptureAtkUnitManager;
        var inventoryMenu = AgentInventoryContext.Instance();
        var module = RaptureAtkModule.Instance();
        if (manager == null || manager->VirtualTable == null || manager->VirtualTable->GetAddonCollision == null ||
            module == null || !module->EnableUiInput || stage->AtkCollisionManager == null ||
            manager->IsEditingHudLayout || manager->IsUiFading || !stage->CanDispatchEvents || stage->DragDropManager.IsDragging ||
            inventoryMenu == null || inventoryMenu->BlockingAddonId != 0 ||
            stage->Filter.NumActiveFilters != 0 || stage->Filter.NumActiveSystemFilters != 0 ||
            stage->Filter.NumActiveScreenFrames != 0 || stage->Filter.AdditionalFilterAddonId != 0 ||
            AtkStage.FilterStruct.MemberFunctionPointers.CanAddonReceiveInput == null ||
            !Available(stage, parent) || !Available(stage, &page->AtkUnitBase)) return null;
        AddonCollision hit = default;
        manager->GetAddonCollision(&hit, (short)x, (short)y);
        return hit.UnitBase == &page->AtkUnitBase || hit.UnitBase == parent ? hit.CollisionNode : null;
    }

    private Click? Resolve(int x, int y, Click? expected = null)
    {
        var hit = HitTest(x, y, out var page);
        if (hit == null) return null;
        // The live hit test already respects the topmost native window. Its
        // cached hover node can be empty on MouseUp or from the last frame.
        if (expected is { } key)
            return key.Page == (nint)page && key.Id == page->Id && key.Tab == page->TabIndex &&
                key.Hit == (nint)hit && key.Territory == client.TerritoryType &&
                objects.LocalPlayer?.GameObjectId == key.Owner && !CharacterBusy() ? key : null;
        var component = FindRow(page, hit);
        if (component == null || AtkComponentBase.MemberFunctionPointers.GetTextNodeById == null) return null;
        var text = component->GetTextNodeById(3);
        if (text == null || !text->IsVisible()) return null;
        var name = new ReadOnlySeStringSpan(text->NodeText.AsSpan()).ExtractText(useSoftHyphen: false).Trim();
        if (name.Length == 0 || objects.LocalPlayer is not { IsDead: false } player ||
            player.GameObjectId == 0 || client.TerritoryType == 0 || CharacterBusy()) return null;
        return new(player.GameObjectId, client.TerritoryType, (nint)page, page->Id,
            page->TabIndex, (nint)component, (nint)hit, name);
    }

    private ClassJob? FindJob(string name)
    {
        ClassJob? match = null;
        foreach (var job in data.GetExcelSheet<ClassJob>())
        {
            if (job.RowId is 0 or > byte.MaxValue || job.ExpArrayIndex < 0 ||
                job.Name.ExtractText(useSoftHyphen: false) != name) continue;
            if (match != null) return null;
            match = job;
        }
        return match;
    }

    private static bool Available(AtkStage* stage, AtkUnitBase* unit) =>
        unit != null && unit->IsReady && unit->IsVisible && unit->Alpha != 0 && unit->RootNode != null &&
        unit->UiFlagsHideCount == 0 && unit->NumBlockingAddons == 0 && unit->VirtualTable != null &&
        unit->VirtualTable->ShouldIgnoreInputs != null && !unit->ShouldIgnoreInputs() &&
        stage->Filter.CanAddonReceiveInput(unit);

    // CN ui/uld/characterclass.uld: the 26 custom rows and 8 crafting buttons both use
    // text node 3. Each component has its own Hit node, including when rows move or resize.
    private static AtkComponentBase* FindRow(AddonCharacterClass* page, AtkCollisionNode* hit)
    {
        if (AtkComponentBase.MemberFunctionPointers.GetNodeById == null) return null;
        foreach (var entry in page->ClassComponents)
        {
            var row = entry.Value;
            if (row == null || row->OwnerNode == null || row->OwnerNode->Component != row) continue;
            var id = hit->NodeId;
            if (id is 8 or 12 && row->GetNodeById(id) == (AtkResNode*)hit &&
                row->OwnerNode->IsVisible()) return row;
        }
        return null;
    }

    private bool CharacterBusy() =>
        !client.IsLoggedIn || client.IsPvP || client.IsGPosing || preferences.WaitForPreparation ||
        condition[ConditionFlag.InCombat] || condition[ConditionFlag.LoggingOut] || condition[ConditionFlag.BetweenAreas] ||
        condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.Occupied30] || condition[ConditionFlag.Occupied33] ||
        condition[ConditionFlag.Occupied38] || condition[ConditionFlag.OccupiedSummoningBell] ||
        condition[ConditionFlag.EditingPortrait] || condition[ConditionFlag.Performing] ||
        condition[ConditionFlag.Mounting] || condition[ConditionFlag.Mounting71] || condition[ConditionFlag.RolePlaying] ||
        AutoGearsetModule.Busy(condition);

    private void Equip(Click row)
    {
        if (FindJob(row.Name) is not { } job)
        {
            Status = "无法核对该行的职业，未切换套装。";
            return;
        }
        var player = PlayerState.Instance();
        var sets = Gearsets.Instance();
        var inv = InventoryManager.Instance();
        if (player == null || !player->IsLoaded || player->ContentId == 0 ||
            sets == null || sets->CharacterContentId != player->ContentId ||
            inv == null || inv->TradeIsSyncPending ||
            Gearsets.MemberFunctionPointers.GetGearset == null || Gearsets.MemberFunctionPointers.IsValidGearset == null ||
            Gearsets.MemberFunctionPointers.EquipGearset == null)
        {
            Status = $"角色、背包或套装尚未就绪，未切换到{row.Name}。";
            return;
        }
        var best = AutoGearsetModule.ChooseSaved(sets, (byte)job.RowId, job.ItemSoulCrystal.RowId);
        if (best < 0)
        {
            Status = $"未找到登记完整的{row.Name}套装，请检查套装列表。";
            return;
        }
        if (disposed || !preferences.Current.ClickClassGearset || CharacterBusy())
        { Status = "当前状态不允许换装。"; return; }
        var result = sets->EquipGearset(best, 0);
        Status = result == 0
            ? $"游戏已受理{row.Name}套装 {best + 1} 的换装请求。"
            : $"游戏未允许切换到{row.Name}套装 {best + 1}（返回 {result}）。";
    }

    public void Dispose()
    {
        disposed = true;
        pressed = null;
        framework.Update -= Update;
        ui.Draw -= Capture;
    }
}
