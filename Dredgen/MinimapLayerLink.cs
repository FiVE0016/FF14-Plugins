namespace LocalToolkit;

// Compiled into each plugin. Only the owning plugin (AG) publishes or clears
// this primitive. A reader must never retain a reference to the other plugin.
internal static class MinimapLayerLink
{
    private const string Key = "LocalToolkit.Minimap.Order.v1";
    // Both sentinels belong to the overlay only. Never confuse the v1 mode
    // codes (3 = top, 5/6 = bottom) with actual addon depths.
    internal const uint InFrontOfHud = uint.MaxValue - 1;
    internal const uint BehindAll = uint.MaxValue;

    internal static int? Current => AppDomain.CurrentDomain.GetData(Key) is int order and (3 or 4 or 5 or 6)
        ? order : null;
    internal static void Publish(int value) => AppDomain.CurrentDomain.SetData(Key, value);
    internal static void Clear() => AppDomain.CurrentDomain.SetData(Key, null);

    // Forced modes always win over stale native order. Only the original
    // mode and the unlinked case consult the native or saved position.
    internal static (uint Layer, ushort Order) Resolve(uint layer, ushort order, bool standalone) =>
        Current switch
        {
            5 or 6 => (BehindAll, 0),
            3 => (InFrontOfHud, 0),
            4 when layer is 3 or >= 5 => (4u, 0),
            _ => (layer, order),
        };
}
