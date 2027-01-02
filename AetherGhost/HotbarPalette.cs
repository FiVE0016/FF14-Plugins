using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Interface.Textures;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using static FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureHotbarModule;
using Utf8String = FFXIVClientStructs.FFXIV.Client.System.String.Utf8String;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

// A real game action, or a macro whose entire body is a single known command.
// No virtual action IDs or hotbar execution hooks are needed.
internal sealed unsafe class HotbarPalette : IDisposable
{
    private sealed record Item(string Label, string Command, uint Icon, uint Action = 0)
    {
        internal readonly byte[] Bytes = Encoding.UTF8.GetBytes(Command);
        internal int Macro = -1;
    }

    private sealed record Switch(string Key, string Label, uint Icon, Func<Configuration, bool> Get, Action<Configuration, bool> Set);
#if DREDGEN
    private const string Command = "/dgkey";
    private static readonly Switch[] Switches =
    [
        new("sprint", "自动冲刺", 66305, c => c.PvpAutoSprint, (c,v) => c.PvpAutoSprint = v),
        new("retreat", "撤离优先冲刺", 66306, c => c.PvpRetreatSprint, (c,v) => c.PvpRetreatSprint = v),
        new("dash", "自动位移", 66307, c => c.PvpAutoDash, (c,v) => c.PvpAutoDash = v),
        new("mount", "自动骑乘", 66308, c => c.PvpSealRockMount, (c,v) => c.PvpSealRockMount = v)
    ];
    private readonly Item[] buttons =
    [
        new("自动循环开关", "/ltpvp toggle", 66301),
        new("一键连招", "/dredgen combo", 66302),
        new("切换地图", MapButtonSlots.Command, MapButtonSlots.EditorIcon),
        new("战斗小窗", "/dredgen quick", 66303),
        new("战斗统计", "/dredgen stats", 66304),
        new("切到自动模式", "/dredgen mode auto", 66309),
        new("切到一键模式", "/dredgen mode one", 66310),
        new("切到推荐模式", "/dredgen mode hint", 66311),
        new("关闭循环模式", "/dredgen mode off", 66312),
        new("打开 DREDGEN", "/dredgen", 66313),
    ];
#else
    private const string Command = "/agkey";
    internal QuickWorldVisit? WorldVisit { get; init; }
    private readonly List<Item> worldItems = [];
    private void RefreshWorlds()
    {
        if (WorldVisit is not { Registered: true } host) return;
        var favorites = host.Favorites.ToArray();
        if (worldItems.Count == favorites.Length + 2 &&
            favorites.Select((world, i) => worldItems[i + 2].Command == WorldVisitCatalog.Command(world.Id)).All(x => x))
            return;
        worldItems.Clear();
        worldItems.Add(new(QuickWorldVisit.Title, "/agworld", 66327));
        worldItems.Add(new("回原服", "/agworld home", 66328));
        for (int i = 0; i < favorites.Length; i++)
        {
            var world = favorites[i];
            worldItems.Add(new("跨服·" + world.Name, WorldVisitCatalog.Command(world.Id), (uint)(66301 + world.Id % 28)));
        }
    }

