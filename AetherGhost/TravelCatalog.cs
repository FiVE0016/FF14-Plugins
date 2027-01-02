using Lumina.Excel;
using Lumina.Excel.Sheets;
using System.Numerics;

namespace LocalToolkit;

internal readonly record struct InnRoom(uint Id, uint City, uint Crystal, string Name, string Town, uint Warp)
{
    internal bool Nearby(uint area) => area == City || (City, area) is (129, 128) or (130, 131) or (132, 133);
    internal string Label => $"{Town} · {Name}";
}

internal static class TravelCatalog
{
    // A city has several districts and some innkeepers have several
    // story-dependent actors. Target the actual room via its zero-gil Warp.
    private static uint MainCrystal(uint room) => room switch
    {
        177 => 8, 178 => 9, 179 => 2, 429 => 70, 629 => 111, 843 => 133, 990 => 182, 1205 => 216,
        _ => 0,
    };

    internal static InnRoom[] Rooms(IEnumerable<Warp> warps, IEnumerable<Aetheryte> crystals)
    {
        var cities = crystals.Where(c => c.IsAetheryte && !c.Invisible && c.Territory.RowId > 0)
            .ToDictionary(c => c.RowId);
        var rooms = new List<InnRoom>();
        foreach (var warp in warps)
        {
            var id = warp.TerritoryType.RowId;
            var crystal = MainCrystal(id);
            if (crystal == 0 || !cities.TryGetValue(crystal, out var city) ||
                warp.WarpCondition.ValueNullable is not { Gil: 0 } || warp.PopRange.RowId == 0 ||
                warp.TerritoryType.ValueNullable is not { } territory || territory.TerritoryIntendedUse.RowId != 2 ||
                territory.ContentFinderCondition.RowId != 0 || territory.IsPvpZone) continue;
            var name = territory.PlaceName.ValueNullable?.Name.ToString();
            var town = city.PlaceName.ValueNullable?.Name.ToString();
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(town))
                rooms.Add(new(id, city.Territory.RowId, crystal, name, town, warp.RowId));
        }
        return rooms.DistinctBy(r => r.Id).OrderBy(r => r.Id).ToArray();
    }

    internal static InnRoom Choose(InnRoom[] rooms, uint preferred, uint area, IReadOnlyDictionary<uint, uint> costs)
    {
        if (preferred != 0) return rooms.FirstOrDefault(r => r.Id == preferred);
        var nearby = rooms.FirstOrDefault(r => r.Id == area || r.Nearby(area));
        if (nearby.Id != 0) return nearby;
        return rooms.Where(r => costs.ContainsKey(r.Crystal)).OrderBy(r => costs[r.Crystal]).ThenBy(r => r.Id).FirstOrDefault();
    }

    internal static string Region(TerritoryType? area)
    {
        var name = area?.PlaceNameRegion.ValueNullable?.Name.ToString().Trim();
        if (string.IsNullOrEmpty(name)) name = area?.PlaceNameZone.ValueNullable?.Name.ToString().Trim();
        return string.IsNullOrEmpty(name) ? "其他地区" : name;
    }

    internal static bool Matches(uint id, string name, string zone, string query) =>
        query.Length == 0 || name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        zone.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        id.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal);

    internal static uint Exact(IEnumerable<(uint Id, string Name)> rows, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        var matches = rows.Where(r => r.Id != 0 && (r.Name.Equals(value, StringComparison.OrdinalIgnoreCase) ||
            r.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == value)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0].Id : 0;
    }

    internal static bool Arrived(uint start, uint goal, uint current, bool transition) =>
        goal != 0 && current == goal && (start != goal || transition);
}

// Inn destinations and the public entrance can be in different city districts.
// The points are used only for approach and for rejecting unrelated actors.
// Sources: Level and the Ul'dah and Kugane planevent layers for missing rows.
internal readonly record struct InnDesk(uint Zone, uint Keeper, Vector3 Position, uint Alternate = 0)
{
    internal static InnDesk For(uint room) => room switch
    {
        177 => new(128, 1000974, new(15.4269f, 39.9939f, 12.4665f)),
        178 => new(130, 1001976, new(29.5261f, 7.45f, -78.3247f)),
        179 => new(132, 1000102, new(23.6972f, -8.0721f, 100.084f)),
        429 => new(418, 1011193, new(84.4492f, 15.0947f, 31.2664f)),
        629 => new(628, 1018981, new(-86.0183f, 20.0742f, -201.4954f)),
        843 => new(819, 1027231, new(65.3848f, 1.716f, 249.836f)),
        990 => new(962, 1037293, new(-101.6975f, 4.3575f, .7842f), 1046835),
        1205 => new(1185, 1048375, new(-166.833f, -14.9972f, 208.323f)),
        _ => default,
    };

    internal bool Matches(uint id, Vector3 position) => id != 0 && (id == Keeper || id == Alternate) &&
        Vector3.DistanceSquared(Position, position) <= 9;

    internal static bool CanRequest(int attempts, bool observed, long elapsed) =>
        !observed && attempts is >= 0 and < 3 && (attempts == 0 || elapsed >= 3000);
}

