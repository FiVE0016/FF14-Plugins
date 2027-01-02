using Site = LocalToolkit.PvpWorqorSites.Site;

namespace LocalToolkit;

// A hot reload can miss the opening announcement. Only fill gaps for the
// lifetime of the sampled native layers. Never write back to the director.
internal sealed class PvpPublishedObjectives
{
    private Site[]? source;
    private Site[] combined = [];
    private uint territory;
    private long sampled;

    internal void Reset()
    {
        territory = 0;
        source = null;
        combined = [];
    }

    internal Site[] Current(uint zone, Site[] announced, long now) =>
        zone == territory && ReferenceEquals(source, announced) && now - sampled is >= 0 and < 350
            ? combined : announced;

    internal int Update(uint zone, Site[] announced, PvpFieldMarker[] markers, long time)
    {
        if (zone is not (431 or 888 or 1313) || announced.Length >= 15 || markers.Length == 0)
        {
            Reset();
            return 0;
        }
        Span<Site> rows = stackalloc Site[15];
        announced.CopyTo(rows);
        var count = announced.Length;
        var occupied = 0;
        foreach (ref readonly var site in announced.AsSpan())
            if (site.Index is > 0 and <= 15) occupied |= 1 << site.Index;

        foreach (ref readonly var marker in markers.AsSpan())
        {
            if (marker.Person || marker.FromSlot || marker.Dead || marker.EntityId != 0) continue;
            if (!PvpFrontlineObjective.TryPublished(zone, marker.IconId, marker.World, out var site) &&
                !PvpFrontlineObjective.TryPublished(zone, marker.SecondaryIconId, marker.World, out site)) continue;
            if ((occupied & (1 << site.Index)) != 0) continue;
            occupied |= 1 << site.Index;
            rows[count++] = site;
            if (count == rows.Length) break;
        }
        territory = zone;
        sampled = time;
        source = announced;
        if (count == announced.Length) combined = announced;
        else if (!rows[..count].SequenceEqual(combined)) combined = rows[..count].ToArray();
        return count - announced.Length;
    }
}
