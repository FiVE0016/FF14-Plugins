using System.Numerics;

namespace LocalToolkit;

internal static class PvpCapturePads
{
    // CN y6p1/level/planmap.lgb. For each LVD_gimmick layer the twelve
    // EventObjects (2007457) are paired with sgvf_y6p1_b3766. The three
    // layouts have 3, 4 and 5 corners in instance order, with a distinct
    // orientation at each site. Store the X/Z positions, not an ideal polygon.
    private static readonly Vector2[] Worqor =
    [
        // A1
        new(-48.777f, 12.484f), new(-70.952f, 8.572f), new(-63.250f, 29.734f),
        new(-48.777f, 12.484f), new(-65.439f, 4.714f), new(-73.209f, 21.376f), new(-56.547f, 29.146f),
        new(-48.777f, 12.484f), new(-61.680f, 3.814f), new(-73.936f, 13.298f), new(-68.573f, 28.032f), new(-53.089f, 27.419f),
        // A2
        new(-14.494f, -47.464f), new(-8.665f, -69.214f), new(-30.418f, -63.385f),
        new(-14.494f, -47.464f), new(-5.302f, -63.386f), new(-21.224f, -72.578f), new(-30.416f, -56.656f),
        new(-14.494f, -47.464f), new(-4.733f, -59.563f), new(-13.113f, -72.598f), new(-28.258f, -68.540f), new(-28.997f, -53.061f),
        // A3
        new(41.561f, 26.627f), new(51.075f, 47.036f), new(63.992f, 28.589f),
        new(41.561f, 26.627f), new(44.753f, 44.733f), new(62.858f, 41.540f), new(59.666f, 23.435f),
        new(41.561f, 26.627f), new(41.860f, 42.170f), new(56.658f, 46.770f), new(65.651f, 33.925f), new(56.268f, 21.593f),
        // B1
        new(-68.846f, 141.106f), new(-74.673f, 119.356f), new(-90.597f, 135.280f),
        new(-68.846f, 141.106f), new(-68.846f, 122.722f), new(-87.231f, 122.722f), new(-87.231f, 141.106f),
        new(-68.846f, 141.106f), new(-66.442f, 125.748f), new(-80.217f, 118.649f), new(-91.304f, 129.736f), new(-84.205f, 143.510f),
        // B2
        new(94.101f, 154.362f), new(116.276f, 150.453f), new(101.801f, 133.202f),
        new(94.101f, 154.362f), new(112.416f, 155.964f), new(114.018f, 137.650f), new(95.703f, 136.047f),
        new(94.101f, 154.362f), new(109.191f, 158.096f), new(117.464f, 144.992f), new(107.385f, 132.981f), new(93.045f, 138.853f),
        // B3
        new(118.704f, 23.778f), new(99.202f, 35.036f), new(118.705f, 46.296f),
        new(118.704f, 23.778f), new(100.945f, 28.537f), new(105.704f, 46.295f), new(123.462f, 41.537f),
        new(118.704f, 23.778f), new(103.246f, 25.431f), new(99.954f, 40.574f), new(113.533f, 48.414f), new(125.001f, 37.991f),
        // B4
        new(100.496f, -95.447f), new(98.545f, -117.876f), new(80.093f, -104.967f),
        new(100.496f, -95.447f), new(103.697f, -113.548f), new(85.594f, -116.746f), new(82.393f, -98.644f),
        new(100.496f, -95.447f), new(105.538f, -110.150f), new(93.210f, -119.536f), new(80.362f, -110.548f), new(84.954f, -95.751f),
        // B5
        new(-81.314f, -157.453f), new(-58.797f, -157.451f), new(-70.057f, -176.954f),
        new(-81.314f, -157.453f), new(-63.556f, -152.695f), new(-58.797f, -170.453f), new(-76.556f, -175.211f),
        new(-81.314f, -157.453f), new(-67.101f, -151.156f), new(-56.679f, -162.623f), new(-64.519f, -176.202f), new(-79.661f, -172.910f),
        // B6
        new(-125.521f, -9.850f), new(-127.485f, 12.582f), new(-107.076f, 3.064f),
        new(-125.522f, -9.850f), new(-131.810f, 7.426f), new(-114.533f, 13.714f), new(-108.245f, -3.562f),
        new(-125.522f, -9.850f), new(-133.033f, 3.760f), new(-122.518f, 15.142f), new(-108.307f, 8.516f), new(-110.267f, -6.856f),
        // C1
        new(-154.131f, 119.591f), new(-176.562f, 117.626f), new(-167.045f, 138.037f),
        new(-154.131f, 119.591f), new(-171.407f, 113.302f), new(-177.695f, 130.579f), new(-160.419f, 136.867f),
        new(-154.131f, 119.591f), new(-167.741f, 112.078f), new(-179.123f, 122.594f), new(-172.496f, 136.805f), new(-157.124f, 134.845f),
        // C2
        new(179.588f, 73.868f), new(198.032f, 86.784f), new(199.995f, 64.350f),
        new(179.588f, 73.868f), new(191.405f, 87.951f), new(205.489f, 76.134f), new(193.671f, 62.050f),
        new(179.588f, 73.868f), new(187.618f, 87.178f), new(202.733f, 83.763f), new(204.100f, 68.142f), new(189.808f, 62.154f),
        // C3
        new(73.550f, -212.802f), new(93.051f, -224.060f), new(73.548f, -235.320f),
        new(73.550f, -212.802f), new(91.308f, -217.561f), new(86.550f, -235.319f), new(68.791f, -230.561f),
        new(73.550f, -212.802f), new(89.007f, -214.455f), new(92.299f, -229.598f), new(78.720f, -237.438f), new(67.253f, -227.015f),
    ];

    // CN l1p3/level/planmap.lgb. LVD_gimmick_01 cylinders, in PvpBorderSites
    // index order. The base, cliff and other trigger layers are unrelated.
    private static readonly Vector2[] Border =
    [
        new(0.000f, -139.993f), new(128.993f, 74.474f), new(-126.646f, 73.119f),
        new(134.438f, -134.819f), new(184.438f, -48.217f), new(49.525f, 183.787f),
        new(-50.475f, 183.787f), new(-183.932f, -48.981f), new(-133.932f, -135.584f),
    ];

    // A zero radius means that the data only establishes the pad center.
    internal static float Radius(uint zone) => zone == 1273 ? 8 : 0;

    internal static ReadOnlySpan<Vector2> For(uint zone, PvpWorqorSites.Site site)
    {
        if (site.Pending) return [];
        if (zone == 1273 && site.Rank == ' ' && site.Index is >= 1 and <= 9)
            return Border.AsSpan(site.Index - 1, 1);
        return site.Team == -1 ? Corners(zone, site) : [];
    }

    // Shape remains fixed when the site opens, changes owner or closes.
    // Only For() denotes active, interactable capture pads.
    internal static ReadOnlySpan<Vector2> Corners(uint zone, PvpWorqorSites.Site site)
    {
        if (zone != 1313 || site.Index is < 1 or > 12) return [];
        var start = (site.Index - 1) * 12;
        return site.Rank switch
        {
            'B' => Worqor.AsSpan(start, 3),
            'A' => Worqor.AsSpan(start + 3, 4),
            'S' => Worqor.AsSpan(start + 7, 5),
            _ => []
        };
    }
}
