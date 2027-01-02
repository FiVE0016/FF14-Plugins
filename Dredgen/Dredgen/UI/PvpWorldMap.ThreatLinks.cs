using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    // Only the observation selects relationships. Project both endpoints from the
    // same moving contact frame as the player markers, never from remote field dots.
    internal static void DrawThreatLinks(ImDrawListPtr draw, PvpCombatModule? combat, uint zone,
        ReadOnlySpan<PvpAwareness.Contact> actors, Vector2 self, float scale, RadarAxes? axes,
        Vector2 min, Vector2 max, float em, PvpRadarColors colors, float disk = 0, PvpMiniLayers? layers = null)
    {
        if (combat?.Threats is not { } view || zone == 0 || zone != combat.ThreatZone ||
            !view.Fresh(Environment.TickCount64)) return;
        var cfg = combat.Preferences.Current;
        if (!cfg.PvpTacticalHud || !(cfg.PvpLockLinks || cfg.PvpFocusLinks || cfg.PvpBurstWatch)) return;
        var clip = draw.CmdHeader.ClipRect;
        min = Vector2.Max(min, new(clip.X, clip.Y));
        max = Vector2.Min(max, new(clip.Z, clip.W));
        bool Visible(Vector2 point, float inset)
        {
            if (!(point.X >= min.X + inset && point.Y >= min.Y + inset &&
                  point.X <= max.X - inset && point.Y <= max.Y - inset)) return false;
            if (disk > 0 && (disk < inset || Vector2.DistanceSquared(self, point) > (disk - inset) * (disk - inset)))
                return false;
            if (layers == null) return true;
            var pad = new Vector2(inset);
            return !(disk > 0 ? layers.WindowCovered(point - pad, point + pad) : layers.Covered(point - pad, point + pad));
        }

        bool Locate(ReadOnlySpan<PvpAwareness.Contact> contacts, uint id, bool enemy, out Vector2 point)
        {
            point = self;
            if (id == 0) return !enemy && Visible(point, 2);
            foreach (ref readonly var c in contacts)
            {
                if (c.Id != id) continue;
                if (c.Hp <= 0 || c.Enemy != enemy) return false;
                var offset = new Vector2(c.X, c.Z);
                point += (axes?.Screen(offset) ?? offset) * scale;
                return Visible(point, 2);
            }
            return false;
        }

        // The recording already caps this to six arrows and three burst markers.
        // Keep strokes under the actual markers, with a gap at both ends.
        var gap = Math.Clamp(.21f * em + 1, 3, 8);
        foreach (ref readonly var link in view.Links)
        {
            if (!(link.Hit ? cfg.PvpFocusLinks : cfg.PvpLockLinks) ||
                !Locate(actors, link.Source, link.Hostile, out var from) ||
                !Locate(actors, link.Target, !link.Hostile, out var to)) continue;
            var delta = to - from;
            var length = delta.Length();
            var available = length - 2 * gap;
            if (available < (link.Hit ? 7 : 4)) continue;
            var direction = delta / length;
            var tint = link.Hostile ? colors.Enemy : colors.Ally;
            var incoming = link.Hit && link.Hostile;
            var stroke = incoming ? 1.65f : link.Hit ? 1.35f : 1f;
            var head = MathF.Min(Math.Clamp(.2f * em, 2.5f, 5f), available * (link.Hit ? .35f : .6f));
            var side = new Vector2(-direction.Y, direction.X) * (.76f * head);
            var a = from + direction * gap;
            var b = to - direction * gap;
            draw.AddLine(a, b, PvpRadarColors.Opacity(tint, (byte)(incoming ? 180 : link.Hit ? 135 : 54)), stroke);
            var ink = PvpRadarColors.Opacity(tint, (byte)(incoming ? 245 : link.Hit ? 220 : 128));
            var tip = Vector2.Lerp(a, b, .85f);
            for (var i = 0; i < (link.Hit ? 2 : 1); i++)
            {
                var tail = tip - direction * head;
                draw.PathLineTo(tail + side);
                draw.PathLineTo(tip);
                draw.PathLineTo(tail - side);
                draw.PathStroke(ink, ImDrawFlags.None, stroke);
                tip -= direction * (1.25f * head);
            }
        }
        if (!cfg.PvpBurstWatch) return;
        var wing = Math.Clamp(.18f * em, 2.6f, 5);
        foreach (var id in view.Bursts)
        {
            if (!Locate(actors, id, true, out var at)) continue;
            // An open caret is distinct from the solid elevation triangles and distance bars.
            var top = at - Vector2.UnitY * (gap * 1.35f + wing + 2.5f);
            if (!Visible(top, wing + 1)) continue;
            draw.PathLineTo(top + new Vector2(-wing, wing * .72f));
            draw.PathLineTo(top);
            draw.PathLineTo(top + new Vector2(wing, wing * .72f));
            draw.PathStroke(colors.Warning, ImDrawFlags.None, 1.8f);
        }
    }
}
