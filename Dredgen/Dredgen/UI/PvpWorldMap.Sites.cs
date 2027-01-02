using System.Numerics;
using Dalamud.Bindings.ImGui;
using Site = LocalToolkit.PvpWorqorSites.Site;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    private static uint CompanyColor(int team, PvpRadarColors colors) =>
        team switch { 0 => colors.Maelstrom, 1 => colors.Adder, 2 => colors.Flames, _ => colors.UnknownMark };

    private static uint SiteColor(bool pending, int team, PvpRadarColors colors) =>
        pending ? colors.UpcomingSite : team == -1 ? colors.NeutralSite : CompanyColor(team, colors);

    private static bool Within(Vector2 p, Vector2 min, Vector2 max, Vector2 center, float disk) =>
        p.X >= min.X && p.Y >= min.Y && p.X <= max.X && p.Y <= max.Y &&
        (disk <= 0 || Vector2.DistanceSquared(p, center) <= disk * disk);

    private static bool Overlaps(Vector2 at, float r, Vector2 min, Vector2 max) =>
        float.IsFinite(r) && r > 0 && at.X + r >= min.X && at.X - r <= max.X && at.Y + r >= min.Y && at.Y - r <= max.Y;

    // In a late join the game can publish a symbol before an objective event.
    // Decode its meaning only. Never request a texture or assume an unknown owner.
    internal static bool TryMapSite(uint zone, uint icon, Vector2 world, out Site site)
    {
        site = default;
        if (zone == 431) return PvpFrontlineObjective.TryPublished(zone, icon, world, out site);
        if (zone is not (1313 or 888)) return false;
        var preview = zone == 1313 && icon is >= 60620 and <= 60631;
        if (!preview && icon is not (>= 60585 and <= 60596)) return false;
        var rank = preview ? "SAB"[(int)(icon - 60620) / 4] : "BAS"[(int)(icon - 60585) / 4];
        var team = preview ? -1 : (int)((icon - 60585) % 4) - 1;
        site = new(zone == 1313 ? PvpWorqorSites.IndexAt(world) : 0, world, team, preview, rank);
        return true;
    }

    private static void SiteEdge(ImDrawListPtr draw, Vector2 a, Vector2 b, uint color,
        Vector2 mid, float disk, float width)
    {
        if (disk > 0 && !PvpTerrain.ClipDisk(ref a, ref b, mid, disk - width)) return;
        draw.AddLine(a, b, 0xCB030507, width + 1.6f);
        draw.AddLine(a, b, color, width);
    }

    // Display size stays in screen pixels, independent of the map zoom and
    // of the real control-area dimensions. Both sizes of ice use neutral ink.
    internal static float ResourceRadius(uint zone, char rank, float size)
    {
        var radius = Math.Clamp(4.1f + .65f * size, 5.8f, 12f);
        return (zone, rank) switch
        {
            (554, 'A') => radius * 1.38f,
            (554, 'B') => radius * .85f,
            _ => radius,
        };
    }

    private static void RingArc(ImDrawListPtr draw, Vector2 at, float radius, float start, float end,
        uint ink, float width, Vector2 center, float disk)
    {
        if (!(end > start)) return;
        // Turns start at twelve o'clock, clockwise, even on a camera-following map.
        var from = (start - .25f) * MathF.Tau;
        var to = (end - .25f) * MathF.Tau;
        var steps = Math.Clamp((int)MathF.Ceiling((to - from) * radius / 2.2f), 1, 52);
        if (disk > 0 && Vector2.Distance(at, center) + radius + width + 1 > disk)
        {
            if (disk <= width + 1) return;
            var previous = at + radius * new Vector2(MathF.Cos(from), MathF.Sin(from));
            for (var i = 1; i <= steps; i++)
            {
                var angle = from + (to - from) * i / steps;
                var next = at + radius * new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                SiteEdge(draw, previous, next, ink, center, disk - 1, width);
                previous = next;
            }
            return;
        }
        if (end - start >= 1)
        {
            draw.AddCircle(at, radius, 0xEA030507, steps, width + 1.7f);
            draw.AddCircle(at, radius, ink, steps, width);
            return;
        }
        draw.PathArcTo(at, radius, from, to, steps);
        draw.PathStroke(0xEA030507, ImDrawFlags.None, width + 1.7f);
        draw.PathArcTo(at, radius, from, to, steps);
        draw.PathStroke(ink, ImDrawFlags.None, width);
    }

    // Anchor dots to the end of the arc so a changing HP or timer removes
    // individual dots without sliding the rest around the ring.
    private static void DottedArc(ImDrawListPtr draw, Vector2 at, float r, float start, float end,
        uint color, float width, Vector2 center, float disk, int sectors = 1, bool tiny = false)
    {
        if (!(end > start) || !(r > 0)) return;
        var dot = tiny ? .93f : Math.Clamp(width * .86f, 1.15f, 2.2f);
        // Use a whole number of dots per pad so equal slices meet seamlessly.
        var length = MathF.Tau * r / sectors;
        var slots = tiny ? 7 : sectors * Math.Clamp((int)MathF.Round(length / (dot * 2 + 2.45f)), 1, 192);
        var span = (end - start) * slots;
        var count = Math.Max(1, (int)MathF.Floor(span + .12f));
        var outer = dot + (tiny ? .57f : .85f);
        var clip = disk - outer - .5f;
        if (disk > 0 && clip <= 0) return;
        for (var i = 0; i < count; ++i)
        {
            var turn = count == 1 ? (start + end) * .5f : end - (i + .5f) / slots;
            var angle = (turn - .25f) * MathF.Tau;
            var p = at + r * new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            if (disk > 0 && Vector2.DistanceSquared(p, center) > clip * clip) continue;
            draw.AddCircleFilled(p, outer, 0xEA030507, 10);
            draw.AddCircleFilled(p, dot, color, 10);
        }
    }

    // A location or a pre-activation notice carries no current HP or ownership.
    // Keep the seven dots separate, with a fixed screen size below even small ice.
    internal static void DrawSpawnRing(ImDrawListPtr draw, Vector2 at, uint ink, Vector2 center = default, float disk = 0) =>
        DottedArc(draw, at, 3.4f, 0, 1, ink, 0, center, disk, tiny: true);

    internal static void DrawResourceRing(ImDrawListPtr draw, Vector2 at, float radius, float width,
        float? progress, uint solid, uint remaining, Vector2 center = default, float disk = 0)
    {
        // A missing sample must never become a full solid ring.
        var split = progress is >= 0 and <= 1 ? progress.Value : 0;
        if (split > 0) RingArc(draw, at, radius, 0, split, solid, width, center, disk);
        if (split < 1) DottedArc(draw, at, radius, split, 1, remaining, width, center, disk);
    }

    private static void SiteLabel(ImDrawListPtr draw, Vector2 at, string label, uint ink,
        Vector2 min, Vector2 max, Vector2 center, float disk)
    {
        var extent = .5f * ImGui.CalcTextSize(label);
        if (at.X - extent.X < min.X || at.Y - extent.Y < min.Y ||
            at.X + extent.X + 1 > max.X || at.Y + extent.Y + 1 > max.Y ||
            disk > 0 && Vector2.Distance(at, center) + extent.Length() + 1 > disk) return;
        var p = at - extent;
        if (label.Length > 1)
            draw.AddRectFilled(p, at + extent, 0xBE090807, 2f);
        DredgenTheme.Label(draw, p, ink, label);
    }

    private static void DrawSite(ImDrawListPtr draw, PvpMapFrame frame, Site site, PvpMapProjection camera,
        Vector2 min, Vector2 max, float size, PvpRadarColors palette, RadarAxes? axes, float disk)
    {
        var center = camera.Midpoint;
        var at = FieldPoint(site.Position, camera, axes);
        var r = ResourceRadius(frame.Zone, site.Rank, size);
        var width = Math.Clamp(.95f + size * .065f, 1.15f, 1.7f);
        var damageable = frame.Zone == 554 || frame.Zone == 1273 && site.Rank is 'X' or 'D' or '+';
        var neutral = !damageable && site.Pending ? palette.UpcomingSite : palette.NeutralSite;
        var color = damageable ? neutral : SiteColor(site.Pending, site.Team, palette);
        var pads = PvpCapturePads.Corners(frame.Zone, site);

        if (frame.Display.ControlAreas)
        {
            // Retain the true capture points as small pips without connecting
            // them or changing the progress ring's radius as the map zooms.
            var node = Math.Clamp(size * .21f, 1.35f, 2.25f);
            for (var i = 0; i < pads.Length; ++i)
            {
                var p = FieldPoint(pads[i], camera, axes);
                if (!Within(p, min, max, center, disk) || disk > 0 && Vector2.Distance(p, center) + node + 2 > disk)
                    continue;
                draw.AddCircleFilled(p, node + 1.1f, 0xDA030507, 10);
                draw.AddCircleFilled(p, node, SiteColor(site.Pending, site.PadTeam(i), palette), 10);
            }
            if (frame.Zone == 1273 && site.Rank == ' ')
            {
                // Four short ticks distinguish the actual eight-metre boundary
                // from the compact icon. No second full ring at small zoom.
                var extent = PvpCapturePads.Radius(frame.Zone) * camera.PixelsPerMeter;
                if (extent > r + 5 && Overlaps(at, extent, min, max))
                    for (var i = 0; i < 4; ++i)
                    {
                        var dir = i switch { 0 => Vector2.UnitX, 1 => -Vector2.UnitX, 2 => Vector2.UnitY, _ => -Vector2.UnitY };
                        var edge = at + dir * extent;
                        var offset = new Vector2(dir.Y, -dir.X) * 3;
                        SiteEdge(draw, edge - offset, edge + offset, color, center, disk, width);
                    }
            }
        }

        if (!Overlaps(at, r + 2, min, max) || disk > 0 && Vector2.Distance(at, center) > disk + r) return;
        if (site.Pending)
        {
            DrawSpawnRing(draw, at, palette.UpcomingSite, center, disk);
            return;
        }
        if (!pads.IsEmpty && site.Team == -1)
        {
            // Each confirmed pad occupies one equal slice. Transient pressure
            // cannot turn an unclaimed slice into a captured one.
            for (var i = 0; i < pads.Length; ++i)
            {
                var owner = site.PadTeam(i);
                var start = (float)i / pads.Length;
                var end = (float)(i + 1) / pads.Length;
                if (owner < 0) DottedArc(draw, at, r, start, end, neutral, width, center, disk, pads.Length);
                else RingArc(draw, at, r, start, end, CompanyColor(owner, palette), width, center, disk);
            }
        }
        else DrawResourceRing(draw, at, r, width, site.RingProgress, color, neutral, center, disk);

        if (!Within(at, min, max, center, disk)) return;
        var letter = site.Rank switch
        {
            _ when frame.Zone == 554 => site.RingProgress.HasValue ? null : "?",
            'A' => "A", 'B' => "B", 'S' => "S", 'X' => "X", 'D' => "D", '+' => "+",
            _ => null,
        };
        if (letter != null)
            SiteLabel(draw, at, letter, color, min, max, center, disk);
        else if (!damageable && site.Team != -1 && (disk <= 0 || Vector2.Distance(at, center) + 3 < disk))
        {
            draw.AddCircleFilled(at, 2.9f, 0xE0030507, 12);
            draw.AddCircleFilled(at, 2f, color, 12);
        }

        if (!damageable && site.Owned && site.OwnershipDurationMs >= 1000)
        {
            var seconds = site.OwnershipDurationMs / 1000;
            var h = ImGui.GetFontSize();
            SiteLabel(draw, at + Vector2.UnitY * (r + 2 + h * .5f), $"{seconds / 60}:{seconds % 60:00}",
                color, min, max, center, disk);
        }
    }
}
