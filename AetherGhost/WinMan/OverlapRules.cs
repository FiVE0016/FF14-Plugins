namespace LocalToolkit.WinMan;

internal enum OverlapKind { Both, Conditional, Linked }

// Direction expresses a recommendation, never ownership of the switch.
// A bare ID denotes the whole plugin. Qualified keys denote individual options.
internal sealed record OverlapRule(OverlapKind Kind, string Title, string Target, string Keep,
    string Reason, string? Requires = null)
{
    internal static string Owner(string key) => key.Split('.', 2)[0];
    internal static string Label(string id) => id switch
    {
        "LocalToolkit" => "AETHER GHOST", "Dredgen" => "DREDGEN", "Wayfinder" => "WAYFINDER", "BossModReborn" => "BMR",
        "MappingTheRealm" => "MTR", "Questionable" => "QST",
        _ => id,
    };
    internal string LeftId => Owner(Target);
    internal string RightId => Owner(Keep);
    internal string Left => Label(LeftId);
    internal string Right => Label(Owner(Keep));
    internal bool Applies(IReadOnlyDictionary<string, bool> states) =>
        states.GetValueOrDefault(Target) && states.GetValueOrDefault(Keep) &&
        (Requires == null || states.GetValueOrDefault(Requires));
}

internal static class OverlapRules
{
    internal static readonly OverlapRule[] All =
    [
        new(OverlapKind.Both, "PvE 自动普攻", "LocalToolkit.PveAutoAttack", "BossModReborn.AutoAutos",
            "BMR 已管理普攻。需要 AETHER GHOST 的目标保护时也可以改关 BMR 的普攻。"),
        new(OverlapKind.Both, "寻路状态栏", "Navex.EnableDTR", "vnavmesh.EnableDTR",
            "保留跑本使用的 vnavmesh 状态栏。只隐藏 Navex 的状态，不停用引擎。"),
        new(OverlapKind.Both, "寻路路径点", "Navex.ShowWaypoints", "vnavmesh.ShowWaypoints",
            "两套显示均开。保留跑本路线，若要观察 Navex 自己的路径请保留两项。"),
        new(OverlapKind.Conditional, "自动冲刺", "LocalToolkit.AutoSprint", "MappingTheRealm.UseSprint",
            "MTR 只在路线需要时冲刺。若只想寻路时冲刺可关闭工具箱，日常跑图仍要自动冲刺则保留两项。"),
        new(OverlapKind.Conditional, "最强装备", "LocalToolkit.AutoBestGearset", "AutoDuty.AutoEquip",
            "AutoDuty 在跑本流程中换装，工具箱在切换套装后处理。仅在不需要日常换装时关闭工具箱。"),
        new(OverlapKind.Conditional, "任务对白翻页", "Wayfinder.Advance", "TextAdvance.TalkSkip",
            "两侧都可能推进任务对白，快速跳过是单独的开关。"),
        new(OverlapKind.Conditional, "快速跳过任务对白", "Wayfinder.SkipDialogue", "TextAdvance.TalkSkip",
            "只关闭快速跳过时，正常节奏翻页仍由单独开关控制。"),
        new(OverlapKind.Conditional, "任务过场跳过", "Wayfinder.SkipCutscenes", "TextAdvance.CutsceneSkip",
            "两个插件都可能尝试跳过游戏允许跳过的剧情。"),
        new(OverlapKind.Linked, "选技与机制站位", "WrathCombo", "BossModReborn",
            "Wrath 提供连击，BMR 可负责机制和移动。仅凭同时加载无法判定两套循环都在出招。"),
        new(OverlapKind.Linked, "跨队治疗与复活", "LocalToolkit.AllianceHealing", "WrathCombo",
            "工具箱协调外队支援与本队优先级，Wrath 提供本队治疗和技能入口。"),
        new(OverlapKind.Linked, "统一寻路与回退", "MappingTheRealm", "vnavmesh",
            "工具箱自动寻路依次尝试 Navex、vnavmesh、MTR，同一时间只用一套引擎移动。"),
        new(OverlapKind.Linked, "跑本导航", "AutoDuty", "vnavmesh",
            "AutoDuty 使用 vnavmesh 路径接口。隐藏路线显示即可，不要为此停用引擎。"),
        new(OverlapKind.Linked, "任务对话控制", "Questionable.ConfigureTextAdvance", "TextAdvance",
            "QST 会按任务步骤配置 TextAdvance，后者提供对话和提交操作。"),
        new(OverlapKind.Linked, "画质与性能", "SodiumXIV", "LithiumXIV",
            "Sodium 侧重画面输出，Lithium 侧重主线程和渲染优化。"),
    ];
}