    internal static void DrawWorlds(ToolboxPreferences prefs)
    {
        if (active == null || active.preferences != prefs || active.disposed) { ImGui.TextDisabled("热键栏尚未就绪。"); return; }
        try { active.DrawPage(true); } catch (Exception e) { active.Error(e); }
    }
    private readonly RoleActionCatalog? roles;
    private static readonly Switch[] Switches =
    [
        new("attack", "自动普攻", 66314, c => c.PveAutoAttack, (c,v) => c.PveAutoAttack = v),
        new("role", "职能技能切换", 66315, c => c.AdaptRoleActions, (c,v) => c.AdaptRoleActions = v),
        new("sheathe", "收刀暂停", 66316, c => c.PauseAutomationWhenSheathed, (c,v) => c.PauseAutomationWhenSheathed = v),
        new("sprint", "自动冲刺", 66317, c => c.AutoSprint, (c,v) => c.AutoSprint = v),
        new("stance", "进本盾姿", 66318, c => c.AutoTankStanceOnDutyEntry, (c,v) => c.AutoTankStanceOnDutyEntry = v)
    ];
    private readonly Item[] buttons =
    [
        new("打开 AETHER GHOST", "/windowfix", 66319),
        new("解除目标锁定", "/targetpriority release", 66320),
        new("锁定当前目标", "/targetpriority lock", 66321),
        new("卫月设置", "/windowfix settings", 66322),
        new("显示全部窗口", "/windowfix showall", 66323),
        new("隐藏或显示窗口", "/windowfix toggleall", 66324),
        new("插件中心", "/windowfix plugins", 66325),
        new("DREDGEN 战斗小窗", "/windowfix quick", 66326),
    ];
#endif
    private static HotbarPalette? active;
    private readonly IDalamudPluginInterface pi;
    private readonly HotbarDrop drop;
    private readonly IClientState client;
    private readonly ICondition condition;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly ITextureProvider textures;
    private readonly ICommandManager commands;
    private readonly ToolboxPreferences preferences;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly bool registered;
    private readonly Item[] toggles;
    private readonly List<Item> actions = [];
    private Item? drag;
    private long inspectAt = Environment.TickCount64 + 2500;
    private (ulong Owner, uint Job, byte Level, bool PvP) context;
    private int pageFrame, firstBlank = -1;
    private bool moved, disposed;
    private long nextScan, deadline, retryAt;
    private string? notice;

