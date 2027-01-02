using LocalToolkit;
using Provider = LocalToolkit.PvpPluginHints.Provider;

internal static class PvpPluginHintsTests
{
    internal static void Run(Action<bool, string> check)
    {
        static PvpPluginHints Inspect(params Provider[] providers) =>
            PvpPluginHints.Inspect(providers, name => (name.Name, name.Version?.Revision) is
                ("BossMod", 29) or ("BossModReborn", 37 or 39 or 40));

        var missing = Inspect();
        check(missing.Wrath?.Contains("下载安装并启用 WrathCombo 1.0.4.29") == true &&
            missing.Boss?.Contains("Boss Mod 或 BossMod Reborn") == true &&
            missing.Reborn?.Contains("BossMod Reborn 7.5.8.39") == true &&
            missing.Report?.Contains("下载安装并启用") == true, "install advice is feature-specific");
        var wrath = new Provider("WrathCombo", new(1, 0, 4, 29), true);
        var boss = new Provider("BossMod", new(7, 5, 8, 29), true);
        var reborn = new Provider("BossModReborn", new(7, 5, 8, 39), true);
        var inactive = Inspect(wrath with { Loaded = false }, boss with { Loaded = false });
        check(inactive.Wrath?.Contains("已安装但未加载") == true && inactive.Boss?.Contains("启用") == true &&
            inactive.Report?.Contains("下载安装") == false, "installed plugins get activation guidance");
        check(Inspect(wrath with { Loaded = false, Outdated = true }).Wrath?.Contains("检查更新") == true &&
            Inspect(wrath with { Loaded = false, Banned = true }).Wrath?.Contains("禁用") == true,
            "unloadable providers do not get ordinary activation advice");
        check(Inspect(wrath with { Version = new(1, 0, 4, 30) }).Wrath?.Contains("核对版本") == true &&
            Inspect(wrath).Wrath == null, "Wrath compatibility is exact");
        var original = Inspect(boss);
        check(original is { Boss: null, Report: null, Reborn: not null }, "original Boss Mod lacks Reborn-only features");
        var older = Inspect(reborn with { Version = new(7, 5, 8, 37) });
        check(older is { Boss: null, Report: null } && older.Reborn?.Contains("核对版本") == true,
            "receipts and Reborn queue use separate compatibility rules");
        check(Inspect(reborn with { Version = new(7, 5, 8, 40) }, wrath) == default,
            "Reborn 40 covers queue, blessing and reports");
        check(Inspect(reborn with { Version = new(7, 5, 8, 41) }) is { Reborn: not null, Report: not null },
            "unknown Reborn builds are not advertised as compatible");
        var newer = boss with { Version = new(7, 5, 8, 30) };
        check(Inspect(newer) is { Boss: null, Report: not null }, "target adapter is independent of receipt versions");
        check(Inspect(newer, reborn, wrath with { Loaded = false }, wrath) == default &&
            Inspect(reborn, newer, wrath) == default, "a usable provider wins regardless of order");
        check(PvpPluginHints.Unknown.Wrath?.Contains("重试") == true &&
            PvpPluginHints.Unknown.Boss?.Contains("下载安装") == false, "failed enumeration never implies absence");
    }
}
