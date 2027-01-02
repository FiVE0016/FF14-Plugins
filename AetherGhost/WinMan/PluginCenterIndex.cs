using Dalamud.Plugin;
using Dalamud.Plugin.Internal.Types.Manifest;

namespace LocalToolkit.WinMan;

internal enum CenterTab { Local, Launcher, Store, Updates, Repositories, Health }

internal sealed record CenterRow(string Key, string Id, string Name, string Author, string Summary,
    string Description, string Version, string State, string Source, string Tags, bool Testing, string? Issue,
    IExposedPlugin? Plugin, PluginCatalog.Installed? Local, PluginCatalog.Entry? Offer)
{
    internal bool Matches(string query)
    {
        bool Has(string? value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        return query.Length == 0 || Has(Name) || Has(Id) || Has(Author) || Has(Summary) || Has(Tags)
            || Has(Source) || Has(State) || Has(Issue);
    }
}

// A view of one host snapshot, keyed by actual installation or by source and offer.
// Never decide whether an upgrade exists by comparing version strings.
internal sealed class PluginCenterIndex
{
    internal readonly CenterRow[] Local, Store, Updates, Health;
    internal readonly PluginCatalog.Snapshot Catalog;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal PluginCenterIndex(PluginCatalog.Snapshot catalog, IEnumerable<IExposedPlugin> plugins)
    {
        Catalog = catalog;
        var all = plugins.ToLookup(p => p.InternalName, Names);
        var details = catalog.Local.ToLookup(p => p.InternalName, Names);
        var upgrades = catalog.Updates.ToLookup(p => p.InternalName, Names);
        T? Unique<T>(IEnumerable<T> items) where T : class => items.Take(2).Count() == 1 ? items.First() : null;
        bool Running(string name) => all[name].Any(p => p.IsLoaded);

        string? Issue(IExposedPlugin p, PluginCatalog.Installed? info)
        {
            if (all[p.InternalName].Count() > 1) return "同一内部名有多个实例，请在原版核对版本和来源。";
            if (p.Manifest?.ScheduledForDeletion == true) return "卫月已安排删除。";
            if (p.IsBanned || p.IsDecommissioned) return "卫月已禁用或停止分发此插件。";
            if (p.IsOutdated) return "与当前卫月 API 不兼容。";
            if (info?.State is "加载失败" or "停用失败" or "依赖异常") return info.State + "，请在原版核对错误。";
            if (p.InternalName is "BossMod" or "BossModReborn" && Running("BossMod") && Running("BossModReborn"))
                return "两版 BossMod 同时加载，请用版本切换只保留一版。";
            if (p.InternalName == "Questionable" && p.Version?.Major == 16)
            {
                if (!Running("BossMod")) return "QST 16 自动任务需要加载原版 BossMod。";
                if (!all["MappingTheRealm"].Any(m => m.IsLoaded && m.Version?.Major >= 2))
                    return "QST 16 自动任务需要加载 MappingTheRealm 2.0 或更新版本。";
            }
            return null;
        }

        CenterRow Installed(IExposedPlugin p)
        {
            var id = p.InternalName;
            var info = all[id].Count() == 1 ? Unique(details[id]) : null;
            var manifest = p.Manifest;
            var issue = Issue(p, info);
            return new($"L:{id}:{manifest?.WorkingPluginId:N}:{p.IsDev}", id, p.Name ?? id, manifest?.Author ?? "",
                manifest?.Punchline ?? "", manifest?.Description ?? "", p.Version?.ToString() ?? "—",
                info?.State ?? (p.IsLoaded ? "已加载" : "未加载"), info?.Source ?? (p.IsDev ? "开发插件" : "未知来源"),
                string.Join(' ', manifest?.Tags ?? []), p.IsTesting, issue, p, info,
                info == null ? null : Unique(upgrades[id]));
        }

        CenterRow Offer(PluginCatalog.Entry row)
        {
            var manifest = row.Remote as IPluginManifest;
            var local = row.Update != null ? Unique(all[row.InternalName]) : null;
            return new($"R:{row.InternalName}:{row.Source}:{row.Version}:{row.Testing}", row.InternalName,
                row.Name ?? row.InternalName, row.Author, row.Punchline, manifest?.Description ?? "", row.Version,
                row.Update == null ? "可安装" : "可更新", row.Source, row.Tags, row.Testing, null, local, null, row);
        }

        Local = all.SelectMany(g => g).Select(Installed).OrderBy(p => p.Name, Names).ThenBy(p => p.Id, Names).ToArray();
        Health = Local.Where(p => p.Issue != null).ToArray();
        Store = catalog.Store.Select(Offer).ToArray();
        Updates = catalog.Updates.Select(Offer).ToArray();
    }

    internal CenterRow[] Rows(CenterTab tab) => tab switch
    {
        CenterTab.Store => Store,
        CenterTab.Updates => Updates,
        CenterTab.Health => Health,
        _ => Local,
    };
}
