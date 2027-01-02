namespace LocalToolkit;

public enum PvpMinimapInfoSide { Auto, Top, Bottom, Left, Right }

// Immutable so an edited configuration can safely share the previous map snapshot.
// Neither replacing a map nor resetting its appearance may change the radar or combat gates.
public sealed record PvpMapSettings
{
    internal static readonly PvpMapSettings Default = new();
    internal const int RangeMin = 1, RangeMax = 1000;
    internal const int MaxInfoGap = 300;
    internal const int IntervalMin = 1, IntervalMax = 10;
    internal const float WidthMin = .5f, WidthMax = 4f;

    public bool ReplaceMap { get; init; } = true;
    public bool LargeFollowCamera { get; init; }
    public bool ReplaceMinimap { get; init; } = true;
    public bool CrystalIndependent { get; init; } = true;
    public bool CrystalCapture { get; init; } = true;
    public bool CrystalRoute { get; init; } = true;
    public bool CrystalWheel { get; init; } = true;
    public bool SwitchButton { get; init; } = true;
    public bool FieldMarkers { get; init; } = true;
    public bool FieldDiagnostics { get; init; } = true;
    public int SiteScale { get; init => field = Math.Clamp(value, 35, 100); } = 60;
    public bool ControlAreas { get; init; } = true;
    public float TriangleAbove { get; init => field = PvpAwareness.HeightLimit(value); } = PvpAwareness.DefaultHeight;
    public float TriangleBelow { get; init => field = PvpAwareness.HeightLimit(value); } = PvpAwareness.DefaultHeight;
    public bool ShowFootprint { get; init; } = true;
    public int CrystalRange { get; init => field = Math.Clamp(value, RangeMin, RangeMax); } = 39;
    public int MinimapRange { get; init => field = Math.Clamp(value, RangeMin, RangeMax); } = 100;
    public bool SquareMinimap { get; init; }
    public PvpMinimapInfoSide MinimapInfoSide
    {
        get;
        init => field = Enum.IsDefined(value) ? value : PvpMinimapInfoSide.Auto;
    }
    public int MinimapInfoGap { get; init => field = Math.Clamp(value, 0, MaxInfoGap); }
    public bool ShowContours { get; init; } = true;
    public bool ShowLower { get; init; } = true;
    public bool ShowBoundaries { get; init; } = true;
    public bool ShowCliffs { get; init; } = true;
    public int ContourInterval { get; init => field = Math.Clamp(value, IntervalMin, IntervalMax); } = 1;

    private static float Width(float value, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, WidthMin, WidthMax) : fallback;

    public float LineWidth { get; init => field = Width(value, .8f); } = .8f;
    public float MajorWidth { get; init => field = Width(value, 1.3f); } = 1.3f;
    public float BoundaryWidth { get; init => field = Width(value, 1.5f); } = 1.5f;
    public float CliffWidth { get; init => field = Width(value, 2f); } = 2f;
}
