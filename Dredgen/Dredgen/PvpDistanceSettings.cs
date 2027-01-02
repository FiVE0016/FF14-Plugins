namespace LocalToolkit;

// Keep custom metres separate from the selected source, including after a job change.
public sealed record PvpDistanceSettings
{
    internal const int Min = 1, Max = 1000;
    public int Mount { get; init => field = Math.Clamp(value, Min, Max); } = 100;
    public int Resource { get; init => field = Math.Clamp(value, Min, Max); } = 100;
    public int Tactical { get; init => field = Math.Clamp(value, Min, Max); } = 100;
    public int Radar { get; init => field = Math.Clamp(value, Min, Max); } = 100;
    public int Guard { get; init => field = Math.Clamp(value, Min, Max); } = 100;

    public PvpRangeMode MountMode { get; init => field = PvpRangeSource.Validate(value); }
    public PvpRangeMode ResourceMode { get; init => field = PvpRangeSource.Validate(value); }
    public PvpRangeMode TacticalMode { get; init => field = PvpRangeSource.Validate(value); }
    public PvpRangeMode RadarMode { get; init => field = PvpRangeSource.Validate(value); }
    public PvpRangeMode GuardMode { get; init => field = PvpRangeSource.Validate(value); }

    // 1.0.0.4 saved a single checkbox. Read it, and write only the new three-way setting.
    public bool ResourceUsesRange
    {
        get => ResourceMode == PvpRangeMode.Job;
        init => ResourceMode = value ? PvpRangeMode.Job : PvpRangeMode.Custom;
    }
    public bool ShouldSerializeResourceUsesRange() => false;

    internal bool NeedsMinimap => MountMode == PvpRangeMode.Minimap || ResourceMode == PvpRangeMode.Minimap ||
        TacticalMode == PvpRangeMode.Minimap || RadarMode == PvpRangeMode.Minimap || GuardMode == PvpRangeMode.Minimap;
}
