using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    // A base can change factions between matches. Match this frame's two
    // families of company markers to the surveyed area, never its array index.
    internal static int BaseFaction(PvpMapFrame frame, PvpBaseZone region)
    {
        if (PvpBaseZones.For(frame.Zone).Length != 3) return -1;
        var team = -1;
        foreach (ref readonly var row in frame.Field.AsSpan())
        {
            if (row.Person || !region.Contains(row.World)) continue;
            var id = PvpFieldReader.BaseIcon(row.IconId) ? row.IconId : row.SecondaryIconId;
            var faction = id switch
            {
                >= 60572 and <= 60574 => (int)id - 60572,
                >= 60597 and <= 60599 => (int)id - 60597,
                _ => -1,
            };
            if (faction < 0) continue;
            if (team >= 0 && team != faction) return -1;
            team = faction;
        }
        return team;
    }

    // ImGui uses AABBGGRR. Darken each channel independently, leaving the
    // terrain visible through the fill. The rim follows the user's palette.
    internal static uint BaseFill(uint color) => 0x8C000000u | ((color & 0xFEFEFEu) >> 1);

    private const int MaxBaseEdges = 256;
    private const int RadarSides = 96;

    private static void DrawBases(ImDrawListPtr draw, PvpMapFrame frame, PvpMapProjection camera,
        Vector2 min, Vector2 max, PvpRadarColors palette, RadarAxes? axes, float disk)
    {
        var zones = PvpBaseZones.For(frame.Zone);
        if (zones.IsEmpty || !(camera.PixelsPerMeter > 0)) return;
        Span<Vector2> outline = stackalloc Vector2[MaxBaseEdges];
        for (var i = 0; i < zones.Length; i++)
        {
            ref readonly var region = ref zones[i];
            var at = FieldPoint(region.Center, camera, axes);
            var r = region.Radius * camera.PixelsPerMeter;
            var bound = region.Square ? r * MathF.Sqrt(2) : r;
            if (!Overlaps(at, bound, min, max)) continue;
            var distance = disk > 0 ? Vector2.Distance(at, camera.Midpoint) : 0;
            if (disk > 0 && distance >= disk + bound) continue;

            var team = BaseFaction(frame, region);
            var ink = CompanyColor(team, palette);
            var fill = PvpRadarColors.Opacity(palette.BaseTint(team), 140);
            if (zones.Length == 2 && frame.HomeSide is 1 or 2)
            {
                ink = frame.HomeSide == i + 1 ? palette.Ally : palette.Enemy;
                fill = BaseFill(ink);
            }
            // A close zoom can put the entire radar inside a single base.
            // The clipping boundary must not acquire a team-colored outline.
            if (disk > 1 && distance + disk <= r)
            {
                draw.AddCircleFilled(camera.Midpoint, disk - 1, fill, RadarSides);
                continue;
            }

            var count = 4;
            if (region.Square)
            {
                var x = axes?.Screen(Vector2.UnitX) * r ?? new Vector2(r, 0);
                var z = new Vector2(-x.Y, x.X);
                outline[0] = at - x - z;
                outline[1] = at + x - z;
                outline[2] = at + x + z;
                outline[3] = at - x + z;
            }
            else
            {
                // Chord error below a quarter pixel until the upper zoom cap.
                count = Math.Clamp((int)MathF.Ceiling(MathF.PI * MathF.Sqrt(2 * r)), 24, MaxBaseEdges);
                for (var j = 0; j < count; ++j)
                {
                    var (sin, cos) = MathF.SinCos(MathF.Tau * j / count);
                    outline[j] = at + new Vector2(cos, sin) * r;
                }
            }

            var edge = PvpRadarColors.Opacity(ink, 216);
            if (disk > 0 && distance + bound + 2 > disk)
                DrawClippedBase(draw, outline[..count], camera.Midpoint, disk, fill, edge);
            else
            {
                draw.AddConvexPolyFilled(ref outline[0], count, fill);
                draw.AddPolyline(ref outline[0], count, edge, ImDrawFlags.Closed, 1.2f);
            }
        }
    }

    // The native minimap and radar use a circular mask. Intersect the fill
    // with its inscribed polygon, keeping only original edges for the rim.
    private static void DrawClippedBase(ImDrawListPtr draw, ReadOnlySpan<Vector2> outline,
        Vector2 center, float disk, uint fill, uint edge)
    {
        if (disk <= 2) return;
        Span<Vector2> src = stackalloc Vector2[MaxBaseEdges + RadarSides];
        Span<Vector2> dst = stackalloc Vector2[MaxBaseEdges + RadarSides];
        var n = outline.Length;
        outline.CopyTo(src);
        var limit = (disk - 1) * MathF.Cos(MathF.PI / RadarSides);
        for (var side = 0; side < RadarSides; ++side)
        {
            var (sin, cos) = MathF.SinCos((side + .5f) * MathF.Tau / RadarSides);
            var normal = new Vector2(cos, sin);
            var a = src[n - 1];
            var da = Vector2.Dot(a - center, normal) - limit;
            var written = 0;
            for (var j = 0; j < n; ++j)
            {
                var b = src[j];
                var db = Vector2.Dot(b - center, normal) - limit;
                if (da < 0 && db > 0 || da > 0 && db < 0)
                    dst[written++] = Vector2.Lerp(a, b, da / (da - db));
                if (db <= 0) dst[written++] = b;
                a = b;
                da = db;
            }
            if (written < 3) return;
            n = written;
            var temp = src;
            src = dst;
            dst = temp;
        }
        draw.AddConvexPolyFilled(ref src[0], n, fill);
        for (var i = 0; i < outline.Length; ++i)
        {
            var a = outline[i];
            var b = outline[(i + 1) % outline.Length];
            if (PvpTerrain.ClipDisk(ref a, ref b, center, disk - 1.6f))
                draw.AddLine(a, b, edge, 1.2f);
        }
    }
}
