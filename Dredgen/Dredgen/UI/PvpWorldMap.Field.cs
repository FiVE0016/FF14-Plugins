using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    // The native map is a source of live symbols, never a screen image. Use the same
    // projection as the terrain, including pan/zoom and the minimap's camera rotation.
    internal static Vector2 FieldPoint(Vector2 world, PvpMapProjection camera, RadarAxes? axes) =>
        axes is { } a ? camera.Midpoint + a.Screen(world - camera.Center) * camera.PixelsPerMeter
                      : camera.Project(world);

    internal static bool CoveredByContact(PvpMapFrame frame, PvpFieldMarker marker,
        PvpMapProjection camera, RadarAxes? axes, Vector2 min, Vector2 max, float disk)
    {
        if (!marker.Person || marker.EntityId == 0) return false;
        foreach (ref readonly var actor in frame.Players.AsSpan())
            if (actor.Id == marker.EntityId && actor.Hp > 0)
            {
                var world = new Vector2(frame.Self.X + actor.X, frame.Self.Z + actor.Z);
                return Within(FieldPoint(world, camera, axes), min, max, camera.Midpoint, disk);
            }
        return false;
    }

    private static void DrawMapLabel(ImDrawListPtr draw, Vector2 at, string label, uint color)
    {
        var extent = ImGui.CalcTextSize(label) * .5f;
        draw.AddRectFilled(at - extent - Vector2.UnitX, at + extent + Vector2.UnitX, 0xBE090807, 2f);
        DredgenTheme.Label(draw, at - extent, color, label);
    }

    // These identifiers are display hints only. Unknown positions stay visible,
    // but can never be used to manufacture a team, HP, facing or combat target.
    private static bool RemoteDot(uint id) => PvpMapDots.IsDot(id);

    private static void DrawRemote(ImDrawListPtr draw, Vector2 at, float size, uint color, bool dead)
    {
        var radius = Math.Clamp(size * .32f, 2.55f, 4.45f);
        if (dead)
        {
            var d = new Vector2(radius * .8f);
            var e = new Vector2(d.X, -d.Y);
            draw.AddLine(at - d, at + d, color, 1.7f);
            draw.AddLine(at - e, at + e, color, 1.7f);
            return;
        }
        draw.AddCircle(at, radius, 0xE0000000u, 12, 2.8f);
        draw.AddCircle(at, radius, color, 12, 1.55f);
    }

    private static void DrawMapSymbol(ImDrawListPtr draw, PvpMapFrame frame, uint id, Vector2 world,
        Vector2 at, float size, PvpMapProjection camera, Vector2 min, Vector2 max,
        PvpRadarColors colors, RadarAxes? axes, float disk, ref int unknown,
        Span<Vector2> fallbackSites, ref int fallbackCount)
    {
        if (id is 0 or 60442 or 60561 or 60409 or 60410 or 60411 or 60495 or 60496 or 60497 ||
            PvpBaseZones.IsBaseIcon(frame.Zone, id, world) ||
            id == 60549 && PvpBaseZones.InBase(frame.Zone, world)) return;
        if (RemoteDot(id))
        {
            var friendly = PvpMapDots.Friendly(id);
            var team = friendly && frame.OwnTeam != PvpRadarTeam.Unknown ? (int)frame.OwnTeam - 1 : -1;
            DrawRemote(draw, at, size, friendly && team < 0 ? colors.Ally : CompanyColor(team, colors), false);
            return;
        }
        var label = id switch
        {
            60474 => "A", 60475 => "B", 60476 => "C", 60936 => "D",
            60931 => "1", 60932 => "2", 60933 => "3", 63904 => "4",
            >= 60666 and <= 60668 or >= 60939 and <= 60944 => "M",
            _ => null
        };
        if (label != null)
        {
            DrawMapLabel(draw, at, label, colors.EventLabel);
            return;
        }
        var published = TryMapSite(frame.Zone, id, world, out var site);
        if (published || PvpResourceSpawns.Matches(frame.Zone, id, world))
        {
            // One symbol across both map layers. Prefer the director or actor,
            // then a ranked site, then an unclassified location or preview.
            foreach (ref readonly var current in frame.Sites.AsSpan())
                if (Vector2.DistanceSquared(current.Position, world) <= 4) return;
            for (var i = 0; i < fallbackCount; ++i)
                if (Vector2.DistanceSquared(fallbackSites[i], world) <= 4) return;
            if ((!published || site.Pending) && frame.Zone is 431 or 888 or 1313)
                foreach (ref readonly var row in frame.Field.AsSpan())
                {
                    if (row.Person || Vector2.DistanceSquared(row.World, world) > 4) continue;
                    if (TryMapSite(frame.Zone, row.IconId, row.World, out var primary) && (!published || !primary.Pending) ||
                        TryMapSite(frame.Zone, row.SecondaryIconId, row.World, out var extra) && (!published || !extra.Pending))
                        return;
                }
            if (fallbackCount < fallbackSites.Length) fallbackSites[fallbackCount++] = world;
            if (published) DrawSite(draw, frame, site, camera, min, max, size, colors, axes, disk);
            else DrawSpawnRing(draw, FieldPoint(world, camera, axes), colors.UpcomingSite, camera.Midpoint, disk);
            return;
        }
        // A distinct neutral vector glyph for unclassified events. Never
        // silently drop a live position or fall back to a native image.
        ++unknown;
        var v = new Vector2(Math.Clamp(size * .42f, 2.3f, 4.8f));
        draw.AddRect(at - v, at + v, 0xDB000000, 0, ImDrawFlags.None, 2.8f);
        draw.AddRect(at - v, at + v, colors.UnknownMark, 0, ImDrawFlags.None, 1.35f);
    }

    // Scale by view type, never by whether the large map has a camera heading.
    internal static float MiniFieldUnit(float em) => em * (.51f / .72f);

    internal static void DrawField(ImDrawListPtr draw, PvpMapFrame frame, PvpMapProjection camera,
        Vector2 min, Vector2 max, float unit, PvpRadarColors palette, RadarAxes? axes = null, float disk = 0)
    {
        DrawBases(draw, frame, camera, min, max, palette, axes, disk);
        if (PvpMapSheet.Find(frame.Zone) is not { IsLargeBattle: true }) return;
        var half = Math.Clamp(unit * .72f, 7, 18);
        var size = half * frame.Display.SiteScale / 100f;
        var center = camera.Midpoint;
        foreach (ref readonly var site in frame.Sites.AsSpan())
            DrawSite(draw, frame, site, camera, min, max, size, palette, axes, disk);

        Span<Vector2> fallbackSites = stackalloc Vector2[32];
        int slots = 0, via = 0, direct = 0, outside = 0, other = 0, unknown = 0, fallbackCount = 0;
        for (var pass = 0; pass < 2; pass++)
        foreach (ref readonly var marker in frame.Field.AsSpan())
        {
            if ((marker.Person || RemoteDot(marker.IconId)) != (pass == 1)) continue;
            var covered = CoveredByContact(frame, marker, camera, axes, min, max, disk);
            if (marker.FromSlot)
            {
                ++slots;
                if (covered) ++via;
            }
            var at = FieldPoint(marker.World, camera, axes);
            if (!Within(at, min, max, center, disk))
            {
                if (marker.FromSlot && !covered) ++outside;
                continue;
            }
            if (marker.FromSlot)
            {
                if (!covered) ++direct;
            }
            else ++other;

            if (marker.Person && !covered)
            {
                var color = marker.Team != PvpRadarTeam.Unknown ? CompanyColor((int)marker.Team - 1, palette) :
                    marker.IconId == 0 && !marker.FromSlot ? palette.Ally : palette.UnknownMark;
                DrawRemote(draw, at, half, color, marker.Dead);
            }
            else if (!marker.Person)
                DrawMapSymbol(draw, frame, marker.IconId, marker.World, at, size, camera, min, max, palette, axes, disk, ref unknown, fallbackSites, ref fallbackCount);

            // A linked contact substitutes only for the main symbol. Preserve
            // its secondary cue even when the primary is a hidden base crest.
            if (marker.SecondaryIconId != 0 && marker.SecondaryIconId != marker.IconId &&
                !(RemoteDot(marker.SecondaryIconId) && (marker.Person || RemoteDot(marker.IconId))))
            {
                var offset = at + new Vector2(.55f, -.55f) * half;
                if (!Within(offset, min, max, center, disk)) offset = at;
                // The secondary layer can carry the only live ranked marker.
                // It belongs at the real anchor and needs the normal site size.
                var secondarySize = TryMapSite(frame.Zone, marker.SecondaryIconId, marker.World, out _) ? size : size * .75f;
                DrawMapSymbol(draw, frame, marker.SecondaryIconId, marker.World, offset, secondarySize,
                    camera, min, max, palette, axes, disk, ref unknown, fallbackSites, ref fallbackCount);
            }
        }
        frame.LastDraw = new(slots, via, direct, outside, other, unknown);
    }
}
