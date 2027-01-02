namespace LocalToolkit.WinMan;

// Cards keep stable IDs for layout preferences, never copies of the switch values.
internal sealed class OverviewActions(DredgenBridge? dredgen, TargetPriorityModule? targets,
    AutoPotionModule? potion, CliffGuardModule? cliffs, PlayerUtilityModule? utility)
{
    internal sealed class Item(string id, string title, string description, int icon, HelpTopic? topic,
        Func<bool?> read, Action<bool> set, Func<string?>? hint = null)
    {
        internal string Id => id;
        internal string Title => title;
        internal string Description => hint?.Invoke() ?? description;
        internal int Icon => icon;
        internal HelpTopic? Topic => topic;
        internal bool Available => read().HasValue;
        internal bool Enabled => read() == true;

        internal void Toggle()
        {
            if (read() is bool current) set(!current);
        }
    }

    internal Item[] Items { get; } =
    [
        // Start only. DREDGEN owns the session and accepts stop from its command handler.
        new("rotation", "PvP 自动循环", "开启当前场景的循环", 0, null,
            () => dredgen?.Read("rotation"), v => { if (v) dredgen?.Set("rotation", true); },
            () => dredgen?.Read("rotation") == true ? "停止请用 /dredgen stop" : null),
        new("radar", "PvP 雷达", "射程、描边与提示音", 1, null,
            () => dredgen?.Read("radar"), v => dredgen?.Set("radar", v),
            () => dredgen?.Read("hud") == false ? "需另开战术浮层" :
                dredgen?.Read("rotation") == false ? "需开启 PvP 自动循环" : null),
        new("alliance", "跨小队治疗", "24 人团本中优先本队", 2, ToolboxHelp.AllianceHealing,
            () => targets?.Preferences.Current.AllianceHealing, v => targets?.Preferences.Update(c => c.AllianceHealing = v)),
        new("target", "手动目标优先", "PvE 保留手动目标", 3, ToolboxHelp.TargetPriority,
            () => targets?.Enabled, v => targets?.SetEnabled(v)),
        new("potion", "自动喝药", "缺血时使用恢复药", 4, MaintenanceHelpTopics.Potions,
            () => potion is { Available: true } ? potion.Enabled : null, v => potion?.SetEnabled(v)),
        new("cliff", "悬崖保护", "按设置拦截出界移动", 5, ToolboxHelp.CliffGuard,
            () => cliffs?.Preferences.Current.CliffGuard, v => cliffs?.Preferences.Update(c => c.CliffGuard = v)),
        new("attack", "PvE 自动普攻", "战斗中补上普通攻击", -1, ToolboxHelp.PveAutoAttack,
            () => targets?.Preferences.Current.PveAutoAttack, v => targets?.Preferences.Update(c => c.PveAutoAttack = v)),
        new("sprint", "PvE 自动冲刺", "非战斗移动时冲刺", -1, ToolboxHelp.Sprint,
            () => utility?.AutoSprint, v => utility?.SetAutoSprint(v)),
        new("stance", "进本自动开盾姿", "坦克进入 PvE 副本时", -1, ToolboxHelp.TankStance,
            () => utility?.AutoTankStance, v => utility?.SetAutoTankStance(v)),
        new("pvpTarget", "PvP 手动优先", "优先选中的敌人或队友", -1, null,
            () => dredgen?.Read("pvpTarget"), v => dredgen?.Set("pvpTarget", v)),
    ];
}
