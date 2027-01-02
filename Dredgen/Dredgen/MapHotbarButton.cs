using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using static FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureHotbarModule;
using Prepare = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureHotbarModule.Delegates.PrepareSlotForRender;
using Utf8String = FFXIVClientStructs.FFXIV.Client.System.String.Utf8String;

namespace LocalToolkit;

internal sealed unsafe class MapHotbarButton : IDisposable
{
    private readonly record struct Request(bool Create, int Index, ulong Owner, long Deadline);
    private static MapHotbarButton? instance;
    private readonly IGameInteropProvider interop;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly ICondition condition;
    private readonly IPluginLog log;
    private readonly Func<bool> tactical;
    private readonly MapButtonSlots slots = new();
    private Hook<Prepare>? render;
    private Request? pending;
    private ulong owner;
    private long scanAt, retryAt;
    private string? notice;
    private bool active, disposed, blocked, sawButton, loggedButton;

    internal MapHotbarButton(IGameInteropProvider interop, IFramework framework, IClientState client,
        ICondition condition, IPluginLog log, Func<bool> tactical)
    {
        this.interop = interop;
        this.framework = framework;
        this.client = client;
        this.condition = condition;
        this.log = log;
        this.tactical = tactical;
        framework.Update += Update;
        instance = this;
    }

    // The slash command may itself come from a macro. It can only select an
    // existing entry; creating a macro always requires a deliberate UI click.
    internal bool Open()
    {
        if (disposed || blocked || owner == 0 || slots.Existing < 0) return false;
        Queue(false, slots.Existing);
        return true;
    }

    private void Queue(bool create, int index)
    {
        notice = null;
        pending = new(create, index, owner, Environment.TickCount64 + 1500);
    }

    internal static void DrawSettings()
    {
        ToolboxUi.Section("地图切换热键");
        ImGui.TextWrapped("将原生宏窗口中的「地图切换」图标拖到普通或十字热键栏。金色卷轴表示原版，交叉双剑表示 DREDGEN。");
        var button = instance;
        if (button != null)
        {
            var existing = button.slots.Existing;
            var empty = button.slots.Empty;
            if (button.blocked)
                ImGui.TextWrapped("战斗及过场结束后可打开或新建宏，已放置的切换键仍可使用。");
            else if (existing >= 0)
            {
                if (ImGui.Button("打开地图切换宏")) button.Open();
            }
            else if (button.owner != 0 && empty >= 0)
            {
                if (ImGui.Button("在个人宏空位创建并打开"))
                    button.Queue(true, empty);
            }
            else ImGui.TextWrapped(button.owner == 0 ? "登录角色后可创建宏。" : "个人宏已满。可复制命令，放入一个空白宏。");
            ToolboxHelp.Inline(ToolboxHelp.MapHotbarHelp);
            if (button.notice != null) ImGui.TextWrapped(button.notice);
        }
        if (ImGui.Button("复制地图切换命令"))
            ImGui.SetClipboardText(MapButtonSlots.Command);
        ImGui.PushID("copyMapCommand");
        try { ToolboxHelp.Inline(ToolboxHelp.MapHotbarHelp); }
        finally { ImGui.PopID(); }
        ImGui.TextWrapped("专用宏只保留一行 " + MapButtonSlots.Command + "。不需要另写图标命令。");
    }

