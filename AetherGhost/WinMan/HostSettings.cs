using System.Reflection;
using Dalamud.Interface;

namespace LocalToolkit.WinMan;

// Only mirror settings whose native save path is a plain assignment followed by QueueSave.
// Font rebuilds, docking, repository reloads, etc. stay with their native editors.
internal sealed class HostSettings
{
    internal enum Editor { Switch, Motion, Spacing, Opacity, Blur, Startup, Installer }

    internal sealed record Option(string Key, string Title, Editor Control = Editor.Switch, string Hint = "")
    {
        internal bool Matches(string text) =>
            Title.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            Hint.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            Key.Contains(text, StringComparison.OrdinalIgnoreCase);

        internal bool Supports(Type type) => Control switch
        {
            Editor.Motion => type == typeof(bool?),
            Editor.Spacing => type == typeof(int),
            Editor.Opacity or Editor.Blur => type == typeof(float),
            Editor.Installer => type == typeof(PluginInstallerOpenKind),
            Editor.Startup => Nullable.GetUnderlyingType(type) is
                { IsEnum: true, FullName: "Dalamud.Plugin.Internal.AutoUpdate.AutoUpdateBehavior" } mode &&
                StartupModes.All(m => Enum.IsDefined(mode, m.Value)),
            _ => type == typeof(bool),
        };

        internal bool Valid(object? value) => Control switch
        {
            Editor.Spacing => value is int and >= 0 and <= 40,
            Editor.Opacity => value is float and >= 0 and <= 1,
            Editor.Blur => value is float and >= 0 and <= 10,
            Editor.Installer => value is PluginInstallerOpenKind.AllPlugins or PluginInstallerOpenKind.InstalledPlugins,
            Editor.Startup => value is Enum mode && StartupModes.Any(m => m.Value == mode.ToString()),
            _ => value is bool,
        };
    }

    internal sealed record Group(SettingsOpenKind Tab, string Name, string Native, params Option[] Options);

    internal static readonly (string Value, string Label)[] StartupModes =
        [("None", "不自动检查"), ("OnlyNotify", "仅通知"), ("UpdateAll", "自动更新全部")];

    // Tab values are inlined by the C# compiler, and both hosts reuse the
    // same numbers for different pages. Resolve names against the running host.
    private static SettingsOpenKind Tab(string name, SettingsOpenKind fallback = default) =>
        Enum.TryParse<SettingsOpenKind>(name, out var kind) ? kind : fallback;

    private static readonly SettingsOpenKind Experimental = Tab("Experimental");
    internal static readonly SettingsOpenKind Repositories = Tab("Plugin", Experimental);
    internal static readonly SettingsOpenKind Updates = Tab("Plugin", Tab("AutoUpdates", Repositories));
    internal static readonly SettingsOpenKind InfoBar = Tab("ServerInfoBar");
    internal static string RepositoryPage => Repositories == Experimental ? "实验性" : "插件";

    internal static readonly Group[] Groups =
    [
        new(Tab("General"), "常规", "语言、聊天频道与市场数据上传",
            new("DutyFinderTaskbarFlash", "副本匹配成功时闪烁任务栏图标"),
            new("DutyFinderChatMessage", "进入副本时发送聊天消息"),
            new("PrintDalamudWelcomeMsg", "登录时显示卫月欢迎消息"),
            new("PrintPluginsWelcomeMsg", "登录时列出已加载的插件"),
            new("DoButtonsSystemMenu", "在游戏系统菜单显示卫月入口", Hint: "关闭后仍可使用 /xlplugins 和 /xlsettings。"),
            new("IsResumeGameAfterPluginLoad", "等待插件加载完成再进入游戏", Hint: "下次启动时生效。")),
        new(Tab("LookAndFeel"), "外观", "字体与缩放、主题、通知位置、跨屏窗口、停靠与手柄导航",
            new("ToggleUiHide", "隐藏游戏界面时一起隐藏插件窗口", Hint: "个别插件可自行决定是否跟随隐藏。"),
            new("ToggleUiHideDuringCutscenes", "过场动画期间隐藏插件窗口"),
            new("ToggleUiHideDuringGpose", "集体动作期间隐藏插件窗口", Hint: "拍照模式 /gpose"),
            new("IsFocusManagementEnabled", "用 Esc 依次关闭插件窗口"),
            new("EnablePluginUiAdditionalOptions", "在标题栏显示置顶、穿透和透明度选项"),
            new("EnablePluginUISoundEffects", "启用插件窗口音效"),
            new("ShowTsm", "在游戏标题画面显示卫月菜单和版本"),
            new("PluginInstallerOpen", "原版安装器默认打开「已安装」", Editor.Installer),
            new("ReduceMotions", "减少卫月通知等界面动效", Editor.Motion),
            new("AllowSeasonalEvents", "允许节日特效与活动"),
            new("ImeStateIndicatorOpacity", "输入法状态指示器不透明度", Editor.Opacity)),
        new(Updates, "插件", Updates == Repositories ? "插件仓库、本地插件、测试版与单独更新规则" :
            "单独更新规则，插件仓库和本地插件请打开实验性页面",
            new("AutoUpdateBehavior", "启动游戏时检查更新", Editor.Startup, "单独设置的插件更新规则优先。"),
            new("CheckPeriodicallyForUpdates", "游戏运行期间定期检查更新"),
            new("SendUpdateNotificationToChat", "在聊天栏显示可用更新通知"),
            new("UpdateDisabledPlugins", "自动更新时包含已禁用的插件"),
            new("UpdateDisabledPluginsOnManualUpdate", "手动更新时一并更新其他已禁用的插件")),
        new(InfoBar, "信息栏", "基本信息栏条目显隐与排序",
            new("DtrSwapDirection", "从服务器信息栏向右展开"),
            new("DtrSpacing", "基本信息栏条目间距", Editor.Spacing)),
        new(Experimental, "实验性", Repositories == Experimental ? "插件仓库、本地插件、测试版与开发者模式" :
            "开发者模式、调试端口和 ReShade 处理模式",
            typeof(SettingsOpenKind).Assembly.GetType("Dalamud.Configuration.Internal.DalamudConfiguration")
                ?.GetProperty("PluginUiBackgroundBlurStrength") != null
                ? [new Option("PluginUiBackgroundBlurStrength", "插件窗口毛玻璃强度", Editor.Blur, "仅对已适配的插件生效，设为 0 关闭。")]
                : Array.Empty<Option>()),
    ];

