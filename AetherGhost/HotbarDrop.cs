using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using static FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureHotbarModule;
using GameAction = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

// Called on the UI thread. Keep only value identities across frames. The game's hit
// test chooses the topmost native control. Never infer a slot from a grid or a
// cached roll-over event, which can outlive a page change or a disappearing HUD.
internal sealed unsafe class HotbarDrop(IGameGui gameGui, IClientState client, ICondition condition,
    IObjectTable objects, IDataManager data) : IDisposable
{
    private readonly record struct Session(ulong Owner, ulong Player, uint Job, uint Territory, bool Pvp);
    private readonly record struct Target(int Bar, int Slot, int Bank, bool Shared)
    {
        internal string Label => $"{(Shared ? "共享" : "")}{(Bar < 10 ? "热键栏" : "十字热键栏")}{Bar % 10 + 1} 第 {Slot + 1} 格";
    }

    private static readonly string[] Bars = ["_ActionBar", "_ActionBar01", "_ActionBar02", "_ActionBar03",
        "_ActionBar04", "_ActionBar05", "_ActionBar06", "_ActionBar07", "_ActionBar08", "_ActionBar09", "_ActionCross"];
    private const string SelectEmpty = "请移到已解锁的普通或十字热键栏空格。若空格被隐藏，可在角色设置的热键栏选项中显示空位。";
    private const string Unavailable = "暂时无法核对游戏热键栏，已取消拖放。";
    private const string Changed = "落点发生变化，请在空格出现「松开放入」后松开。";
    internal string Detail { get; private set; } = "";
    internal (Vector2 Min, Vector2 Max)? Highlight { get; private set; }
    private Session? session;
    private Target? hovered;
    private string? notice;
    private bool disposed;

    internal bool Begin()
    {
        Cancel();
        Detail = "";
        try
        {
            notice = Check(out var current, out _, out _);
            if (notice != null) return false;
            session = current;
            return true;
        }
        catch (Exception) { notice = Unavailable; return false; }
    }

    internal string? HoverText
    {
        get
        {
            if (!session.HasValue) return notice;
            hovered = null;
            Highlight = null;
            try
            {
                var error = Resolve(out _, out var target);
                if (error != null) return error;
                hovered = target;
                return $"松开放入{target.Label}";
            }
            catch (Exception) { return Unavailable; }
        }
    }

    internal void Cancel()
    {
        session = null;
        hovered = null;
        Highlight = null;
        notice = null;
    }

    public void Dispose()
    {
        disposed = true;
        Cancel();
    }

    private string? Check(out Session current, out RaptureHotbarModule* module, out AtkStage* stage)
    {
        current = default;
        module = null;
        stage = null;
        if (disposed || !client.IsLoggedIn || objects.LocalPlayer is not { } player || player.GameObjectId == 0 ||
            condition[ConditionFlag.LoggingOut] || condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
            return "请在角色登录并完成场景切换后再操作。";
        if (condition[ConditionFlag.InCombat] || condition[ConditionFlag.Mounted] || condition[ConditionFlag.RidingPillion] ||
            condition[ConditionFlag.Mounting] || condition[ConditionFlag.Mounting71] || condition[ConditionFlag.PilotingMech] ||
            condition[ConditionFlag.OperatingSiegeMachine] || condition[ConditionFlag.RolePlaying] || condition[ConditionFlag.Performing] ||
            condition[ConditionFlag.UsingChocoboTaxi] || condition[ConditionFlag.CarryingObject] ||
            condition[ConditionFlag.Crafting] || condition[ConditionFlag.OccupiedInCutSceneEvent] ||
            condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78])
            return "战斗、骑乘、过场或特殊操作期间无法放置热键。";

        stage = AtkStage.Instance();
        var units = stage == null ? null : stage->RaptureAtkUnitManager;
        if (gameGui.GameUiHidden || units == null || units->IsEditingHudLayout || units->IsUiFading ||
            (units->Flags & AtkUnitManagerFlags.UiHidden) != 0 || stage->DragDropManager.IsDragging)
            return "请先退出界面编辑，结束游戏内拖动并显示热键栏。";
        module = RaptureHotbarModule.Instance();
        var job = player.ClassJob.RowId;
        if (module == null || !module->ModuleReady || !module->DatFileLoadedSuccessfully ||
            module->CharacterContentId == 0 || job == 0 || module->ActiveHotbarClassJobId != job ||
            module->PvPHotbarsActive != client.IsPvP || RaptureHotbarModule.MemberFunctionPointers.SetAndSaveSlot == null)
            return Unavailable;
        // Also guard CanPlace, which runs before the optional creation of a
        // personal macro. Shared macro data can legitimately have owner zero.
        var macros = RaptureMacroModule.Instance();
        if (macros == null || macros->CharacterContentId != 0 && macros->CharacterContentId != module->CharacterContentId)
            return "角色的宏与热键栏尚未同步，请稍后重试。";
        current = new(module->CharacterContentId, player.GameObjectId, job, client.TerritoryType, module->PvPHotbarsActive);
        return null;
    }

    private string? Resolve(out RaptureHotbarModule* module, out Target target)
    {
        target = default;
        var error = Check(out var current, out module, out var stage);
        if (error != null || session != current)
        {
            session = null;
            return notice = error ?? "角色、职业、地图或热键栏模式已变化，请重新拖放。";
        }

        Detail = "";
        var hit = stage->AtkCollisionManager;
        if (hit == null || hit->IntersectingAddon == null || hit->IntersectingCollisionNode == null) return SelectEmpty;
        var unit = hit->IntersectingAddon;
        // Compare against the actual live addon before casting. Pet, duty, double
        // cross and expanded layouts do not have this one-to-one slot mapping.
        var name = Array.IndexOf(Bars, unit->NameString);
        if (name < 0 || gameGui.GetAddonByName(Bars[name]).Address != (nint)unit || !unit->IsReady || !unit->IsVisible ||
            unit->Alpha == 0 || unit->NumBlockingAddons != 0) return SelectEmpty;
        var bar = (AddonActionBarBase*)unit;
        var cross = name == 10;
        var index = bar->RaptureHotbarId;
        var layout = LayoutError(bar, name, out var count);
        if (layout != null)
        {
            Detail = Describe(bar, name);
            return layout;
        }

        var mouse = ImGui.GetMousePos() - ImGui.GetMainViewport().Pos;
        var slot = Match(new ReadOnlySpan<ActionBarSlot>(bar->ActionBarSlotVector.First, count),
            hit->IntersectingCollisionNode, mouse);
        if (slot < 0)
        {
            Detail = $"{Describe(bar, name)} 未命中唯一槽位";
            return SelectEmpty;
        }

        var shared = module->IsHotbarShared(index);
        var job = shared ? 0u : current.Job;
        if (current.Pvp && RaptureHotbarModule.MemberFunctionPointers.GetPvPSavedHotbarIndexForClassJobId == null)
            return Unavailable;
        var bank = current.Pvp ? module->GetPvPSavedHotbarIndexForClassJobId(job, true) : (int)job;
        target = new(index, slot, bank, shared);
        if (!Empty(module, index, slot, bank))
        {
            Detail = $"{target.Label}，保存页 {bank}";
            return $"{target.Label}已有内容或无法确认空位，不会覆盖。";
        }
        var node = hit->IntersectingCollisionNode;
        var min = ImGui.GetMainViewport().Pos + new Vector2(node->ScreenX, node->ScreenY);
        Highlight = (min, min + new Vector2(node->Width * node->Transform.M11, node->Height * node->Transform.M22));
        return null;
    }

    // The addon identity and displayed page tell us which bank is on screen.
    // SlotCount is not the length of the C++ vector. Bound the span by the
    // actual vector AND the number of game slots addressable on this bar.
    internal static string? LayoutError(AddonActionBarBase* bar, int name, out int count)
    {
        count = 0;
        if (bar == null || (uint)name >= Bars.Length) return SelectEmpty;
        if (bar->IsLocked) return "热键栏已锁定，请先在游戏中解锁。";
        var cross = name == 10;
        var index = bar->RaptureHotbarId;
        if (bar->DisplayPetBar || cross && ((AddonActionCross*)bar)->DisplayPetBarCross)
            return "当前为宠物指令栏，请切回角色热键栏。";
        if (bar->DragDropInProgress) return "游戏正在拖动热键，请先结束该操作。";
        if (cross)
        {
            var x = (AddonActionCross*)bar;
            if (index is < 10 or >= 18 || x->Selected != ActionCrossSelect.None || x->DisplayChangeSet || x->InEditMode)
                return "请退出十字热键栏的展开、切页或编辑状态。";
        }
        else if (index >= 10 || name != 0 && name != index)
            return "当前热键栏页号与显示栏不一致，请等待切页完成。";
        var expected = cross ? 16 : 12;
        if (bar->ActionBarSlotVector.First == null ||
            bar->ActionBarSlotVector.Count < expected || bar->ActionBarSlotVector.Count > 16)
            return "游戏热键栏的拖放组件未完整加载，请稍后重试。";
        count = expected;
        return null;
    }

    private static string Describe(AddonActionBarBase* bar, int name) =>
        $"{Bars[name]} 页 {bar->RaptureHotbarId} 计数 {bar->SlotCount} 组件 {bar->ActionBarSlotVector.Count} " +
        $"十字 {bar->IsCrossHotbar} 宠物 {bar->DisplayPetBar} 游戏拖动 {bar->DragDropInProgress}";

    // Validate the real UI layout without moving the cursor, routing input,
    // creating macros or calling the write path. Log counts, never slot contents.
    internal bool Inspect(IPluginLog log)
    {
        if (gameGui.GameUiHidden || objects.LocalPlayer is not { } player) return false;
        var module = RaptureHotbarModule.Instance();
        if (module == null || !module->ModuleReady || !module->DatFileLoadedSuccessfully ||
            module->ActiveHotbarClassJobId != player.ClassJob.RowId || module->PvPHotbarsActive != client.IsPvP)
            return false;
        var reports = new List<string>();
        for (var name = 0; name < Bars.Length; ++name)
        {
            var bar = (AddonActionBarBase*)gameGui.GetAddonByName(Bars[name]).Address;
            if (bar == null || !bar->IsReady || !bar->IsVisible || bar->Alpha == 0) continue;
            var error = LayoutError(bar, name, out var count);
            var matched = 0;
            var empty = 0;
            if (count > 0 && bar->CollisionNodeList != null && bar->CollisionNodeListCount <= 128)
            {
                var slots = new ReadOnlySpan<ActionBarSlot>(bar->ActionBarSlotVector.First, count);
                var index = bar->RaptureHotbarId;
                var job = module->IsHotbarShared(index) ? 0u : player.ClassJob.RowId;
                var bank = module->PvPHotbarsActive ? module->GetPvPSavedHotbarIndexForClassJobId(job, true) : (int)job;
                for (var i = 0; i < count; ++i)
                    if (Empty(module, index, i, bank)) empty |= 1 << i;
                for (var i = 0; i < bar->CollisionNodeListCount; ++i)
                {
                    var node = bar->CollisionNodeList[i];
                    if (node == null || node->Type != NodeType.Collision) continue;
                    var center = new Vector2(node->ScreenX + node->Width * node->Transform.M11 * .5f,
                        node->ScreenY + node->Height * node->Transform.M22 * .5f);
                    var slot = Match(slots, (AtkCollisionNode*)node, center);
                    if (slot >= 0) matched |= 1 << slot;
                }
            }
            var verified = BitOperations.PopCount((uint)(matched & empty));
            var mapped = BitOperations.PopCount((uint)matched);
            var total = BitOperations.PopCount((uint)empty);
            reports.Add($"{Describe(bar, name)} 命中 {mapped}/{count} 空位 {verified}/{total} {error}");
        }
        if (reports.Count == 0) return false;
        log.Information("[热键栏] 只读核对 {Bars}", string.Join("；", reports));
        return true;
    }

    internal static int Match(ReadOnlySpan<ActionBarSlot> slots, AtkCollisionNode* hit, Vector2 mouse)
    {
        if (hit == null) return -1;
        // The game may have hit-tested an earlier mouse sample. Require the
        // release point to still be on that exact collision node.
        var transform = hit->Transform;
        var x = mouse.X - hit->ScreenX;
        var y = mouse.Y - hit->ScreenY;
        if (!(x >= 0 && y >= 0 && x < hit->Width * transform.M11 && y < hit->Height * transform.M22 &&
              MathF.Abs(transform.M12) < .001f && MathF.Abs(transform.M21) < .001f)) return -1;
        var found = -1;
        for (var i = 0; i < slots.Length; ++i)
        {
            var component = slots[i].ComponentDragDrop;
            if (component == null) continue;
            var linked = hit->LinkedComponent == (AtkComponentBase*)component;
            var parent = hit->ParentNode;
            for (var depth = 0; !linked && parent != null && depth < 8; ++depth, parent = parent->ParentNode)
                linked = parent == (AtkResNode*)component->OwnerNode;
            if (!linked) continue;
            if (found >= 0) return -1;
            found = i;
        }
        return found;
    }

    internal static bool Empty(RaptureHotbarModule* module, int bar, int slot, int bank)
    {
        if (module == null || !module->ModuleReady || (uint)bar >= 18 ||
            (uint)slot >= (bar < 10 ? 12u : 16u) || (uint)bank >= module->SavedHotbars.Length) return false;
        ref var live = ref module->Hotbars[bar].Slots[slot];
        ref var saved = ref module->SavedHotbars[bank].Hotbars[bar].Slots[slot];
        // A zero command ID on its own does not prove an empty slot (macro #0).
        return !live.UsesGeneralDragDropType && live.CommandType == HotbarSlotType.Empty && live.CommandId == 0 &&
            saved.CommandType == HotbarSlotType.Empty && saved.CommandId == 0;
    }

    internal bool CanPlace(out string reason)
    {
        try
        {
            reason = Validate(out _, out _) ?? string.Empty;
            return reason.Length == 0;
        }
        catch (Exception) { reason = Unavailable; return false; }
    }

    private string? Validate(out RaptureHotbarModule* module, out Target target)
    {
        module = null;
        target = default;
        if (!session.HasValue) return notice ?? Changed;
        return Resolve(out module, out target) ?? (hovered != target ? Changed : null);
    }

    internal string Place(HotbarSlotType type, uint id)
    {
        try
        {
            if (session is not { } source) return notice ?? Changed;
            if (type == HotbarSlotType.Macro)
            {
                var page = id >> 8;
                var index = (int)(id & 255u);
                var macros = RaptureMacroModule.Instance();
                var editor = AgentMacro.Instance();
                if (page > 1 || index >= 100 || macros == null ||
                    macros->CharacterContentId != 0 && macros->CharacterContentId != source.Owner ||
                    editor == null || editor->IsAgentActive()) return "请退出宏编辑并核对宏页及编号。";
                var entries = page == 0 ? macros->Individual : macros->Shared;
                if (entries[index].Lines[0].Length <= 0) return "宏为空，请重新选择。";
            }
            else if (type != HotbarSlotType.Action || id == 0 ||
                     data.GetExcelSheet<GameAction>().GetRowOrDefault(id) is not { IsPlayerAction: true, Icon: > 0 } action ||
                     action.IsPvP != source.Pvp || action.ClassJobCategory.RowId == 0 ||
                     !Includes(action.ClassJobCategory.Value, source.Job))
                return "该技能不适用于当前职业或热键栏模式。";

            var error = Validate(out var module, out var target);
            if (error != null) return error;
            // Sole write, after all validation. SetAndSaveSlot resolves the active
            // shared or job bank. Do not manipulate keybinds or reload whole bars.
            module->SetAndSaveSlot((uint)target.Bar, (uint)target.Slot, type, id, false, source.Pvp);
            ref var live = ref module->Hotbars[target.Bar].Slots[target.Slot];
            ref var saved = ref module->SavedHotbars[target.Bank].Hotbars[target.Bar].Slots[target.Slot];
            return live.CommandType == type && live.CommandId == id && saved.CommandType == type && saved.CommandId == id
                ? $"已放入{target.Label}。" : $"已请求放入{target.Label}，尚未确认保存，请核对游戏热键栏。";
        }
        catch (Exception) { return "热键栏操作未能确认，请核对游戏中的栏位。"; }
        finally { Cancel(); }
    }

    private static bool Includes(Lumina.Excel.Sheets.ClassJobCategory c, uint job) => job switch
    {
        1 => c.GLA, 2 => c.PGL, 3 => c.MRD, 4 => c.LNC, 5 => c.ARC, 6 => c.CNJ, 7 => c.THM,
        19 => c.PLD, 20 => c.MNK, 21 => c.WAR, 22 => c.DRG, 23 => c.BRD, 24 => c.WHM,
        25 => c.BLM, 26 => c.ACN, 27 => c.SMN, 28 => c.SCH, 29 => c.ROG, 30 => c.NIN,
        31 => c.MCH, 32 => c.DRK, 33 => c.AST, 34 => c.SAM, 35 => c.RDM, 36 => c.BLU,
        37 => c.GNB, 38 => c.DNC, 39 => c.RPR, 40 => c.SGE, 41 => c.VPR, 42 => c.PCT,
        _ => false,
    };
}
