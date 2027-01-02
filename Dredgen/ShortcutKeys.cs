using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace LocalToolkit;

public enum ShortcutSide { None, Either, Left, Right }

// Virtual-key codes are stable across the two independently loaded assemblies.
// This value is immutable so configuration snapshots may safely share it.
public sealed record ShortcutBinding(int Key = 0, ShortcutSide Ctrl = 0, ShortcutSide Alt = 0,
    ShortcutSide Shift = 0, ShortcutSide Win = 0)
{
    internal static readonly ShortcutBinding Control = new(Ctrl: ShortcutSide.Either);
    internal static readonly ShortcutBinding AltKey = new(Alt: ShortcutSide.Either);
    internal static readonly ShortcutBinding ShiftKey = new(Shift: ShortcutSide.Either);

    internal static bool Ordinary(int key) => key is 8 or 9 or 13 or 19 or 20 or
        >= 32 and <= 40 or 45 or 46 or >= 48 and <= 57 or >= 65 and <= 90 or
        >= 96 and <= 107 or 109 or 110 or 111 or >= 112 and <= 135 or 144 or 145 or
        >= 186 and <= 192 or >= 219 and <= 222 or 226;

    internal bool Valid => (Key == 0 || Ordinary(Key)) &&
        (uint)Ctrl <= 3 && (uint)Alt <= 3 && (uint)Shift <= 3 && (uint)Win <= 3 &&
        (Key != 0 || Ctrl != 0 || Alt != 0 || Shift != 0 || Win != 0);

    internal bool Matches(Func<int, bool> down) => Valid && (Key == 0 || down(Key)) &&
        Match(Ctrl, 0xA2, down) && Match(Alt, 0xA4, down) && Match(Shift, 0xA0, down) && Match(Win, 0x5B, down);

    private static bool Match(ShortcutSide side, int left, Func<int, bool> down) => side switch
    {
        ShortcutSide.None => true,
        ShortcutSide.Either => down(left) || down(left + 1),
        ShortcutSide.Left => down(left),
        ShortcutSide.Right => down(left + 1),
        _ => false,
    };

    // A key can activate a less specific binding too, e.g. Left Alt + F and Alt.
    internal bool Includes(ShortcutBinding other) => (other.Key == 0 || Key == other.Key) &&
        Covers(Ctrl, other.Ctrl) && Covers(Alt, other.Alt) && Covers(Shift, other.Shift) && Covers(Win, other.Win);
    private static bool Covers(ShortcutSide side, ShortcutSide required) =>
        required == 0 || side == required || required == ShortcutSide.Either && side != 0;

    internal static string KeyName(int key) => key switch
    {
        0 => "无", 8 => "退格", 9 => "Tab", 13 => "回车", 19 => "Pause", 20 => "Caps Lock",
        32 => "空格", 33 => "Page Up", 34 => "Page Down", 35 => "End", 36 => "Home",
        37 => "左方向", 38 => "上方向", 39 => "右方向", 40 => "下方向", 45 => "Insert", 46 => "Delete",
        >= 48 and <= 57 or >= 65 and <= 90 => ((char)key).ToString(),
        >= 96 and <= 105 => $"小键盘 {key - 96}",
        106 => "小键盘 *", 107 => "小键盘 +", 109 => "小键盘 -", 110 => "小键盘 .", 111 => "小键盘 /",
        >= 112 and <= 135 => $"F{key - 111}", 144 => "Num Lock", 145 => "Scroll Lock",
        186 => ";", 187 => "=", 188 => ",", 189 => "-", 190 => ".", 191 => "/", 192 => "\u0060",
        219 => "[", 220 => "\\", 221 => "]", 222 => "'", 226 => "OEM 102", _ => "未知",
    };

    internal string Label
    {
        get
        {
            if (this == Control) return "Ctrl";
            if (this == AltKey) return "Alt";
            if (this == ShiftKey) return "Shift";
            var result = "";
            Add(Ctrl, "Ctrl"); Add(Alt, "Alt"); Add(Shift, "Shift"); Add(Win, "Win");
            if (Key != 0) Add(ShortcutSide.Either, KeyName(Key));
            return result.Length > 0 ? result : "未选择";
            void Add(ShortcutSide side, string key)
            {
                if (side == 0) return;
                if (result.Length != 0) result += " + ";
                result += (side switch { ShortcutSide.Left => "左 ", ShortcutSide.Right => "右 ", _ => "" }) + key;
            }
        }
    }
}

