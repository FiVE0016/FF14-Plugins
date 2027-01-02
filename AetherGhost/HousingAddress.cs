using System.Numerics;

namespace LocalToolkit;

internal readonly record struct HousingDistrict(uint Zone, uint CityZone, uint Hub, string City, string Short, string Name,
    Vector3 Point)
{
    internal string Label => $"{City} · {Name}";

    internal static readonly HousingDistrict[] All =
    [
        new(339, 129, 8, "利姆萨·罗敏萨", "海都", "海雾村", new(-84.0011f, 20.7768f, .03415f)),
        new(340, 132, 2, "格里达尼亚", "森都", "薰衣草苗圃", new(32.9423f, 2.69501f, 30.0329f)),
        new(341, 130, 9, "乌尔达哈", "沙都", "高脚孤丘", new(-144.509f, -1.35059f, -169.659f)),
        new(641, 628, 111, "黄金港", "黄金港", "白银乡", new(47.50471f, 8.461633f, -37.28513f)),
        new(979, 418, 70, "伊修加德", "皇都", "穹顶皓天", new(-63.95592f, 11.17874f, 43.99885f)),
    ];
}

internal readonly record struct HousingAddress(VisitWorld World, HousingDistrict District, int Ward, int Plot)
{
    internal int Division => Plot <= 30 ? 1 : 2;
    internal string HistoryKey => FormattableString.Invariant($"{World.Id}/{District.Zone}/{Ward}/{Plot}");
    internal string Label => $"{World.Name} · {District.Name} {Ward} 区 {Plot} 号";
    internal bool Valid => World.Id != 0 && HousingDistrict.All.Contains(District) &&
        Ward is >= 1 and <= 30 && Plot is >= 1 and <= 60;
    internal bool InWard(uint world, uint zone, int ward) =>
        Valid && world == World.Id && zone == District.Zone && ward == Ward;

    internal static HousingAddress FromKey(string? key, VisitWorld[] worlds)
    {
        if (key?.Split('/') is not [var server, var zone, var ward, var plot] ||
            !uint.TryParse(server, out var worldId) || !uint.TryParse(zone, out var zoneId) ||
            !int.TryParse(ward, out var w) || !int.TryParse(plot, out var p)) return default;
        return new(worlds.FirstOrDefault(x => x.Id == worldId),
            HousingDistrict.All.FirstOrDefault(x => x.Zone == zoneId), w, p);
    }

    internal static HousingAddress Parse(VisitWorld[] worlds, uint home, string text)
    {
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is not (4 or 5)) return default;
        var district = HousingDistrict.All.FirstOrDefault(d =>
            (d.City == parts[1] || d.Short == parts[1] || parts.Length == 4 && d.Name == parts[1]) &&
            (parts.Length == 4 || d.Name == parts[2]));
        static int Number(string s, char suffix)
        {
            if (s.EndsWith(suffix)) s = s[..^1];
            return s.All(char.IsAsciiDigit) && int.TryParse(s, out var n) ? n : 0;
        }
        return new(WorldVisitCatalog.Resolve(worlds, parts[0], home), district,
            Number(parts[^2], '区'), Number(parts[^1], '号'));
    }
}

// Only accepted requests are recorded. Resolve stable IDs against today's world and housing catalogs.
internal static class HousingHistory
{
    internal const int DefaultLimit = 10;

    internal static HousingAddress[] Read(Dictionary<ulong, string[]>? saved, ulong owner, VisitWorld[] worlds,
        int limit = DefaultLimit)
    {
        if (owner == 0 || saved?.GetValueOrDefault(owner) is not { Length: > 0 } entries) return [];
        limit = Math.Max(1, limit);
        var result = new List<HousingAddress>(Math.Min(entries.Length, limit));
        var seen = new HashSet<HousingAddress>();
        foreach (var entry in entries)
        {
            var address = HousingAddress.FromKey(entry, worlds);
            if (!address.Valid || !seen.Add(address)) continue;
            result.Add(address);
            if (result.Count == limit) break;
        }
        return result.ToArray();
    }

    internal static string[] Prepend(HousingAddress[] previous, HousingAddress address, int limit = DefaultLimit) =>
        previous.Prepend(address).Distinct().Take(Math.Max(1, limit)).Select(x => x.HistoryKey).ToArray();
}
