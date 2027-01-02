using System.Reflection;

namespace LocalToolkit;

// A null hint leaves the live adapter's status in charge. Being loaded never
// proves that a hook, an IPC lease or an event subscription succeeded.
internal readonly record struct PvpPluginHints(string? Wrath, string? Boss, string? Reborn, string? Report)
{
    internal readonly record struct Provider(string Name, Version Version, bool Loaded,
        bool Outdated = false, bool Banned = false);

    private const string Retry = "暂时无法读取卫月插件列表，稍后自动重试。";
    internal static PvpPluginHints Unknown => new(Retry, Retry, null, Retry);
    private enum State { Missing, Blocked, Outdated, Incompatible, Installed }

    internal static PvpPluginHints Inspect(IEnumerable<Provider> installed, Func<AssemblyName, bool> supportsReport)
    {
        var providers = installed.ToArray();
        static bool BossPlugin(Provider p) => p.Name is "BossMod" or "BossModReborn";
        var bosses = providers.Where(BossPlugin).ToArray();
        var wrath = Hint(providers.Where(p => p.Name == "WrathCombo"),
            "WrathCombo 1.0.4.29", p => p.Version is { Major: 1, Minor: 0, Build: 4, Revision: 29 });
        // Auto-targeting checks method fingerprints in BossTargetPriorityAdapter.
        // The stricter event and queue version lists do not apply to that feature.
        var boss = Hint(bosses, "Boss Mod 或 BossMod Reborn", _ => true);
        var reborn = Hint(bosses.Where(p => p.Name == "BossModReborn"),
            "BossMod Reborn 7.5.8.39 或 7.5.8.40", p => p.Version is { Major: 7, Minor: 5, Build: 8, Revision: 39 or 40 });
        if (bosses.Length == 0 || reborn != null && reborn == boss)
            reborn = "此项只适配 BossMod Reborn 7.5.8.39 或 7.5.8.40。";
        var report = Hint(bosses, "Boss Mod 7.5.8.25、.26、.29 或 BossMod Reborn 7.5.8.37、.39、.40",
            p => supportsReport(new AssemblyName { Name = p.Name, Version = p.Version }));
        return new(wrath, boss, reborn, report);
    }

    private static string? Hint(IEnumerable<Provider> choices, string required, Func<Provider, bool> supports)
    {
        // An enabled compatible provider wins over inactive or unsupported copies.
        Provider? best = null;
        var state = State.Missing;
        foreach (var p in choices)
        {
            if (p.Loaded && supports(p)) return null;
            var candidate = p.Banned ? State.Blocked : p.Outdated ? State.Outdated :
                !supports(p) ? State.Incompatible : State.Installed;
            if (candidate <= state) continue;
            state = candidate;
            best = p;
        }
        if (best is not { } found)
            return $"如需此联动，请在卫月插件安装器中下载安装并启用 {required}。";
        var name = found.Name switch
        {
            "BossModReborn" => "BossMod Reborn",
            "BossMod" => "Boss Mod",
            _ => "WrathCombo"
        };
        if (found.Banned) return $"{name} 已被卫月禁用，当前无法联动。";
        if (found.Outdated) return $"{name} 与当前卫月不兼容，请在插件安装器中检查更新。";
        if (state == State.Incompatible) return $"已安装 {name} {found.Version}。此联动需 {required}，请在卫月核对版本。";
        return $"{name} 已安装但未加载。请在卫月的「已安装」中启用，若已启用请检查加载错误。";
    }
}