    internal HotbarPalette(IDalamudPluginInterface pi, IGameGui gameGui, IClientState client, ICondition condition,
        IObjectTable objects, IDataManager data, ITextureProvider textures, ICommandManager commands,
        ToolboxPreferences preferences, IChatGui chat, IPluginLog log
#if !DREDGEN
        , RoleActionCatalog? roles, bool flagAvailable = false
#endif
        )
    {
        this.pi = pi;
        this.client = client;
        this.condition = condition;
        this.objects = objects;
        this.data = data;
        this.textures = textures;
        this.commands = commands;
        this.preferences = preferences;
        this.chat = chat;
        this.log = log;
#if !DREDGEN
        this.roles = roles;
        if (flagAvailable) buttons = [.. buttons, new("前往旗标", "/agflag", 66310)];
#endif
        drop = new(gameGui, client, condition, objects, data);
        registered = commands.AddHandler(Command, new CommandInfo(Toggle)
            { AllowedInMacros = true, HelpMessage = "切换热键栏功能页中列出的单项设置。" });
        toggles = registered ? Switches.Select(s => new Item(s.Label, Command + " " + s.Key, s.Icon))
            .OrderBy(i => i.Label, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("zh-CN"), false)).ToArray() : [];
        sorted.AddRange(buttons);
        sorted.AddRange(toggles);
#if !DREDGEN
        sorted.Sort((a, b) => System.Globalization.CultureInfo.GetCultureInfo("zh-CN").CompareInfo.Compare(a.Label, b.Label));
#endif
        active = this;
        pi.UiBuilder.Draw += DragFrame;
        log.Information("[热键栏] 快捷键与热键栏已接入，功能 {Count} 项，单项开关命令 {Registered}。拖放仅接受空槽。",
            sorted.Count, registered);
    }

    private void Toggle(string _, string arg)
    {
        if (disposed || !client.IsLoggedIn) return;
        var toggle = Array.Find(Switches, t => t.Key.Equals(arg.Trim(), StringComparison.OrdinalIgnoreCase));
        if (toggle == null) return;
        try
        {
            preferences.Update(c => toggle.Set(c, !toggle.Get(c)));
            chat.Print($"「{toggle.Label}」已{(toggle.Get(preferences.Current) ? "开启" : "关闭")}。");
        }
        catch (Exception e) { chat.PrintError("热键设置未保存。"); log.Warning("[热键栏] {Error}", DiagnosticPrivacy.Error(e)); }
    }

    private bool Available => client.IsLoggedIn && !condition[ConditionFlag.LoggingOut] &&
        !condition[ConditionFlag.BetweenAreas] && !condition[ConditionFlag.BetweenAreas51];

    private (ulong Owner, uint Job, byte Level, bool PvP) Current()
    {
        if (!Available || objects.LocalPlayer is not { } player) return default;
        var bars = RaptureHotbarModule.Instance();
        if (bars == null || !bars->ModuleReady) return default;
        var macros = RaptureMacroModule.Instance();
        if (macros == null) return default;
        var owner = macros->CharacterContentId != 0 ? macros->CharacterContentId : bars->CharacterContentId;
        return (owner, player.ClassJob.RowId, player.Level, client.IsPvP);
    }

    internal static bool Matches(ref RaptureMacroModule.Macro macro, byte[] expected)
    {
        if (expected.Length == 0 || macro.Lines[0].Length <= 0) return false;
        var text = macro.Lines[0].AsSpan();
        while (!text.IsEmpty && text[0] is 9 or 32) text = text[1..];
        while (!text.IsEmpty && text[^1] is 9 or 32) text = text[..^1];
        if (!System.Text.Ascii.EqualsIgnoreCase(text, expected)) return false;
        for (var i = 1; i < macro.Lines.Length; ++i)
            if (macro.Lines[i].Length != 0) return false;
        return true;
    }

    internal static bool Blank(ref RaptureMacroModule.Macro macro)
    {
        if (macro.Name.Length != 0 || macro.MacroIconRowId != 0 || macro.IconId is not (0 or 66001)) return false;
        foreach (ref var line in macro.Lines) if (line.Length != 0) return false;
        return true;
    }

    private void Scan()
    {
        var macros = RaptureMacroModule.Instance();
        if (macros == null) return;
        firstBlank = -1;
#if !DREDGEN
        RefreshWorlds();
        foreach (var entry in worldItems) entry.Macro = -1;
#endif
        foreach (var entry in buttons) entry.Macro = -1;
        foreach (var entry in toggles) entry.Macro = -1;
        for (var page = 0; page < 2; ++page)
        {
            var list = page == 0 ? macros->Individual : macros->Shared;
            for (var i = 0; i < list.Length && i < 100; ++i)
            {
                ref var macro = ref list[i];
                if (macro.Lines[0].Length == 0)
                {
                    if (page == 0 && firstBlank < 0 && Blank(ref macro)) firstBlank = i;
                    continue;
                }
#if !DREDGEN
                foreach (var item in worldItems)
                    if (item.Macro == -1 && Matches(ref macro, item.Bytes)) item.Macro = (page << 8) | i;
#endif
                foreach (var item in buttons)
                    if (item.Macro == -1 && Matches(ref macro, item.Bytes)) item.Macro = (page << 8) | i;
                foreach (var item in toggles)
                    if (item.Macro == -1 && Matches(ref macro, item.Bytes)) item.Macro = (page << 8) | i;
            }
        }
        actions.Clear();
        var sheet = data.GetExcelSheet<Skill>();
        void Add(uint id)
        {
            if (id != 0 && sheet.GetRowOrDefault(id) is { IsPlayerAction: true, Icon: > 0 } row &&
                row.IsPvP == context.PvP)
                actions.Add(new(row.Name.ToString(), "", row.Icon, id));
        }
#if DREDGEN
        if (context.PvP)
            foreach (var id in new uint[] { 29057, 29054, 29056, 29711, 29055 }) Add(id);
#else
        if (!context.PvP && roles != null)
            foreach (var group in roles.Groups) Add(roles.Resolve(group.Source, context.Job, context.Level));
#endif
        actions.Sort((a,b) => System.Globalization.CultureInfo.GetCultureInfo("zh-CN").CompareInfo.Compare(a.Label, b.Label));
    }
    private int dragMacro, dragBlank;
    private bool allowCreate;
    private readonly List<Item> sorted = [];

    internal static void Draw(ToolboxPreferences prefs)
    {
        if (active == null || active.preferences != prefs || active.disposed)
        {
            ImGui.TextDisabled("游戏热键栏尚未就绪。");
            return;
        }
        try { active.DrawPage(); }
        catch (Exception e) { active.Error(e); }
    }

    private void DrawPage(bool onlyWorlds = false)
    {
        var now = Environment.TickCount64;
        if (now < retryAt) { ImGui.TextWrapped("暂时无法读取热键栏，稍后重试。"); return; }
        var current = Current();
        if (current.Owner == 0 || current.Job == 0)
        {
            Cancel();
            ImGui.TextWrapped("登录角色并等待热键栏加载后可用。");
            return;
        }
        var frame = ImGui.GetFrameCount();
        if (current != context || frame - pageFrame > 1)
        {
            Cancel();
            context = current;
            allowCreate = false;
            notice = null;
            nextScan = 0;
        }
        pageFrame = frame;
        if (now >= nextScan && drag == null)
        {
            Scan();
            nextScan = now + 700;
        }
        ImGui.TextWrapped("按住图标拖到已解锁的热键栏空格，松开放置，右键取消。已有动作不会被替换。右键点击功能图标可复制命令。");
        ImGui.Checkbox("允许拖放时新建个人宏（仅本页、仅空位）", ref allowCreate);
        ImGui.TextWrapped("优先复用只有对应命令的一行宏。没有匹配时，勾选后拖到有效空格才新建。战斗或过场期间不可放置。");
        if (notice != null) ImGui.TextColored(ToolboxUi.Accent, notice);
        if (!registered) ImGui.TextWrapped("切换命令已被占用，单项开关暂不可用。");
#if !DREDGEN
        if (worldItems.Count > 0)
        {
            ToolboxUi.Section(QuickWorldVisit.Title);
            DrawItems(worldItems);
            if (worldItems.Count == 2) ImGui.TextWrapped("收藏服务器后即可拖动该服专属按钮。");
        }
        if (onlyWorlds) return;
#endif
        ToolboxUi.Section("插件功能");
        DrawItems(sorted);
        ToolboxUi.Section("游戏技能");
#if DREDGEN
        if (!context.PvP) ImGui.TextWrapped("进入狼狱停船场等对战区域后，可直接拖动防御、净化、自愈、冲刺和军用圣灵药。");
#else
        ImGui.TextWrapped("按职业和等级显示可用的职能、复活与盾姿技能。开启职能技能自动切换后，同组技能可随职业变化。");
        if (context.PvP) ImGui.TextDisabled("请在 PvE 区域放置普通技能。");
        else if (actions.Count == 0) ImGui.TextDisabled("当前没有可用的技能组。");
#endif
        if (actions.Count != 0) DrawItems(actions);
    }

    private void DrawItems(List<Item> entries)
    {
        var em = ImGui.GetFontSize();
        var columns = Math.Clamp((int)(ImGui.GetContentRegionAvail().X / (17 * em)), 1, 4);
        if (!ImGui.BeginTable(entries == sorted ? "##functions" : entries == actions ? "##actions" : "##worlds", columns,
            ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.RowBg | ImGuiTableFlags.NoSavedSettings)) return;
        try
        {
            foreach (var item in entries)
            {
                ImGui.TableNextColumn();
                ImGui.PushID(item.Command.Length > 0 ? item.Command : item.Label);
                try
                {
                    var pos = ImGui.GetCursorScreenPos();
                    var size = new Vector2(em * 2.45f);
                    var needsMacro = item.Action == 0 && item.Macro < 0;
                    var can = !needsMacro || allowCreate && firstBlank >= 0;
                    ImGui.InvisibleButton("##drag", size);
                    var hovered = ImGui.IsItemHovered();
                    var dl = ImGui.GetWindowDrawList();
                    var icon = textures.GetFromGameIcon(new GameIconLookup(item.Icon, hiRes: true)).GetWrapOrDefault();
                    if (icon != null)
                        dl.AddImage(icon.Handle, pos, pos + size, Vector2.Zero, Vector2.One, can ? 0xffffffff : 0xaaffffff);
                    else dl.AddText(pos + size * .25f, ImGui.GetColorU32(ToolboxUi.Accent), item.Label[..1]);
                    if (hovered) dl.AddRect(pos, pos + size, ImGui.GetColorU32(ToolboxUi.Accent), 2);
                    if (drag == null && hovered)
                    {
                        var text = item.Action == 0 ? item.Command : $"技能 {item.Action}";
                        ImGui.SetTooltip(item.Label + "　" + text + (can ? "　按住左键拖动" : "　请勾选允许新建个人宏或准备专用宏"));
                        if (item.Action == 0 && ImGui.IsItemClicked(ImGuiMouseButton.Right))
                        {
                            ImGui.SetClipboardText(item.Command);
                            notice = "已复制 " + item.Command;
                        }
                        else if (ImGui.IsItemClicked())
                        {
                            if (!can) notice = firstBlank < 0 ? "个人宏无空位。请准备对应的单行专用宏。" : "请先勾选上方的「允许拖放时新建个人宏」。";
                            else if (!drop.Begin()) notice = drop.HoverText;
                            else
                            {
                                // Release only our own button so game-side hit testing can resume.
                                if (ImGui.IsItemActive()) ImGuiP.ClearActiveID();
                                notice = null;
                                moved = false;
                                drag = item;
                                dragMacro = item.Macro;
                                dragBlank = firstBlank;
                                deadline = Environment.TickCount64 + 15000;
                            }
                        }
                    }
                    ImGui.SameLine();
                    ImGui.BeginGroup();
                    try
                    {
                        ImGui.TextUnformatted(item.Label);
                        ImGui.TextDisabled(item.Action != 0 ? "直接放置" : needsMacro ?
                            firstBlank < 0 ? "宏已满" : allowCreate ? "放置时新建宏" : "需要专用宏" :
                            $"{(item.Macro >= 256 ? "共享" : "个人")}宏 {(item.Macro & 255) + 1}");
                    }
                    finally { ImGui.EndGroup(); }
                }
                finally { ImGui.PopID(); }
            }
        }
        finally { ImGui.EndTable(); }
    }

    private void DragFrame()
    {
        if (disposed) return;
        if (drag is not { } item)
        {
            // One read-only pass after login/reload, never per-frame HUD tracing.
            if (inspectAt != 0 && Environment.TickCount64 >= inspectAt)
            {
                inspectAt = Environment.TickCount64 + 5000;
                try
                {
                    if (Available && !condition[ConditionFlag.InCombat] && drop.Inspect(log)) inspectAt = 0;
                }
                catch (Exception e)
                {
                    inspectAt = 0;
                    log.Warning("[热键栏] 布局核对未完成，{Error}", DiagnosticPrivacy.Error(e));
                }
            }
            return;
        }
        try
        {
            if (ImGui.GetFrameCount() - pageFrame > 1 || Environment.TickCount64 > deadline ||
                ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsKeyPressed(ImGuiKey.Escape, false) ||
                !ImGui.IsMousePosValid() || ImGui.GetIO().AppFocusLost || Current() != context)
            {
                Cancel();
                return;
            }
            moved |= ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4);
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                if (moved)
                {
                    notice = Place(item);
                    log.Information("[热键栏] 松手 {Name}，{Result} {Detail}", item.Label, notice, drop.Detail);
                }
                Cancel();
                nextScan = 0;
                return;
            }
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) { Cancel(); return; }
            if (!moved) return;
            var target = drop.HoverText;
            var mouse = ImGui.GetMousePos();
            var em = ImGui.GetFontSize();
            var draw = ImGui.GetForegroundDrawList(ImGui.GetMainViewport());
            if (drop.Highlight is { } rect)
            {
                draw.AddRectFilled(rect.Min, rect.Max, 0x4032dc71, 4);
                draw.AddRect(rect.Min, rect.Max, 0xff65ef94, 4, ImDrawFlags.None, 2);
            }
            var tex = textures.GetFromGameIcon(new GameIconLookup(item.Icon, hiRes: true)).GetWrapOrDefault();
            if (tex != null) draw.AddImage(tex.Handle, mouse - new Vector2(em), mouse + new Vector2(em),
                Vector2.Zero, Vector2.One, 0xb0ffffff);
            if (target == null) return;
            var viewport = ImGui.GetMainViewport();
            var size = ImGui.CalcTextSize(target) + new Vector2(em, em * .55f);
            var tipY = mouse.Y - size.Y - em * 1.65f;
            if (tipY < viewport.Pos.Y) tipY = mouse.Y + em * 1.65f;
            var p = Vector2.Max(viewport.Pos, Vector2.Min(new Vector2(mouse.X - size.X * .5f, tipY),
                viewport.Pos + viewport.Size - size));
            draw.AddRectFilled(p, p + size, 0xf0221920, 4);
            draw.AddText(p + new Vector2(.5f, .25f) * em, 0xffffffff, target);
        }
        catch (Exception e) { Error(e); }
    }

    private string Place(Item item)
    {
        if (!drop.CanPlace(out var error)) return error;
        if (item.Action != 0) return drop.Place(HotbarSlotType.Action, item.Action);
        var macros = RaptureMacroModule.Instance();
        var editor = AgentMacro.Instance();
        if (macros == null || editor == null || editor->IsAgentActive()) return "请先退出宏编辑。";
        Scan();
        if (item.Macro != dragMacro || item.Macro < 0 && firstBlank != dragBlank)
            return "宏列表已变化，请重新拖动。";
        var id = item.Macro;
        var prefix = "";
        if (id < 0)
        {
            if (!allowCreate || firstBlank is < 0 or >= 100 ||
                RaptureMacroModule.Macro.MemberFunctionPointers.IsNotEmpty == null ||
                RaptureMacroModule.Macro.MemberFunctionPointers.SetIcon == null ||
                Utf8String.MemberFunctionPointers.SetString == null ||
                RaptureMacroModule.MemberFunctionPointers.SetSavePendingFlag == null)
                return "没有可用的个人宏空位或宏接口不可用。";
            id = firstBlank;
            ref var macro = ref macros->Individual[id];
            if (!Blank(ref macro) || macro.IsNotEmpty()) return "该宏已占用，请重新拖动。";
            macro.Lines[0].SetString(item.Command);
            macro.Name.SetString(item.Label);
            macro.SetIcon(item.Icon);
            macros->SetSavePendingFlag(true, 0);
            macros->SaveFile(false);
            prefix = $"已新建个人宏 {id + 1}。";
        }
        var list = id < 256 ? macros->Individual : macros->Shared;
        if (!Matches(ref list[id & 255], item.Bytes)) return prefix + "命令未能核实，未放置热键。";
        return prefix + drop.Place(HotbarSlotType.Macro, (uint)id);
    }

    private void Error(Exception e)
    {
        Cancel();
        retryAt = Environment.TickCount64 + 5000;
        notice = "热键栏接口暂不可用，请核对宏与热键栏。";
        log.Warning("[热键栏] {Error}", DiagnosticPrivacy.Error(e));
    }

    private void Cancel()
    {
        drag = null;
        drop.Cancel();
    }

    public void Dispose()
    {
        disposed = true;
        if (active == this) active = null;
        pi.UiBuilder.Draw -= DragFrame;
        if (registered) commands.RemoveHandler(Command);
        drop.Dispose();
    }
}
