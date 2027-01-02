namespace LocalToolkit;

// Only automatic movement reads these options. Keep snapshots immutable so saving
// a UI edit cannot change a previous preference snapshot or the factory defaults.
public sealed record PvpDashSettings
{
    internal static readonly PvpDashSettings Default = new();

    // Preserve the original JSON keys for approach permission and interval.
    // Retreat, including moves requiring an enemy target, uses the escape options.
    public bool Damage { get; init; } = true;
    public bool Limit { get; init; } = true;
    public bool Protect { get; init; } = true;
    public bool Ally { get; init; } = true;
    public bool Forward { get; init; } = true;
    public bool Backward { get; init; } = true;
    public bool Ground { get; init; } = true;
    public bool Return { get; init; } = true;

    public bool EscapeLow { get; init; } = true;
    public bool EscapeFocus { get; init; } = true;
    public bool EscapeRetreat { get; init; } = true;
    public bool EscapeControl { get; init; } = true;

    private static int Percent(int value) => Math.Clamp(value, 1, 100);
    public int ProtectSelfHp { get; init => field = Percent(value); } = 50;
    public int ProtectAllyHp { get; init => field = Percent(value); } = 70;
    public int EscapeHp { get; init => field = Percent(value); } = 50;
    public int DangerHp { get; init => field = Percent(value); } = 30;
    public int FinishHp { get; init => field = Percent(value); } = 20;
    public int AdvanceHp { get; init => field = Percent(value); } = 45;
    public int ChaseHp { get; init => field = Percent(value); } = 30;
    public int RetreatHp { get; init => field = Percent(value); } = 65;
    public int OnslaughtHp { get; init => field = Percent(value); } = 50;
    public int OnslaughtNearHp { get; init => field = Percent(value); } = 75;

    // Following a live range must not clamp it to, or overwrite, the saved manual value.
    public PvpRangeMode NearMode { get; init => field = PvpRangeSource.Validate(value); }
    public PvpRangeMode ThreatMode { get; init => field = PvpRangeSource.Validate(value); }
    public PvpRangeMode EscapeMode { get; init => field = PvpRangeSource.Validate(value); }
    public PvpRangeMode SafetyGainMode { get; init => field = PvpRangeSource.Validate(value); }
    public int NearRange { get; init => field = Math.Clamp(value, 1, 15); } = 5;
    public int ThreatRange { get; init => field = Math.Clamp(value, 1, 60); } = 30;
    public int EscapeRange { get; init => field = Math.Clamp(value, 1, 30); } = 12;
    public int SectorDegrees { get; init => field = Math.Clamp(value, 30, 180); } = 90;
    public int SafetyGain { get; init => field = Math.Clamp(value, 0, 10); } = 1;
    public int ReturnSeconds { get; init => field = Math.Clamp(value, 1, 10); } = 10;
    public int DamageIntervalMs { get; init => field = Math.Clamp(value, 250, 10000); } = 1250;
    public int DefenseIntervalMs { get; init => field = Math.Clamp(value, 250, 10000); } = 2500;

    // The free Ninja follow-up belongs to the LB family although it spends no gauge.
    internal bool Allows(uint id) => PvpDisplacementCatalog.Get(id).Kind switch
    {
        PvpDisplacementKind.Backstep => Backward,
        PvpDisplacementKind.Enemy => id == 29516 || PvpAllLimits.IsLimit(id) ? Limit : Damage,
        PvpDisplacementKind.Protect => Protect,
        PvpDisplacementKind.Ally => Ally,
        PvpDisplacementKind.Forward => Forward,
        PvpDisplacementKind.Backward => Backward,
        PvpDisplacementKind.Ground => Ground,
        PvpDisplacementKind.Return => Return,
        _ => false,
    };

    internal bool CanReturn(long departure, long now) =>
        Return && now >= departure && now - departure <= ReturnSeconds * 1000L;
}
