namespace LocalToolkit;

// Immutable so a failed preference save cannot mutate the live settings.
public sealed record RadarTone
{
    public int Volume
    {
        get;
        init => field = Math.Clamp(value, 0, 100);
    } = 100;
    public int IntervalMs
    {
        get;
        init => field = value <= 0 ? 0 : Math.Clamp(value, 100, 60000);
    }
    public string FileName
    {
        get;
        init => field = string.IsNullOrWhiteSpace(value) ? "" : Path.GetFileName(value);
    } = "";
    public string ClipId
    {
        get;
        init => field = value is { Length: 64 } && value.All(char.IsAsciiHexDigit) ? value.ToLowerInvariant() : "";
    } = "";
    public bool UseFile { get; init; }
    // Keep the user's import intact while selecting a built-in sound.
    public string PackId { get; init => field = SoundPack.Find(value)?.Id ?? ""; } = "";
    internal static RadarTone Periodic => new() { IntervalMs = 1000 };
}

public sealed partial class Configuration
{
    public bool PvpRadarLockedSound { get; set; } = true;
    public int PvpRadarLockedSoundId
    {
        get;
        set => field = value is >= 1 and <= RadarSoundCount ? value : 6;
    } = 6;

    public RadarTone PvpRadarEnterTone { get; set => field = value ?? new(); } = new();
    public RadarTone PvpRadarExitTone { get; set => field = value ?? new(); } = new();
    public RadarTone PvpRadarStayTone { get; set => field = value ?? RadarTone.Periodic; } = RadarTone.Periodic;
    public RadarTone PvpRadarBlockedTone { get; set => field = value ?? RadarTone.Periodic; } = RadarTone.Periodic;
    public RadarTone PvpRadarLockedTone { get; set => field = value ?? new(); } = new();

    internal RadarCue RadarCues => !PvpRadarSound || !PvpRadar || !PvpTacticalHud ? RadarCue.None :
        (PvpRadarEnterSound && PvpRadarEnterTone.Volume > 0 ? RadarCue.Enter : RadarCue.None) |
        (PvpRadarExitSound && PvpRadarExitTone.Volume > 0 ? RadarCue.Exit : RadarCue.None) |
        (PvpRadarStaySound && PvpRadarStayTone.Volume > 0 ? RadarCue.Stay : RadarCue.None) |
        (PvpRadarBlockedSound && PvpRadarBlockedTone.Volume > 0 ? RadarCue.Blocked : RadarCue.None) |
        (PvpRadarLockedSound && PvpRadarLockedTone.Volume > 0 ? RadarCue.Locked : RadarCue.None);

    internal RadarTone Tone(RadarCue cue)
    {
        var raw = RawTone(cue);
        return raw.UseFile && SoundPack.Find(raw.PackId) is { } entry
            ? raw with { ClipId = entry.Id, FileName = entry.Label } : raw;
    }

    internal RadarTone RawTone(RadarCue cue) => cue switch
    {
        RadarCue.Enter => PvpRadarEnterTone,
        RadarCue.Exit => PvpRadarExitTone,
        RadarCue.Stay => PvpRadarStayTone,
        RadarCue.Blocked => PvpRadarBlockedTone,
        RadarCue.Locked => PvpRadarLockedTone,
        _ => throw new ArgumentOutOfRangeException(nameof(cue))
    };

    internal int SoundId(RadarCue cue) => cue switch
    {
        RadarCue.Enter => PvpRadarSoundId,
        RadarCue.Exit => PvpRadarExitSoundId,
        RadarCue.Stay => PvpRadarStaySoundId,
        RadarCue.Blocked => PvpRadarBlockedSoundId,
        RadarCue.Locked => PvpRadarLockedSoundId,
        _ => throw new ArgumentOutOfRangeException(nameof(cue))
    };

    internal void SetTone(RadarCue cue, RadarTone tone)
    {
        switch (cue)
        {
            case RadarCue.Enter: PvpRadarEnterTone = tone; break;
            case RadarCue.Exit: PvpRadarExitTone = tone; break;
            case RadarCue.Stay: PvpRadarStayTone = tone; break;
            case RadarCue.Blocked: PvpRadarBlockedTone = tone; break;
            case RadarCue.Locked: PvpRadarLockedTone = tone; break;
            default: throw new ArgumentOutOfRangeException(nameof(cue));
        }
    }

    internal void SetRadarPack(RadarCue cue, string id)
    {
        var entry = SoundPack.Find(id) ?? throw new ArgumentException("找不到默认音效。");
        SetTone(cue, RawTone(cue) with { UseFile = true, PackId = entry.Id });
    }
}
