using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Config;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Data.Files;

namespace LocalToolkit;

internal sealed unsafe class DutyFinderBar(IGameGui gui, ICondition condition, IPluginLog log, IGameConfig gameConfig,
    IDataManager data, ITextureProvider textures) : IDisposable
{
    // ContentsFinderSetting uses fixed indexes. ContentsFinder itself packs only
    // active icons into the first N buttons, so a button number isn't a setting.
    private const string Settings = "ContentsFinderSetting";
    private const int Unrestricted = 1, LevelSync = 2, Loot = 7;
    private static readonly (string Name, int Icon)[] Slots =
    [
        ("中途参战", 60644), ("解除限制", 60641), ("等级同步", 60649), ("最低品级", 60642),
        ("超越之力无效化", 60647), ("自由探索", 60648), ("限制“随机任务：练级迷宫”的随机目标", 60640),
        ("分配方式", 60645), ("队长分配", 60646)
    ];
    private static readonly string[] LootNames = ["通常", "仅限贪婪", "队长分配"];
    private readonly IDalamudTextureWrap?[] color = new IDalamudTextureWrap?[Slots.Length];
    private readonly IDalamudTextureWrap?[] gray = new IDalamudTextureWrap?[Loot + 1];
    private nint hidden;
    private bool imagesUnavailable, logged;
    private Request? pending;
    private readonly record struct Request(uint Owner, uint Dialog, int Slot, int Previous, long Started);

    internal void Draw(AddonContentsFinder* addon)
    {
        if (pending != null) FinishChange(addon);
        var state = ContentsFinder.Instance();
        var row = addon->GetNodeById(6);
        var banner = row == null ? null : row->ParentNode;
        var gear = addon->GetNodeById(5);
        if (state == null || gui.GameUiHidden || banner == null || banner->NodeId != 4 || !banner->IsVisible() ||
            gear == null || gear->ParentNode != banner || (ushort)gear->Type != 1013 || !gear->IsVisible() ||
            (ushort)row->Type != 1 || row->Width != 248 || row->Height != 24 || !LoadIcons())
        {
            Reveal(row);
            return;
        }

        // Node 6 can be hidden. Use its visible parent's transform, including when
        // the client moves or rescales the window while all slots are inactive.
        var scale = new Vector2(banner->Transform.M11, banner->Transform.M22);
        var origin = new Vector2(banner->ScreenX, banner->ScreenY) + scale * new Vector2(row->X, row->Y);
        var languages = addon->GetNodeById(15);
        var step = languages != null && languages->IsVisible() ? 26 : 32;
        var size = scale * new Vector2(step * Loot + 24, 24);
        if (!(scale.X > 0 && scale.Y > 0) || !Uncovered(addon, origin, size))
        {
            Reveal(row);
            return;
        }

        var supplyKnown = gameConfig.TryGet(UiConfigOption.ContentsFinderSupplyEnable, out uint supply);
        ReadOnlySpan<int> values =
        [
            supply == 1 ? 1 : 0, state->IsUnrestrictedParty ? 1 : 0,
            state->IsUnrestrictedParty && state->IsLevelSync ? 1 : 0, state->IsMinimalIL ? 1 : 0,
            state->IsSilenceEcho ? 1 : 0, state->IsExplorerMode ? 1 : 0,
            state->IsLimitedLevelingRoulette ? 1 : 0, (int)state->LootRules
        ];
        if (!supplyKnown || supply > 1 || (uint)values[Loot] >= LootNames.Length)
        {
            Reveal(row);
            return;
        }

        if (row->IsVisible())
        {
            hidden = (nint)row;
            row->ToggleVisibility(false);
        }
        var button = (AtkComponentButton*)((AtkComponentNode*)gear)->Component;
        var enabled = pending == null && button != null && button->IsEnabled && addon->NumBlockingAddons == 0 &&
            CanEdit(state) && gui.GetAddonByName(Settings).IsNull;
        var selected = DrawButtons(origin, size, step * scale.X, scale * 24, enabled, values);
        if (selected >= 0) BeginChange(addon, selected, values[selected]);
    }

    private static bool Uncovered(AddonContentsFinder* addon, Vector2 origin, Vector2 size)
    {
        var stage = AtkStage.Instance();
        var manager = stage == null ? null : stage->RaptureAtkUnitManager;
        if (manager == null || manager->VirtualTable == null || manager->VirtualTable->GetAddonCollision == null ||
            manager->IsUiFading || manager->IsEditingHudLayout) return false;
        var y = origin.Y + size.Y / 2;
        if (y is < 0 or > short.MaxValue) return false;
        for (int i = 0; i < 3; ++i)
        {
            var x = origin.X + size.X * (0.05f + 0.45f * i);
            if (x is < 0 or > short.MaxValue) return false;
            AddonCollision hit = default;
            manager->GetAddonCollision(&hit, (short)x, (short)y);
            if (hit.UnitBase != &addon->AtkUnitBase) return false;
        }
        return true;
    }

    private int DrawButtons(Vector2 origin, Vector2 size, float step, Vector2 edge, bool enabled, ReadOnlySpan<int> values)
    {
        var view = ImGui.GetMainViewport();
        ImGui.SetNextWindowViewport(view.ID);
        ImGui.SetNextWindowPos(Vector2.Round(view.Pos + origin), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(MathF.Ceiling(size.X), MathF.Ceiling(size.Y)), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        var visible = ImGui.Begin("###LocalToolkit.DutyFinderBar", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus |
            ImGuiWindowFlags.NoNav);
        try
        {
            if (!visible) return -1;
            ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
            var draw = ImGui.GetWindowDrawList();
            var selected = -1;
            var start = ImGui.GetWindowPos();
            for (int i = 0; i <= Loot; ++i)
            {
                var pos = start + new Vector2(MathF.Round(step * i), 0);
                var locked = i == LevelSync && values[Unrestricted] == 0;
                var active = values[i] != 0;
                var image = active ? color[i == Loot && values[i] == 2 ? Loot + 1 : i] : gray[i];
                ImGui.SetCursorScreenPos(pos);
                var pressed = ImGui.InvisibleButton(Slots[i].Name, edge);
                var hovered = ImGui.IsItemHovered();
                draw.AddImage(image!.Handle, pos, pos + edge, Vector2.Zero, Vector2.One,
                    active || hovered ? 0xffffffff : locked ? 0x9affffff : 0xd5ffffff);
                if (hovered)
                {
                    var status = i == Loot ? LootNames[values[i]] : active ? "开启" : "关闭";
                    var action = !enabled ? "当前无法更改" : locked ? "请先开启解除限制" :
                        i == Loot ? $"点击改为{LootNames[(values[i] + 1) % 3]}" : active ? "点击关闭" : "点击开启";
                    ImGui.SetTooltip($"{Slots[i].Name} · {status}\n{action}");
                    if (enabled && !locked) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                }
                if (pressed && enabled && !locked) selected = i;
            }
            if (!logged)
            {
                logged = true;
                log.Information("[任务界面优化] 已在任务搜索器顶部绘制 8 个设置图标。");
            }
            return selected;
        }
        finally
        {
            WindowMouse.Finish();
            ImGui.End();
            ImGui.PopStyleVar(3);
        }
    }

    private bool CanEdit(ContentsFinder* state) =>
        state != null && !condition[ConditionFlag.InDutyQueue] &&
        state->QueueInfo.QueueState is ContentsFinderQueueState.None or ContentsFinderQueueState.InContent;

    private static AgentInterface* SettingsAgent()
    {
        var module = AgentModule.Instance();
        return module == null ? null : module->GetAgentByInternalId(AgentId.ContentsFinderSetting);
    }

    private void BeginChange(AddonContentsFinder* addon, int slot, int previous)
    {
        var agent = SettingsAgent();
        if (agent == null || agent->IsAgentActive() || agent->GetAddonId() != 0 ||
            !gui.GetAddonByName(Settings).IsNull)
        {
            Stop(slot, "设置窗口已打开或不可用");
            return;
        }
        var owner = addon->Id;
        // CN 7.58: callback 15 is the original gear, not the duty type switch.
        // Let it create and own the dialog, including the client's enabled flags.
        addon->FireCallbackInt(15);
        var id = agent->GetAddonId();
        if (id == 0)
        {
            Stop(slot, "客户端未打开设置窗口");
            return;
        }
        pending = new(owner, id, slot, previous, Environment.TickCount64);
        FinishChange(addon);
    }

    private void FinishChange(AddonContentsFinder* addon)
    {
        if (pending is not { } request) return;
        pending = null;
        var agent = SettingsAgent();
        if (addon->Id != request.Owner || agent == null || agent->GetAddonId() != request.Dialog ||
            !CanEdit(ContentsFinder.Instance()))
        {
            Stop(request.Slot, "窗口或匹配状态已变化");
            return;
        }
        if (Environment.TickCount64 - request.Started > 1000)
        {
            Stop(request.Slot, "等待设置窗口超时");
            return;
        }
        var view = gui.GetAddonByName(Settings);
        if (view.IsNull || !view.IsReady)
        {
            pending = request;
            return;
        }
        var dialog = (AtkUnitBase*)view.Address;
        if (dialog->Id != request.Dialog || dialog->AtkValues == null || dialog->AtkValuesCount != 27 ||
            dialog->NumBlockingAddons != 0)
        {
            Stop(request.Slot, "设置窗口结构或状态不符");
            return;
        }
        // 0..3 are the language flag and loot labels. Each following setting
        // has two Ints, its current value and whether the client accepts edits.
        var pair = dialog->AtkValues + 4 + 2 * request.Slot;
        if (pair[0].Type != AtkValueType.Int || pair[0].Int != request.Previous ||
            pair[1].Type != AtkValueType.Int || pair[1].Int != 1)
        {
            Stop(request.Slot, "选项已变化或不可编辑");
            return;
        }
        var next = request.Slot == Loot ? (request.Previous + 1) % 3 : 1 - request.Previous;
        var values = stackalloc AtkValue[3];
        values[0] = new() { Type = AtkValueType.Int, Int = 1 };
        values[1] = new() { Type = AtkValueType.Int, Int = request.Slot };
        values[2] = new() { Type = AtkValueType.Int, Int = next };
        // Native changes and confirmation both pass true. The agent returns
        // false for a change (stay open), true for confirmation (close).
        dialog->FireCallback(3, values, true);
        // Reacquire after the native refresh. Never confirm a manually opened
        // dialog or schedule a second attempt if the window has changed.
        var refreshed = gui.GetAddonByName(Settings);
        if (refreshed.Address != view.Address || refreshed.Id != request.Dialog || agent->GetAddonId() != request.Dialog)
        {
            Stop(request.Slot, "设置刷新后窗口已变化");
            return;
        }
        if (!((AtkUnitBase*)refreshed.Address)->FireCallbackInt(0))
        {
            Stop(request.Slot, "客户端未接受确认");
            return;
        }
        var label = request.Slot == Loot ? LootNames[next] : next == 0 ? "关闭" : "开启";
        log.Information("[任务界面优化] 已请求将 {Option} 设为 {Value}。", Slots[request.Slot].Name, label);
    }

    private void Stop(int slot, string reason) =>
        log.Information("[任务界面优化] {Option} 未能确认，已停止本次操作。{Reason}。", Slots[slot].Name, reason);

    private bool LoadIcons()
    {
        if (imagesUnavailable) return false;
        if (color[^1] != null) return true;
        try
        {
            for (int i = 0; i < Slots.Length; ++i)
            {
                var path = $"ui/icon/060000/{Slots[i].Icon:D6}_hr1.tex";
                var file = data.GetFile<TexFile>(path) ?? throw new InvalidDataException();
                var format = RawImageSpecification.Bgra32(file.Header.Width, file.Header.Height);
                var bytes = file.ImageData;
                color[i] = textures.CreateFromRaw(format, bytes, path);
                if (i == Loot + 1) continue;
                var copy = bytes.AsSpan().ToArray();
                for (int j = 0; j < copy.Length; j += 4)
                {
                    var shade = (byte)((29 * copy[j] + 150 * copy[j + 1] + 77 * copy[j + 2]) >> 8);
                    copy[j] = copy[j + 1] = copy[j + 2] = shade;
                }
                gray[i] = textures.CreateFromRaw(format, copy, path + "/gray");
            }
            return true;
        }
        catch (Exception ex)
        {
            Dispose();
            log.Warning("[任务界面优化] 设置图标未能载入，保留原生图标。{Error}", DiagnosticPrivacy.Error(ex));
            return false;
        }
    }

    private void Reveal(AtkResNode* row)
    {
        if (row != null && hidden == (nint)row && !row->IsVisible()) row->ToggleVisibility(true);
        hidden = 0;
    }

    internal void Restore(AddonContentsFinder* addon)
    {
        if (pending is { } request) Stop(request.Slot, "已退出任务界面优化");
        pending = null;
        Reveal(addon == null || hidden == 0 ? null : addon->GetNodeById(6));
    }

    public void Dispose()
    {
        imagesUnavailable = true;
        foreach (var image in color) image?.Dispose();
        foreach (var image in gray) image?.Dispose();
        Array.Clear(color);
        Array.Clear(gray);
    }
}
