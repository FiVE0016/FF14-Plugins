using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace LocalToolkit;

// The marker transform and the addon expose two samples of the zoom. A fixed
// positive first sample must not mask changes to the second one indefinitely.
internal struct PvpMiniZoom
{
    private uint territory, map;
    private ushort addon;
    private float marker, window;
    private bool trackWindow;

    private static bool Valid(float value) => value > 0 && float.IsFinite(value);
    internal static float FirstValid(float first, float second) =>
        Valid(first) ? first : Valid(second) ? second : 0;

    internal float Observe(uint zone, uint mapId, ushort addonId, float primary, float secondary)
    {
        if (territory != zone || map != mapId || addon != addonId)
        {
            this = default;
            territory = zone;
            map = mapId;
            addon = addonId;
        }
        if (Valid(primary) && Valid(secondary))
        {
            if (primary == secondary || primary != marker) trackWindow = false;
            // Switch only after the two sources agreed on the same scale. A pair
            // of unrelated values at startup is not evidence of a zoom change.
            else if (marker == window && window != secondary) trackWindow = true;
        }
        marker = primary;
        window = secondary;
        return trackWindow ? FirstValid(secondary, primary) : FirstValid(primary, secondary);
    }
}

internal sealed unsafe partial class PvpCombatModule
{
    private PvpMiniZoom nativeZoom;
    private long nextZoomReport;
    private (uint Zone, uint Map, uint Layer, float Radius, float Marker, float Window, byte In, byte Out) lastZoomReport;

    private float ReadNativeZoom(AddonNaviMap* window, AgentMap* agent, uint zone)
    {
        if (window == null || agent == null || !window->IsReady || zone == 0) return 0;
        var marker = window->NaviMap.MarkerPositionScaling;
        var addon = window->MarkerPositionScaling;
        var zoom = nativeZoom.Observe(zone, agent->CurrentMapId, window->Id, marker, addon);
        var radius = PvpNativeMaps.RadiusAtZoom(agent, zone, zoom);
        var now = Environment.TickCount64;
        if (now < nextZoomReport || !window->IsVisible) return radius;
        nextZoomReport = now + 1000;
        var plus = ButtonState(window->ZoomInButton);
        var minus = ButtonState(window->ZoomOutButton);
        var sample = (zone, agent->CurrentMapId, window->DepthLayer, MathF.Round(radius, 1), marker, addon, plus, minus);
        if (!lastZoomReport.Equals(sample))
        {
            lastZoomReport = sample;
            log.Information("[PvP] 小地图区域 {Zone}，地图 {Map}，层 {Layer}，标记/窗口缩放 {Marker}/{Addon}，地图比例 {Factor}，换算半径 {Radius} 米，原生放大/缩小 {In}/{Out}。",
                zone, agent->CurrentMapId, window->DepthLayer, marker, addon, agent->CurrentMapSizeFactor,
                MathF.Round(radius, 1), StateText(plus), StateText(minus));
        }
        return radius;
    }

    private static byte ButtonState(AtkComponentButton* button)
    {
        if (button == null || button->OwnerNode == null) return 0;
        if (!PvpNativeMaps.Visible(&button->OwnerNode->AtkResNode)) return 1;
        return button->IsEnabled ? (byte)3 : (byte)2;
    }

    private static string StateText(byte state) => state switch
    {
        3 => "启用", 2 => "禁用", 1 => "隐藏", _ => "未知",
    };
}
