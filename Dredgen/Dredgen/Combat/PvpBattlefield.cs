using System.Numerics;

namespace LocalToolkit;

// Pure display join. Discard the ephemeral object/content keys after the join.
// No distance-based attribution: two players can stand on a single objective.
internal static class PvpBattlefield
{
    internal readonly record struct Identity(uint Entity, ulong ObjectKey, ulong CharacterKey);
    internal readonly record struct Coverage(int Slots, int Linked, int Separate, int Area, int Mini, int Combined);

    internal static PvpFieldMarker[] Merge(ReadOnlySpan<PvpFrontlineProbe.Marker> slots,
        ReadOnlySpan<Identity> nearby, ReadOnlySpan<PvpFieldMarker> field,
        ReadOnlySpan<PvpFieldMarker> area, ReadOnlySpan<PvpFieldMarker> mini, out Coverage stats, PvpMapDots? dots = null)
    {
        var rows = new List<PvpFieldMarker>(slots.Length + field.Length + area.Length + mini.Length);
        var linked = 0;
        foreach (ref readonly var slot in slots)
        {
            uint entity = 0;
            foreach (ref readonly var actor in nearby)
            {
                if (!slot.Matches(actor.ObjectKey, actor.CharacterKey)) continue;
                entity = actor.Entity;
                dots?.SourcePosition(entity, slot.World, enemy: true);
                linked++;
                break;
            }
            rows.Add(new(slot.World, slot.IconId, 0, 0, PvpRadarTeam.Unknown, entity, false)
                { Person = true, FromSlot = true });
        }
        dots?.Complete(field);
        AddLayer(rows, field, dots);
        AddLayer(rows, area, dots);
        AddLayer(rows, mini, dots);
        stats = new(slots.Length, linked, slots.Length - linked, area.Length, mini.Length, rows.Count);
        return rows.ToArray();
    }

    // One-to-one reconciliation within each source. The same pair of coincident
    // icons must survive even when two map lists represent them in different order.
    internal static void AddLayer(List<PvpFieldMarker> rows, ReadOnlySpan<PvpFieldMarker> layer, PvpMapDots? dots = null)
    {
        if (layer.IsEmpty) return;
        dots?.StartLayer();
        var limit = rows.Count;
        Span<bool> used = limit <= 512 ? stackalloc bool[limit] : new bool[limit];
        used.Clear();
        foreach (ref readonly var marker in layer)
        {
            if (!marker.Person && marker.IconId is 60442 or 60561 or 60409 or 60410 or 60411 or 60495 or 60496 or 60497)
                continue;
            var i = 0;
            for (; i < limit; i++)
            {
                if (used[i]) continue;
                var prior = rows[i];
                if (prior.EntityId != 0 && marker.EntityId != 0 && prior.EntityId != marker.EntityId) continue;
                if (prior.IconId != marker.IconId || Vector2.DistanceSquared(prior.World, marker.World) > .01f) continue;
                used[i] = true;
                if (prior.EntityId != 0 && PvpMapDots.IsDot(marker.IconId)) dots?.Reserve(prior.EntityId);
                rows[i] = prior with
                {
                    SecondaryIconId = prior.SecondaryIconId != 0 ? prior.SecondaryIconId : marker.SecondaryIconId,
                    Person = prior.Person || marker.Person,
                    EntityId = prior.EntityId != 0 ? prior.EntityId : marker.EntityId,
                    Team = prior.Team != PvpRadarTeam.Unknown ? prior.Team : marker.Team,
                    Dead = prior.Dead || marker.Dead,
                    Radius = prior.Person || marker.Person ? 0 : Math.Max(prior.Radius, marker.Radius),
                    Published = prior.Published || marker.Published,
                    Tint = marker.Tint != 0 ? marker.Tint : prior.Tint,
                };
                break;
            }
            if (i == limit) rows.Add(marker);
        }
        dots?.RemoveMirrors(rows, limit);
    }
}
