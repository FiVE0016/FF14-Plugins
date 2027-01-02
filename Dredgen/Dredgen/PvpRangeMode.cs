namespace LocalToolkit;

public enum PvpRangeMode
{
    Custom,
    Job,
    Minimap
}

internal static class PvpRangeSource
{
    internal static PvpRangeMode Validate(PvpRangeMode mode) =>
        mode is PvpRangeMode.Job or PvpRangeMode.Minimap ? mode : PvpRangeMode.Custom;
}
