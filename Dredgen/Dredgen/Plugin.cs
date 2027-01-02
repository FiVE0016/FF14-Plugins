using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using LocalToolkit.Styling;

namespace LocalToolkit;

public sealed partial class Plugin : IDisposable
{
    private readonly MemoryMonitor? memory;
    private const string Command = "/dredgen";
    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPluginLog log;
    private readonly BossTargetPriorityAdapter boss;
    private readonly PvpBlessingGuard blessing;
    private readonly PvpCrystalWheel? crystalWheel;
    private readonly PvpCombatModule combat;
    private readonly DredgenHooks hooks;
    private readonly WrathPvpMonkFix? monk;
    private readonly DredgenWindow window;
    private readonly HotbarPalette? palette;
    private readonly MapHotbarButton? mapButton;
    private readonly DredgenApi? api;
    private readonly bool registered;
    private readonly CancellationTokenSource iconLifetime = new();
    private bool iconRequested;
    private long nextWarning;
    private bool inPvp, disposed;

    public Plugin(IDalamudPluginInterface pi, IGameInteropProvider interop, IObjectTable objects,
        ITargetManager targets, IDataManager data, ICommandManager commands, IChatGui chat,
        IPluginLog log, IFramework framework, IClientState clientState, ICondition condition,
        IDutyState dutyState, IPartyList party, IGameGui gameGui, ITextureProvider textures, ISigScanner scanner,
        IReliableFileStorage files, IPlayerState identity)
    {
        this.pi = pi;
        this.commands = commands;
        this.framework = framework;
        client = clientState;
        this.log = log;
        ReloadBridgeMigration.BeforeInstall(log);
        var guide = new StarterGuide(pi, log, Command, "先了解 DREDGEN 能帮你做什么。阅读教程不会启动自动循环。",
            new StarterGuide.Step("从职业设置开始",
                "在「职业与技能」查看当前职业。开启「全职业自动技能」可使用职业技能和支援技能，关闭后保留基础连击与生存技能。",
                "每个选项旁的「?」都能查看说明。"),
            new StarterGuide.Step("开启和停止自动循环",
                "进入 PvP 后，点击窗口顶部的「自动循环」开启，再点一次就会停止。关闭窗口后循环仍会运行。",
                "输入 /dredgen start 开启，输入 /dredgen stop 停止。"),
            new StarterGuide.Step("把极限技留给自己",
                "想手动放大招，就在「职业与技能」关闭「自动极限技（全职业 LB）」。普通循环仍会继续。重新开启后，极限技还要满足职业设置和施放条件。",
                "输入 /dredgen lb off 改为手动，输入 /dredgen lb on 恢复自动。"),
            new StarterGuide.Step("决定打谁、何时突进",
                "想优先攻击选中的敌人，就在「选敌与集火」开启「手动目标优先」。想自己控制突进，就在「生存与移动」关闭「位移加入自动循环」。",
                "输入 /dredgen dash 查看位移条件。"),
            new StarterGuide.Step("导出一场战斗",
                "对局结束后打开「战斗统计」，点击「刷新对局」，按时间、战场和职业选中一场，再点「导出匿名 ZIP」。压缩包保存在本机，不会自动发送。",
                "输入 /dredgen export 打开导出页。"));
#if JOURNAL
        JourneyJournal.Attach("Dredgen",()=>pi.GetPluginConfigDirectory());
#endif
        var storage = ConfigStorage.Open(pi.ConfigFile.FullName, files);
        var preferences = new ToolboxPreferences(DredgenConfigStore.Load(storage, pi, log), storage.Save);
        ShortcutKeys.Attach(preferences, () => pi.UiBuilder.WindowHandlePtr);
        boss = new(pi, log);
        blessing = new(pi, log);
        try
        {
            framework.Update += Update;
            combat = new(preferences, pi, framework, clientState, condition, objects, targets, party,
                data, commands, chat, log, dutyState, interop, gameGui, scanner, identity, () => hooks?.Ready == true);
            hooks = new(interop, framework, clientState, log, combat);
            try { monk = new(pi, preferences, framework, log); }
            catch (Exception e) { log.Warning("武僧连击补丁未加载。{Error}", DiagnosticPrivacy.Error(e)); }
            window = new(preferences, combat, monk, log, () => boss.PvpStatus, textures) { Guide = guide };
            MaintenancePanel.BlessingStatus = () => blessing.Status;
            crystalWheel = new(pi, log);
            window.CrystalWheel = crystalWheel;
            log.Information("[战术地图] 已启用独立地形与雷达，原版标记只读，前线位置槽仅用于地图。");
            if (crystalWheel.Active) log.Information("[水晶小地图] 已接入左键单击和悬停滚轮，滚轮设置 {Enabled}。", preferences.Current.PvpMap.CrystalWheel);
            try { mapButton = new(interop, framework, clientState, condition, log, () => window.TacticalMode); }
            catch (Exception e) { log.Warning("[地图热键] 未加载。{Error}", DiagnosticPrivacy.Error(e)); }
            try { palette = new(pi, gameGui, clientState, condition, objects, data, textures, commands, preferences, chat, log); }
            catch (Exception e) { log.Warning("热键栏功能页未加载。{Error}", DiagnosticPrivacy.Error(e)); }
            registered = commands.AddHandler(Command, new CommandInfo(OnCommand)
            {
                AllowedInMacros = true,
                HelpMessage = "打开 DREDGEN。help 使用说明，guide 使用说明中的新手教程，stop 停止战斗自动化，start 开启自动循环，hotbar 打开热键栏，keys 设置快捷键，mouse 关闭鼠标穿透，combo 一键连招，mode 执行模式，map 全局地图，area 展开或收起水晶冲突大地图，mapButton 地图热键，mapToggle 切换地图，original 本区域暂用原版，tactical 恢复接管，quick 战斗小窗，radar 战术地图，sound 提示音，dash 自动位移，lb on/off/status 自动极限技，export 单场匿名导出，stats 统计，memory 内存诊断。旧宏 /ltpvp 继续可用。",
            });
            if (!registered) throw new InvalidOperationException("命令 /dredgen 已占用。");
            pi.UiBuilder.Draw += window.Draw;
            pi.UiBuilder.OpenMainUi += window.Open;
            pi.UiBuilder.OpenConfigUi += window.Open;
            try { api = new(pi, combat, Open); }
            catch (Exception e) { log.Warning("AETHER GHOST 快捷入口未启用。{Error}", DiagnosticPrivacy.Error(e)); }
            memory = MemoryMonitor.Attach(this, preferences, framework, log, ReadMemoryCaches);
            var cfg = preferences.Current;
            log.Information("[职业循环] 命令 /dredgen、/ltpvp 已注册，模式 {Mode}，全技能 {All}，自动极限技 {AutoLimit}，极限技时机 {Limit}，爆发时机 {Burst}，连段免等交防 {Relief}，手选优先 {Preferred}，圣灵药优先 {Elixir}。",
                cfg.PvpControl, cfg.PvpAllSkills, cfg.PvpAutoLimit, cfg.PvpSmartLimit, cfg.PvpSmartBurst,
                cfg.PvpGuardComboRelief, cfg.PvpPreferSelected, cfg.PvpPrioritizeElixir);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void OnCommand(string command, string args)
    {
        var topic = args.Trim().ToLowerInvariant();
        if (topic is "stop" or "start" or "on" or "off" or "toggle" or "status") combat.RunCommand(topic);
        else if (topic == "lb" || topic.StartsWith("lb ", StringComparison.Ordinal))
            combat.LimitCommand(topic[2..].Trim());
        else if (topic == "combo") combat.RequestCombo();
        else if (topic == "mode" || topic.StartsWith("mode ", StringComparison.Ordinal))
            combat.ControlCommand(topic[4..].Trim());
        else if (topic is "original" or "tactical")
            combat.SelectOriginalMaps(topic == "original");
        else if (topic == "area")
            window.ToggleCrystalArea();
        else if (topic == "maptoggle")
            combat.ToggleMaps();
        else if (topic == "mapbutton")
        {
            if (mapButton?.Open() != true) Open(topic);
        }
        else Open(topic);
    }

    private void Open(string topic)
    {
        if (topic == "quick")
        {
            window.ToggleQuick();
            if (!combat.QuickOpen) return;
        }
        else if (topic is "" or "main") window.Open();
        else window.OpenTopic(topic);
        commands.ProcessCommand("/xlui show");
    }

    private void Update(IFramework sender)
    {
#if JOURNAL
        JourneyJournal.Pulse();
#endif
        if (disposed || sender.IsFrameworkUnloading || combat == null) return;
        if (!iconRequested && pi.IsDev)
        {
            iconRequested = true;
            _ = DredgenInstallerIcon.Refresh(pi, framework, log, iconLifetime.Token);
        }
        var now = Environment.TickCount64;
        FlushCrystalRange(now);
        blessing.Update(combat.Preferences.Current.PvpSnowBlessing,
            client.IsLoggedIn && client.IsPvP, client.TerritoryType);
        // Give AG one framework tick to release its PvE target patch, in either load order.
        var active = client.IsLoggedIn && client.IsPvP &&
            combat.Preferences.Current.PauseBossTargetInPvp;
        try
        {
            if (inPvp) boss.UpdatePvp(active);
            if (!active && boss.Ready) boss.Dispose();
            inPvp = active;
        }
        catch (Exception e)
        {
            if (now < nextWarning) return;
            nextWarning = now + 30000;
            log.Warning("BossMod 选敌保护暂时不可用。{Error}", DiagnosticPrivacy.Error(e));
        }
    }

    private void FlushCrystalRange(long now, bool closing = false)
    {
        try { combat?.Preferences.FlushCrystalRange(now, closing); }
        catch (Exception ex)
        {
            log.Warning("[水晶小地图] 视野半径保存失败。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
#if JOURNAL
        JourneyJournal.Close();
#endif
        try { DisposeComponents(); }
        finally { ReloadBridge.Detach(); }
    }

    private void DisposeComponents()
    {
        memory?.Dispose();
        ShortcutKeys.Detach();
        iconLifetime.Cancel();
        iconLifetime.Dispose();
        framework.Update -= Update;
        if (window != null)
        {
            pi.UiBuilder.Draw -= window.Draw;
            pi.UiBuilder.OpenMainUi -= window.Open;
            pi.UiBuilder.OpenConfigUi -= window.Open;
        }
        FlushCrystalRange(Environment.TickCount64, closing: true);
        if (registered) commands.RemoveHandler(Command);
        MaintenancePanel.BlessingStatus = null;
        foreach (var component in new IDisposable?[] { crystalWheel, api, palette, mapButton, hooks, combat, monk, blessing, boss })
        {
            try { component?.Dispose(); }
            catch (Exception e) { log.Warning("DREDGEN 组件卸载异常。{Error}", DiagnosticPrivacy.Error(e)); }
        }
    }
}
