using System.Numerics;
using Side = LocalToolkit.PvpMinimapInfoSide;

namespace LocalToolkit;

internal sealed partial class PvpWorldMap
{
    private readonly record struct MiniInfoLayout(Vector2 Start, Vector2 Step, Vector2 Wrap,
        int Length, Vector2 Cell)
    {
        internal Vector2 At(int i) => Start + (i % Length) * Step + (i / Length) * Wrap;
    }

    // Reserve space for enabled warnings. A new warning must never move the counts
    // or flip the chosen side while the player is trying to read the minimap.
    private static MiniInfoLayout? PlaceMiniInfo(PvpNativeMini mini, PvpMapSettings map,
        int slots, float unit, Vector2 screen, Vector2 size)
    {
        var cell = new Vector2(12.8f, 1.18f) * unit;
        if (slots < 1 || unit <= 0 || size.X < cell.X || size.Y < cell.Y) return null;
        var pitch = cell + new Vector2(.18f, .07f) * unit;
        var center = mini.Center - screen;

        MiniInfoLayout? Place(Side side, bool compact)
        {
            var horizontal = side is Side.Left or Side.Right;
            var reverse = side is Side.Left or Side.Top;
            var along = horizontal ? Vector2.UnitX : Vector2.UnitY;
            var across = horizontal ? Vector2.UnitY : Vector2.UnitX;
            var primary = Vector2.Dot(center, along);
            var space = reverse ? primary : Vector2.Dot(size, along) - primary;
            // The native 218x218 HUD surrounds its 156px disk with compass, zoom,
            // weather and coordinates. Leave that margin clear in manual layouts.
            var margin = compact ? .8f * unit : mini.Radius * (horizontal ? 31 : reverse ? 28 : 34) / 78f;
            var room = space - mini.Radius - margin;
            var extent = Vector2.Dot(cell, along);
            var stride = Vector2.Dot(pitch, along);
            var crossRoom = Vector2.Dot(size, across);
            var crossSize = Vector2.Dot(cell, across);
            var crossStride = Vector2.Dot(pitch, across);
            var lanes = 1 + (int)((crossRoom - crossSize) / crossStride);
            var minimum = (slots + lanes - 1) / lanes;
            var free = room - extent - (minimum - 1) * stride;
            if (free < 0) return null;
            var gap = Math.Min(map.MinimapInfoGap, free);
            var length = compact && horizontal ? minimum :
                Math.Clamp(1 + (int)((room - gap - extent) / stride), minimum, slots);
            var span = ((slots - 1) / length) * crossStride;
            var cross = Vector2.Dot(center, across);
            var backwards = !(compact && horizontal) && cross > crossRoom * .5f;
            var anchor = cross - (compact && horizontal ? mini.Radius * .62f : crossSize * .5f);
            var low = backwards ? span : 0;
            var offset = Math.Clamp(anchor, low, Math.Max(low, crossRoom - crossSize - (backwards ? 0 : span)));
            var distance = mini.Radius + margin + gap;
            var start = screen + along * (primary + (reverse ? -distance - extent : distance)) + across * offset;
            return new(start, along * (reverse ? -stride : stride),
                across * (backwards ? -crossStride : crossStride), length, cell);
        }

        if (map.MinimapInfoSide != Side.Auto && Place(map.MinimapInfoSide, false) is { } chosen) return chosen;
        var left = center.X > size.X * .5f;
        var top = center.Y > size.Y * .5f;
        return Place(left ? Side.Left : Side.Right, true) ?? Place(top ? Side.Top : Side.Bottom, true);
    }
}
