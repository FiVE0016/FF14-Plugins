namespace LocalToolkit;

// Each mask describes alternatives. A feature may need two independent groups,
// e.g. a Wrath action prediction AND a BossMod movement provider.
[Flags]
internal enum PluginNeed
{
    None = 0, Wrath = 1, Original = 2, Reborn = 4, Realm = 8, Vnav = 16,
    Duty = 64, Quest = 128, Dredgen = 256, Navex = 512, Solver = 1024, Sparrow = 2048, Pathfinder = 4096,
    Positionals = Wrath | Solver,
    Boss = Original | Reborn,
    Rotation = Wrath | Boss,
    Healer = Wrath | Original,
    Travel = Pathfinder | Sparrow | Realm,
    Navigation = Navex | Vnav | Sparrow | Realm,
    CastSource = Rotation | Duty | Quest,
}

internal readonly record struct PluginNoticePolicy(PluginNeed Installed, PluginNeed Loaded)
{
    internal PluginNoticePolicy Observe(string name, bool loaded)
    {
        var plugin = name switch
        {
            "WrathCombo" => PluginNeed.Wrath,
            "RotationSolver" or "RotationSolverReborn" => PluginNeed.Solver,
            "BossMod" => PluginNeed.Original,
            "BossModReborn" => PluginNeed.Reborn,
            "MappingTheRealm" => PluginNeed.Realm,
            "Sparrow" => PluginNeed.Sparrow,
            "TanLuZhe" => PluginNeed.Pathfinder,
            "Navex" => PluginNeed.Navex,
            "vnavmesh" => PluginNeed.Vnav,
            "AutoDuty" => PluginNeed.Duty,
            "Questionable" => PluginNeed.Quest,
            "Dredgen" => PluginNeed.Dredgen,
            _ => PluginNeed.None,
        };
        return new(Installed | plugin, loaded ? Loaded | plugin : Loaded);
    }

    internal static PluginNeed Engine(NavigationMode mode) => mode switch
    {
        NavigationMode.RealmOnly => PluginNeed.Realm,
        NavigationMode.VnavOnly => PluginNeed.Vnav,
        _ => PluginNeed.Navigation,
    };

    private static string Name(PluginNeed need) => need switch
    {
        PluginNeed.Wrath => "WrathCombo",
        PluginNeed.Solver => "Rotation Solver Reborn",
        PluginNeed.Positionals => "WrathCombo 或 Rotation Solver Reborn",
        PluginNeed.Original => "原版 BossMod",
        PluginNeed.Reborn => "BossMod Reborn",
        PluginNeed.Realm => "MappingTheRealm",
        PluginNeed.Sparrow => "SPARROW",
        PluginNeed.Pathfinder => "探路者",
        PluginNeed.Travel => "探路者、SPARROW 或 MappingTheRealm",
        PluginNeed.Navex => "Navex",
        PluginNeed.Vnav => "vnavmesh",
        PluginNeed.Duty => "AutoDuty",
        PluginNeed.Quest => "Questionable",
        PluginNeed.Dredgen => "DREDGEN",
        PluginNeed.Boss => "原版 BossMod 或 BossMod Reborn",
        // Recognise quest/duty submissions without suggesting those plugins as PvE rotations.
        PluginNeed.CastSource or PluginNeed.Rotation => "WrathCombo、原版 BossMod 或 BossMod Reborn",
        PluginNeed.Healer => "WrathCombo 或原版 BossMod",
        PluginNeed.Navigation => "SPARROW、Navex、vnavmesh 或 MappingTheRealm",
        _ => throw new ArgumentOutOfRangeException(nameof(need)),
    };

    internal string? Missing(PluginNeed need, PluginNeed also = PluginNeed.None)
    {
        if (need == PluginNeed.None || (Loaded & need) != 0)
            return also == PluginNeed.None ? null : Missing(also);
        if (need == PluginNeed.CastSource) need = PluginNeed.Rotation;
        if ((Loaded & also) != 0) also = PluginNeed.None;
        var installed = (Installed & need) != 0;
        var name = Name(need);
        if (need == PluginNeed.Dredgen && !installed)
            return "请下载 DREDGEN 插件包，在卫月中安装并启用。";
        if (also != PluginNeed.None)
        {
            if (installed != ((Installed & also) != 0)) return Missing(need) + Missing(also);
            var other = Name(also);
            name += other.Contains("或") ? $" 和（{other}）" : $" 和 {other}";
        }
        // API 15 exposes IsLoaded, not the reason a plugin has not loaded.
        var hint = installed
            ? $"需要 {name}。已安装的插件尚未加载，请在卫月检查启用和加载状态。"
            : $"缺少 {name}，请在卫月插件安装器中搜索、下载并启用。";
        return (need == PluginNeed.Reborn || also == PluginNeed.Reborn) && (Loaded & PluginNeed.Original) != 0
            ? hint + "切换时只启用一个版本的 BossMod。" : hint;
    }
}