internal sealed record InnScript(string Entry, string Topic, string[] Lines, string Confirmation)
{
    internal static string Compact(string text) =>
        string.Concat(text.Where(c => !char.IsWhiteSpace(c) && c is not '\u200B' and not '\uFEFF'));

    internal static InnScript? Read(Warp warp, IEnumerable<RawRow> rows)
    {
        if (warp.WarpCondition.ValueNullable is not { Gil: 0 } ||
            warp.TerritoryType.ValueNullable?.TerritoryIntendedUse.RowId != 2) return null;
        var labels = new List<string>();
        var lines = new List<string>();
        foreach (var row in rows)
        {
            var key = row.ReadStringColumn(0).ToString();
            var text = Compact(row.ReadStringColumn(1).ToString());
            if (text.Length == 0) continue;
            if (key.Contains("_A1_") || key.Contains("_A2_"))
            {
                if (text is "去客房" or "移动到休息室" or "去船头小屋") labels.Add(text);
            }
            else if (!key.Contains("_Q1_") && !key.Contains("_Q2_") && !key.Contains("_SYSTEM_"))
                lines.Add(text);
        }
        var topic = Compact(warp.Name.ToString());
        var prompt = Compact(warp.Question.ToString());
        if (prompt.Length == 0) prompt = Compact(warp.WarpLogic.Value.Question.ToString());
        return labels.Count == 1 && lines.Count != 0
            ? new(labels[0], topic is "进行谈话" or "前往休息室" ? topic : "", lines.ToArray(), prompt) : null;
    }

    // The Old Sharlayan greeting begins with a runtime character-name token.
    internal bool MatchesLine(string text)
    {
        var value = Compact(text);
        return value.Length > 0 && Lines.Any(l => value == l ||
            l.StartsWith('，') && l.Length >= 10 && value.EndsWith(l, StringComparison.Ordinal));
    }

    internal string? Dialogue(string speaker, string first, string second)
    {
        if (speaker.Length == 0) return null;
        var body = first == speaker ? second : second == speaker ? first : "";
        return MatchesLine(body) ? body : null;
    }

    internal int Select(string[] choices, bool allowTopic)
    {
        int index = WorldVisitMenu.Unique(Entry, choices);
        return index == -1 && allowTopic && Topic.Length != 0 ? WorldVisitMenu.Unique(Topic, choices) : index;
    }

    // Leave unrelated yes/no prompts alone. Current CN inn scripts use
    // an entry menu followed by dialogue and do not declare a yes/no row.
    internal bool Confirms(string prompt, bool selected, bool warpEvent) =>
        selected && warpEvent && Confirmation.Length != 0 && Compact(prompt) == Confirmation;
}

// Company officers are Level rows. The entrance coordinates are the EventObj
// transforms in s1t1/w1t1 planlive and f1t1 planmap, linked to CustomTalk 721221.
internal readonly record struct CompanyStop(uint Company, string City, string Name, uint Zone, uint Hub,
    uint Barracks, uint Door, Vector3 Entrance, uint Officer, Vector3 Desk)
{
    internal static readonly CompanyStop[] All =
    [
        new(1, "利姆萨·罗敏萨", "黑涡团", 128, 8, 536, 2007527, new(98.022f, 41.28531f, 62.82104f),
            1002388, new(95.7012f, 40.2503f, 74.5613f)),
        new(2, "格里达尼亚", "双蛇党", 132, 2, 534, 2006962, new(-80.21671f, .5000038f, -6.99201f),
            1002394, new(-69.5235f, -.500957f, -9.97581f)),
        new(3, "乌尔达哈", "恒辉队", 130, 9, 535, 2007529, new(-153.2855f, 5.238784f, -98.02731f),
            1002391, new(-144.382f, 4.09996f, -107.22f)),
    ];

    internal bool CanEnter(uint company, uint zone, uint door) =>
        Company != 0 && company == Company && zone == Zone && door == Door;

    internal static bool Confirm(string text, bool requested, bool otherOwner) =>
        requested && !otherOwner && InnScript.Compact(text) == "要进入军营吗？";
}
