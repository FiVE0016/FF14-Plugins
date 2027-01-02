namespace LocalToolkit;

public sealed partial class Configuration
{
    // Store stable cue identifiers. Reordering never moves the associated
    // volume, interval, enabled flag, file or game sound between events.
    // Configuration.Copy may share this snapshot as every edit replaces it.
    private RadarCue[]? radarSoundOrder;

    public int[] PvpRadarSoundPriority
    {
        get
        {
            var order = RadarSoundOrder;
            var ids = new int[order.Length];
            for (var i = 0; i < order.Length; ++i) ids[i] = (int)order[i];
            return ids;
        }
        set
        {
            radarSoundOrder = null;
            if (value == null || value.Length != PvpRadarAlert.DefaultOrder.Length) return;
            var seen = RadarCue.None;
            var order = new RadarCue[value.Length];
            for (var i = 0; i < value.Length; ++i)
            {
                var cue = (RadarCue)value[i];
                if (!PvpRadarAlert.DefaultOrder.Contains(cue) || (seen & cue) != 0) return;
                order[i] = cue;
                seen |= cue;
            }
            radarSoundOrder = order;
        }
    }

    internal ReadOnlySpan<RadarCue> RadarSoundOrder => radarSoundOrder == null
        ? PvpRadarAlert.DefaultOrder : radarSoundOrder;
    internal bool RadarSoundOrderIsDefault => RadarSoundOrder.SequenceEqual(PvpRadarAlert.DefaultOrder);

    internal void MoveRadarSound(int from, int to)
    {
        var order = RadarSoundOrder;
        if ((uint)from >= order.Length || (uint)to >= order.Length || from == to) return;
        var moved = order.ToArray();
        if (from < to) Array.Copy(moved, from + 1, moved, from, to - from);
        else Array.Copy(moved, to, moved, to + 1, from - to);
        moved[to] = order[from];
        radarSoundOrder = moved;
    }

    internal void ResetRadarSoundOrder() => radarSoundOrder = null;
}
