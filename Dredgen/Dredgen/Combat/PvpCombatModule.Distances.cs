namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    // The render callback samples the native zoom. The rotation only reads a complete
    // territory/radius pair and never touches game UI nodes.
    private sealed record Lens(uint Zone, float Radius);
    private volatile Lens? distanceLens;
    private int lensFrame = -1;

    private void ReadLens(uint zone, float measured = 0)
    {
        if (UsesCrystalMini(zone)) return;
        var frame = Dalamud.Bindings.ImGui.ImGui.GetFrameCount();
        if (!(measured > 0))
        {
            if (lensFrame == frame && distanceLens?.Zone == zone) return;
            measured = MiniMapRange(zone);
        }
        lensFrame = frame;
        RememberLens(zone, measured);
    }

    private void RememberLens(uint zone, float measured)
    {
        if (zone == 0 || !(measured > 0) || !float.IsFinite(measured)) return;
        var old = distanceLens;
        if (old == null || old.Zone != zone || old.Radius != measured)
            distanceLens = new(zone, measured);
    }

    internal void SampleDistanceLens(Configuration cfg, bool settingsOpen)
    {
        if (gameGui == null) return;
        var zone = PvPMapZone;
        if (zone == 0) return;
        var dash = cfg.PvpDash;
        if (!settingsOpen && !cfg.PvpDistances.NeedsMinimap &&
            dash.NearMode != PvpRangeMode.Minimap && dash.ThreatMode != PvpRangeMode.Minimap &&
            dash.EscapeMode != PvpRangeMode.Minimap && dash.SafetyGainMode != PvpRangeMode.Minimap) return;
        ReadLens(zone);
    }

    internal float MeasuredMinimapRange
    {
        get
        {
            var zone = PvPMapZone;
            if (UsesCrystalMini(zone)) return Preferences.Current.PvpMap.CrystalRange;
            var lens = distanceLens;
            return lens != null && lens.Zone == zone ? lens.Radius : 0;
        }
    }

    internal float DistanceFor(PvpRangeMode mode, float custom)
    {
        if (mode == PvpRangeMode.Custom) return custom;
        var job = mode == PvpRangeMode.Job ? CurrentJob : 0;
        return Preferences.Current.ResolveDistance(mode, custom, job, RadarBasicRange(job), MeasuredMinimapRange);
    }
}