internal static class ShortcutKeys
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);

    private sealed record Host(ToolboxPreferences Preferences, Func<nint> Window);
    private static volatile Host? host;

    internal static void Attach(ToolboxPreferences preferences, Func<nint> window) => host = new(preferences, window);
    internal static void Detach()
    {
        host = null;
        Cancel();
    }

    private static unsafe bool Foreground(Host current, bool allowViewports = false)
    {
        try
        {
            var hwnd = current.Window();
            var active = GetForegroundWindow();
            if (hwnd == 0 || active == 0) return false;
            if (active == hwnd) return true;
            if (!allowViewports) return false;
            // A detached Dalamud window can own focus while moving between monitors.
            var views = ImGui.GetPlatformIO().Viewports;
            for (var i = 0; i < views.Size; i++)
                if (views[i].Handle != null && (nint)views[i].PlatformHandle == active) return true;
            return false;
        }
        catch (Exception) { return false; } // the host may not have a game window during startup
    }

    private static bool Down(int key) => GetAsyncKeyState(key) < 0;
    private static bool MessageDown(int key) => GetKeyState(key) < 0;
    internal static bool Interacting => Held(host?.Preferences.Current.InteractKey ?? ShortcutBinding.Control);

    // Startup and native wheel callbacks must never touch an ImGui context.
    internal static bool HeldAtStartup(ShortcutBinding binding) =>
        host is { } current && Foreground(current) && binding.Matches(Down);

#if DREDGEN
    internal static bool WheelAllowed() => host is { } current && CheckWheel(current.Preferences.Current, MessageDown);
    internal static bool CheckWheel(Configuration cfg, Func<int, bool> down) =>
        !cfg.OriginalMapKey.Matches(down) && (!cfg.MouseClickThrough || cfg.InteractKey.Matches(down));
#else
    internal static bool DockingShift(bool shift)
    {
        var key = host?.Preferences.Current.DockKey;
        return key == null || key == ShortcutBinding.ShiftKey || DockFlag(shift, Held(key));
    }

    // ImGui 1.88 accepts a dock source only when this flag equals the actual Shift state.
    internal static bool DockFlag(bool shift, bool requested) => shift == requested;