    private void Update(IFramework _)
    {
        if (disposed || framework.IsFrameworkUnloading) return;
        var now = Environment.TickCount64;
        try
        {
            if (!client.IsLoggedIn || condition[ConditionFlag.LoggingOut] || condition[ConditionFlag.BetweenAreas] ||
                condition[ConditionFlag.BetweenAreas51])
            {
                Reset();
                return;
            }
            if (now < retryAt) return;
            blocked = condition[ConditionFlag.InCombat] || condition[ConditionFlag.OccupiedInCutSceneEvent];
            active = slots.Existing >= 0 && tactical();
            if (now < scanAt && pending == null) return;
            scanAt = now + 600;
            var hotbars = RaptureHotbarModule.Instance();
            var macros = RaptureMacroModule.Instance();
            if (hotbars == null || !hotbars->ModuleReady || macros == null)
            {
                Reset();
                return;
            }
            // Some file modules do not report the owner of a shared macro page.
            // Bind the click to this login and never retain game object pointers.
            owner = macros->CharacterContentId != 0 ? macros->CharacterContentId : hotbars->CharacterContentId;
            slots.Scan(macros);
            if (pending is { } action)
            {
                pending = null;
                Handle(macros, action, now);
                slots.Scan(macros);
            }
            if (slots.Existing < 0)
            {
                if (render?.IsEnabled == true) render.Disable();
                return;
            }
            if (render == null)
            {
                var address = RaptureHotbarModule.Addresses.PrepareSlotForRender.Value;
                if (address == 0) throw new NotSupportedException();
                render = interop.HookFromAddress<Prepare>(address, PrepareSlot);
            }
            if (!render.IsEnabled) render.Enable();
            if (sawButton && !loggedButton)
            {
                loggedButton = true;
                log.Information("[地图热键] 已向游戏热键栏输出地图状态图标。");
            }
        }
        catch (Exception error)
        {
            pending = null;
            retryAt = now + 15000;
            notice = "原生宏接口暂不可用，仍可手动复制命令。";
            log.Warning("[地图热键] 原生宏接口暂不可用。{Error}", DiagnosticPrivacy.Error(error));
        }
    }

    private void Handle(RaptureMacroModule* macros, Request request, long now)
    {
        if (request.Deadline < now || request.Owner == 0 || request.Owner != owner || request.Index < 0)
        {
            notice = "角色或宏列表已变化，请重新选择。";
            return;
        }
        var agent = AgentMacro.Instance();
        if (agent == null || AgentMacro.MemberFunctionPointers.OpenMacro == null)
            throw new NotSupportedException();
        if (agent->IsAgentActive())
        {
            notice = "请先关闭已打开的宏管理窗口，以免中断编辑。";
            return;
        }
        if (blocked)
        {
            notice = "请在战斗及过场结束后再操作。";
            return;
        }
        var index = slots.Existing;
        if (index < 0)
        {
            if (!request.Create || request.Index != slots.Empty || request.Index >= macros->Individual.Length)
            {
                notice = "宏列表已变化，未创建。请重新选择。";
                return;
            }
            index = request.Index;
            ref var macro = ref macros->Individual[index];
            if (RaptureMacroModule.Macro.MemberFunctionPointers.IsNotEmpty == null ||
                RaptureMacroModule.Macro.MemberFunctionPointers.SetIcon == null ||
                Utf8String.MemberFunctionPointers.SetString == null ||
                RaptureMacroModule.MemberFunctionPointers.SetSavePendingFlag == null)
                throw new NotSupportedException();
            if (!MapButtonSlots.Blank(ref macro) || macro.IsNotEmpty())
            {
                notice = "所选宏并非空白，未写入。";
                return;
            }
            // The target is a single empty individual macro, never a hotbar slot.
            // Use the game's normal macro editor and drag/drop path for placement.
            macro.Lines[0].SetString(MapButtonSlots.Command);
            macro.Name.SetString("地图切换");
            macro.SetIcon(MapButtonSlots.EditorIcon);
            macros->SetSavePendingFlag(true, 0);
            macros->SaveFile(false);
        }
        agent->OpenMacro((uint)(index / 100), (uint)(index % 100));
        notice = "已定位地图切换宏，请从游戏宏窗口拖到所需热键栏。";
    }

    private void PrepareSlot(RaptureHotbarModule* module, HotbarSlot* slot, HotbarUIIntermediate* output)
    {
        render!.Original(module, slot, output);
        if (!disposed && slot != null && slot->CommandType == HotbarSlotType.Macro)
            sawButton |= slots.Filter(module, slot, output, active);
    }

    private void Reset()
    {
        pending = null;
        owner = 0;
        active = false;
        blocked = false;
        notice = null;
        if (slots.Existing >= 0 || slots.Empty >= 0) slots.Clear();
        if (render?.IsEnabled == true) render.Disable();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (instance == this) instance = null;
        framework.Update -= Update;
        render?.Dispose();
    }
}
