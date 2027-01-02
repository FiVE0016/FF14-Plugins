namespace LocalToolkit;

// Null means inherit. Explicit false keeps the original even if a parent uses a file.
// The file selection is remembered when switching sources.
public sealed record LimitSoundChoice
{
    public bool? UseFile { get; init; }
    public string PackId { get; init => field = SoundPack.Find(value)?.Id ?? ""; } = "";
    public string ClipId
    {
        get;
        init => field = value is { Length: 64 } && value.All(char.IsAsciiHexDigit) ? value.ToLowerInvariant() : "";
    } = "";
    public string FileName
    {
        get;
        init => field = string.IsNullOrWhiteSpace(value) ? "" : Path.GetFileName(value);
    } = "";
    public int? Volume
    {
        get;
        init => field = value is int n ? Math.Clamp(n, 0, 100) : null;
    }
    internal static readonly LimitSoundChoice Empty = new();
}

public sealed partial class Configuration
{
    public bool PvpLimitSoundEnabled { get; set; } = true;
    public Dictionary<int, LimitSoundChoice> PvpLimitSounds { get; set => field = value ?? []; } = [];
    public bool PvpLimitUseSoundEnabled { get; set; } = true;
    public Dictionary<int, LimitSoundChoice> PvpLimitUseSounds { get; set => field = value ?? []; } = [];

    internal static int LimitRole(int job) => job switch
    {
        19 or 21 or 32 or 37 => -1,
        24 or 28 or 33 or 40 => -2,
        20 or 22 or 30 or 34 or 39 or 41 => -3,
        23 or 31 or 38 => -4,
        25 or 27 or 35 or 42 => -5,
        _ => 0,
    };

    internal LimitSoundSettings LimitProfile(bool use) => new(this, use);
    // Old saves and existing callers address the charging cue.
    internal LimitSoundChoice LimitChoice(int scope) => LimitProfile(false).LimitChoice(scope);
    internal RadarTone LimitTone(int scope) => LimitProfile(false).LimitTone(scope);
    internal (int File, int Volume) LimitSources(int scope) => LimitProfile(false).LimitSources(scope);
    internal void SetLimitClip(int scope, string id, string name) => LimitProfile(false).SetLimitClip(scope, id, name);
    internal void SetLimitSource(int scope, bool? useFile) => LimitProfile(false).SetLimitSource(scope, useFile);
    internal void SetLimitPack(int scope, string id) => LimitProfile(false).SetLimitPack(scope, id);
    internal void SetLimitVolume(int scope, int? volume) => LimitProfile(false).SetLimitVolume(scope, volume);
    internal void ResetLimitScope(int scope) => LimitProfile(false).ResetLimitScope(scope);
}

internal readonly struct LimitSoundSettings(Configuration config, bool use)
{
    private Dictionary<int, LimitSoundChoice> Choices => use ? config.PvpLimitUseSounds : config.PvpLimitSounds;
    private static bool ValidLimitScope(int scope) => scope is >= -5 and <= 0 || Configuration.LimitRole(scope) != 0;

    internal LimitSoundChoice LimitChoice(int scope) =>
        Choices.GetValueOrDefault(scope) ?? LimitSoundChoice.Empty;

    internal (int File, int Volume) LimitSources(int scope)
    {
        var role = Configuration.LimitRole(scope);
        var own = LimitChoice(scope);
        var parent = LimitChoice(role);
        return (own.UseFile.HasValue ? scope : parent.UseFile.HasValue ? role : 0,
            own.Volume.HasValue ? scope : parent.Volume.HasValue ? role : 0);
    }

    internal RadarTone LimitTone(int scope)
    {
        if (!ValidLimitScope(scope)) return new();
        var sources = LimitSources(scope);
        var clip = LimitChoice(sources.File);
        var builtin = SoundPack.Find(clip.PackId);
        return new RadarTone
        {
            ClipId = builtin?.Id ?? clip.ClipId, FileName = builtin?.Label ?? clip.FileName,
            UseFile = clip.UseFile == true && (builtin != null || clip.ClipId.Length == 64),
            Volume = LimitChoice(sources.Volume).Volume ?? 100,
        };
    }

    // Preferences.Copy shares the old dictionary. Replace it before publishing
    // any edit, so a failed disk save cannot alter a live selection.
    private void SetLimitChoice(int scope, LimitSoundChoice choice)
    {
        if (!ValidLimitScope(scope)) throw new ArgumentOutOfRangeException(nameof(scope));
        var next = new Dictionary<int, LimitSoundChoice>(Choices);
        if (choice == LimitSoundChoice.Empty) next.Remove(scope);
        else next[scope] = choice;
        if (use) config.PvpLimitUseSounds = next;
        else config.PvpLimitSounds = next;
    }

    internal void SetLimitClip(int scope, string id, string name)
    {
        var next = LimitChoice(scope) with { ClipId = id, FileName = name, UseFile = true, PackId = "" };
        if (next.ClipId.Length != 64 || next.FileName.Length == 0)
            throw new ArgumentException("极限技音效无效。");
        SetLimitChoice(scope, next);
    }

    internal void SetLimitSource(int scope, bool? useFile) =>
        SetLimitChoice(scope, LimitChoice(scope) with { UseFile = useFile, PackId = "" });

    internal void SetLimitPack(int scope, string id)
    {
        var entry = SoundPack.Find(id) ?? throw new ArgumentException("找不到默认音效。");
        SetLimitChoice(scope, LimitChoice(scope) with { UseFile = true, PackId = entry.Id });
    }

    internal void SetLimitVolume(int scope, int? volume) =>
        SetLimitChoice(scope, LimitChoice(scope) with { Volume = volume });

    internal void ResetLimitScope(int scope) => SetLimitChoice(scope, LimitSoundChoice.Empty);
}