    private readonly object config;
    private readonly Func<bool> nativeOpen;
    private readonly Action queueSave;
    private readonly Dictionary<string, (Option Item, PropertyInfo Field)> bindings = new();
    private readonly Dictionary<string, (object Original, object Desired)> changes = new();

    internal int Count => changes.Count;
    internal bool NativeOpen => nativeOpen();
    internal bool Pending(string key) => changes.ContainsKey(key);
    internal void Discard() => changes.Clear();

    // Resolve the contract separately so the offline tests never start a Dalamud service.
    internal static Func<HostSettings> Bind(Assembly api)
    {
        var service = api.GetType("Dalamud.Service`1", true)!;
        Func<object> Getter(Type type)
        {
            var getter = service.MakeGenericType(type).GetMethod("GetNullable", BindingFlags.Public | BindingFlags.Static)
                ?? throw new MissingMethodException("GetNullable");
            var none = Enum.Parse(getter.GetParameters().Single().ParameterType, "None");
            return () => getter.Invoke(null, [none]) ?? throw new InvalidOperationException();
        }

        var read = Getter(api.GetType("Dalamud.Configuration.Internal.DalamudConfiguration", true)!);
        var ui = api.GetType("Dalamud.Interface.Internal.DalamudInterface", true)!;
        var getUi = Getter(ui);
        var field = ui.GetField("settingsWindow", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingFieldException("settingsWindow");
        var isOpen = field.FieldType.GetProperty("IsOpen");
        if (isOpen?.PropertyType != typeof(bool)) throw new MissingMemberException("IsOpen");
        return () =>
        {
            var window = field.GetValue(getUi()) ?? throw new InvalidOperationException();
            return new HostSettings(read(), () => isOpen.GetValue(window) is not false);
        };
    }

    internal HostSettings(object config, Func<bool> nativeOpen)
    {
        this.config = config;
        this.nativeOpen = nativeOpen;
        var type = config.GetType();
        queueSave = type.GetMethod("QueueSave", Type.EmptyTypes)?.CreateDelegate<Action>(config)
            ?? throw new MissingMethodException("QueueSave");
        foreach (var group in Groups)
            foreach (var item in group.Options)
                if (type.GetProperty(item.Key) is { CanRead: true, CanWrite: true } property && item.Supports(property.PropertyType))
                    bindings.Add(item.Key, (item, property));
    }

    internal object? Read(string key)
    {
        if (changes.TryGetValue(key, out var edit)) return edit.Desired;
        if (!bindings.TryGetValue(key, out var binding)) return null;
        var value = binding.Field.GetValue(config);
        return binding.Item.Valid(value) ? value : null;
    }

    internal void Stage(string key, object desired)
    {
        var original = changes.TryGetValue(key, out var previous) ? previous.Original : Read(key);
        if (original == null || desired.GetType() != original.GetType() || !bindings[key].Item.Valid(desired))
            throw new ArgumentException(nameof(desired));
        if (Equals(original, desired)) changes.Remove(key);
        else changes[key] = (original, desired);
    }

    internal string Save()
    {
        if (changes.Count == 0) return "没有待保存的更改。";
        // The native editor snapshots all tabs on open and will write them back as a unit.
        if (NativeOpen) return "请先关闭原版卫月设置，再保存这里的更改。";
        foreach (var (key, edit) in changes)
        {
            var binding = bindings[key];
            if (!Equals(binding.Field.GetValue(config), edit.Original))
                return $"「{binding.Item.Title}」已在其他位置改变。请放弃草稿后重新编辑。";
        }

        var applied = new Stack<string>();
        try
        {
            foreach (var (key, edit) in changes)
            {
                var field = bindings[key].Field;
                applied.Push(key);
                field.SetValue(config, edit.Desired);
                if (!Equals(field.GetValue(config), edit.Desired)) throw new InvalidOperationException();
            }
            queueSave();
        }
        catch
        {
            var restored = true;
            foreach (var key in applied)
            {
                try { bindings[key].Field.SetValue(config, changes[key].Original); }
                catch { restored = false; }
            }
            return restored ? "提交失败，已还原本次修改。请使用原版卫月设置。" : "未能完整还原，请用 /xlsettings 核对实际设置。";
        }

        var count = changes.Count;
        changes.Clear();
        return $"已应用 {count} 项更改，并交由卫月保存。";
    }
}