#endif

    internal static unsafe bool Held(ShortcutBinding binding)
    {
        // Standalone ImGui windows also support the original generic modifiers.
        if (host is not { } current)
        {
            var io = ImGui.GetIO();
            return binding == ShortcutBinding.Control && io.KeyCtrl || binding == ShortcutBinding.AltKey && io.KeyAlt ||
                binding == ShortcutBinding.ShiftKey && io.KeyShift;
        }
        if (!Foreground(current, true) || !binding.Matches(Down)) return false;
        if (binding.Key == 0) return true;
        if (ImGui.GetIO().WantTextInput) return false;
        var ui = RaptureAtkModule.Instance();
        return ui == null || !ui->IsTextInputActive();
    }

    private sealed record Entry(string Name, string Hint, ShortcutBinding Default,
        Func<Configuration, ShortcutBinding> Read, Action<Configuration, ShortcutBinding> Write);
    private static readonly Entry[] entries =
    [
        new("临时操作穿透窗口", "开启鼠标穿透后，按住此键操作窗口和按钮。", ShortcutBinding.Control,
            c => c.InteractKey, (c, key) => c.InteractKey = key),
#if DREDGEN
        new("暂看原版地图", "按住时让出大小地图和滚轮，松开恢复。水晶冲突中原版可能没有小地图。", ShortcutBinding.AltKey,
            c => c.OriginalMapKey, (c, key) => c.OriginalMapKey = key),
        new("大地图临时回正", "开启大地图跟随镜头后，按住让北方朝上。插旗仍使用游戏原有操作。", ShortcutBinding.Control,
            c => c.NorthUpKey, (c, key) => c.NorthUpKey = key),
#else
        new("取消本次开屏自动操作", "启动时按住，保留开屏和标题页。下次启动仍按原设置执行。", ShortcutBinding.ShiftKey,
            c => c.SkipIntroKey, (c, key) => c.SkipIntroKey = key),
        new("窗口停靠", "在「行为设置」开启按键停靠后，拖动普通卫月窗口时按住此键才会出现停靠提示。", ShortcutBinding.ShiftKey,
            c => c.DockKey, (c, key) => c.DockKey = key),
#endif
    ];

    private static readonly int[] ordinary = Enumerable.Range(0, 256).Where(ShortcutBinding.Ordinary).ToArray();
    private static readonly string[] sides = ["无", "左右任一", "仅左", "仅右"];
    private static Entry? editing;
    private static ShortcutBinding draft = new();
    private static ShortcutBinding? captured;
    private static bool recording, armed;
    private static int lastDraw = -1;
    private static long deadline;
    private static string? notice;

    private static void Cancel()
    {
        editing = null;
        recording = armed = false;
        captured = null;
        notice = null;
    }

    private static void Save(ToolboxPreferences preferences, Entry row, ShortcutBinding key)
    {
        if (!key.Valid) return;
        try
        {
            preferences.Update(c => row.Write(c, key));
            Cancel();
        }
        catch (Exception) { notice = "快捷键保存失败，原设置仍然有效。"; }
    }

    internal static void Draw(ToolboxPreferences preferences)
    {
        var frame = ImGui.GetFrameCount();
        if (frame - lastDraw > 1) Cancel();
        lastDraw = frame;
        ImGui.PushID("LocalToolkitShortcuts");
        try
        {
            ImGui.TextWrapped("按住生效，松开恢复。只显示 Ctrl、Alt、Shift 或 Win 时左右均可。各插件分别保存。");
            ImGui.TextWrapped("额外的修饰键不影响匹配。共用按键会同时触发多项功能，游戏和系统快捷键仍会响应。");
            foreach (var entry in entries)
            {
                ImGui.PushID(entry.Name);
                try
                {
                    var key = entry.Read(preferences.Current);
                    ImGui.Separator();
                    ImGui.TextColored(ToolboxUi.Accent, entry.Name);
                    ImGui.TextWrapped(entry.Hint);
                    ImGui.TextWrapped($"当前　{key.Label}　　默认　{entry.Default.Label}");
                    if (editing == entry) Editor(preferences, entry);
                    else
                    {
                        if (ImGui.Button("设置"))
                        {
                            Cancel();
                            editing = entry;
                            draft = key;
                        }
                        ImGui.SameLine();
                        if (ImGui.Button("恢复默认") && key != entry.Default) Save(preferences, entry, entry.Default);
                    }
                }
                finally { ImGui.PopID(); }
            }
            if (notice != null) ImGui.TextWrapped(notice);
        }
        finally { ImGui.PopID(); }
    }

    private static void Editor(ToolboxPreferences preferences, Entry entry)
    {
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { Cancel(); return; }
        if (recording)
        {
            Capture();
            ImGui.TextWrapped(armed ? "按下组合键，松开全部按键后预览。Esc 取消。" : "请先松开所有按键。Esc 取消。");
            if (captured != null) ImGui.TextColored(ToolboxUi.Accent, captured.Label);
            if (ImGui.Button("取消录入")) Cancel();
            return;
        }
        if (ImGui.Button("录入"))
        {
            recording = true;
            armed = false;
            notice = null;
            captured = null;
            deadline = Environment.TickCount64 + 15000;
        }
        ImGui.SameLine();
        if (ImGui.Button("填入默认值")) draft = entry.Default;
        ImGui.TextWrapped("也能直接从下拉框选择。录入时区分左右，同时按下左右两侧表示任一侧。系统组合键建议手动选择。");
        ImGui.SetNextItemWidth(Math.Min(11 * ImGui.GetFontSize(), ImGui.GetContentRegionAvail().X * .65f));
        if (ImGui.BeginCombo("普通键", ShortcutBinding.KeyName(draft.Key)))
        {
            try
            {
                if (ImGui.Selectable("无", draft.Key == 0)) draft = draft with { Key = 0 };
                foreach (var key in ordinary)
                {
                    if (ImGui.Selectable(ShortcutBinding.KeyName(key), draft.Key == key)) draft = draft with { Key = key };
                    if (draft.Key == key) ImGui.SetItemDefaultFocus();
                }
            }
            finally { ImGui.EndCombo(); }
        }
        draft = draft with
        {
            Ctrl = Side("Ctrl", draft.Ctrl), Alt = Side("Alt", draft.Alt),
            Shift = Side("Shift", draft.Shift), Win = Side("Win", draft.Win),
        };
        ImGui.TextWrapped($"预览　{draft.Label}");
        if (!draft.Valid) ImGui.TextWrapped("请至少选择一个普通键或修饰键。");
        else
            foreach (var other in entries)
            {
                if (entry == other) continue;
                var key = other.Read(preferences.Current);
                if (draft.Includes(key) || key.Includes(draft))
                    ImGui.TextWrapped($"与「{other.Name}」的 {key.Label} 重叠，按住时可能同时生效。");
            }
        ImGui.BeginDisabled(!draft.Valid);
        try { if (ImGui.Button("保存")) Save(preferences, entry, draft); }
        finally { ImGui.EndDisabled(); }
        ImGui.SameLine();
        if (ImGui.Button("取消")) Cancel();
    }

    private static ShortcutSide Side(string label, ShortcutSide current)
    {
        ImGui.SetNextItemWidth(Math.Min(11 * ImGui.GetFontSize(), ImGui.GetContentRegionAvail().X * .65f));
        if (ImGui.BeginCombo(label, sides[(int)current]))
        {
            try
            {
                for (var i = 0; i < sides.Length; i++)
                    if (ImGui.Selectable(sides[i], (int)current == i)) current = (ShortcutSide)i;
            }
            finally { ImGui.EndCombo(); }
        }
        return current;
    }

    // Only inspect supported keys while an explicit recording is open in the foreground.
    // Save the peak chord, so releasing a modifier first cannot turn Ctrl+F into F.
    private static void Capture()
    {
        if (host is not { } current || !Foreground(current, true) || Environment.TickCount64 >= deadline || Down(27))
        {
            Cancel();
            return;
        }
        var key = 0;
        foreach (var vk in ordinary)
        {
            if (!Down(vk)) continue;
            if (key != 0)
            {
                armed = false;
                captured = null;
                notice = "只支持一个普通键，请松开后重试。";
                return;
            }
            key = vk;
        }
        static ShortcutSide Read(int left) => Down(left)
            ? Down(left + 1) ? ShortcutSide.Either : ShortcutSide.Left
            : Down(left + 1) ? ShortcutSide.Right : ShortcutSide.None;
        var chord = new ShortcutBinding(key, Read(0xA2), Read(0xA4), Read(0xA0), Read(0x5B));
        if (!chord.Valid)
        {
            armed = true;
            if (captured != null)
            {
                draft = captured;
                recording = false;
                notice = null;
            }
        }
        else if (armed && (captured == null || Weight(chord) > Weight(captured))) captured = chord;
    }

    private static int Weight(ShortcutBinding binding)
    {
        static int Count(ShortcutSide side) => side switch { ShortcutSide.None => 0, ShortcutSide.Either => 2, _ => 1 };
        return (binding.Key == 0 ? 0 : 1) + Count(binding.Ctrl) + Count(binding.Shift) + Count(binding.Alt) + Count(binding.Win);
    }
}
