using Dalamud.Configuration;

namespace LocalToolkit;

public sealed partial class Configuration : IPluginConfiguration
{
    internal const int CurrentVersion = 18;

    public int Version { get; set; } = CurrentVersion;
    public bool MemoryDiagnosticsEnabled { get; set; } = true;
    public bool MouseClickThrough { get; set; }
    // Replace on load. Populating a shared default would mutate other bindings via init setters.
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace, TypeNameHandling = Newtonsoft.Json.TypeNameHandling.None)]
    public ShortcutBinding InteractKey { get; set => field = value is { Valid: true } ? value : ShortcutBinding.Control; } = ShortcutBinding.Control;
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace, TypeNameHandling = Newtonsoft.Json.TypeNameHandling.None)]
    public ShortcutBinding OriginalMapKey { get; set => field = value is { Valid: true } ? value : ShortcutBinding.AltKey; } = ShortcutBinding.AltKey;
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace, TypeNameHandling = Newtonsoft.Json.TypeNameHandling.None)]
    public ShortcutBinding NorthUpKey { get; set => field = value is { Valid: true } ? value : ShortcutBinding.Control; } = ShortcutBinding.Control;
    public int InterfaceTheme { get; set => field = DredgenTheme.Normalize(value); } = DredgenTheme.Den;
    public Dictionary<string, uint> UiColors { get; set => field = value ?? []; } = [];
    internal const int DefaultTransparency = 5;
    public int UiTransparency
    {
        get;
        set => field = Math.Clamp(value, 5, 85);
    } = DefaultTransparency;
    public HashSet<string> FavoriteTools { get; set; } = new(StringComparer.Ordinal);
    public bool PauseBossTargetInPvp { get; set; } = true;
    public bool PvpSnowBlessing { get; set; } = true;
    public bool WrathPvpMonkFix { get; set; }
    public bool PvpStartEnabled { get; set; }
    public PvpControlMode PvpControl { get; set; } = PvpControlMode.Automatic;
    public bool PvpPauseWrath { get; set; } = true;
    public bool PvpWhiteMageStableCast { get; set; } = true;
    public bool PvpWhiteMageCureArea { get; set; } = true;
    public bool PvpWhiteMageMiracle { get; set; } = true;
    public bool PvpBlackMageArea { get; set; } = true;
    public bool PvpBlackMageElements { get; set; } = true;
    public bool PvpBlackMageDrain { get; set; } = true;
    public bool PvpViperLimit { get; set; } = true;
    public bool PvpNinjaNinjutsu { get; set; } = true;
    public bool PvpNinjaExecution { get; set; } = true;
    public bool PvpMeleeRetreat { get; set; } = true;
    public bool PvpSageEukrasia { get; set; } = true;
    public bool PvpSageToxikon { get; set; } = true;
    public bool PvpSagePhlegma { get; set; } = true;
    public bool PvpSagePneuma { get; set; } = true;
    public bool PvpSageKardia { get; set; } = true;
    public bool PvpSageLinkTiming { get; set; } = true;
    public bool PvpHoldObjective { get; set; } = true;
    public bool PvpTeamAssist { get; set; } = true;
    public bool PvpResourceRead { get; set; } = true;
    public bool PvpComboFollow { get; set; } = true;
    public bool PvpSmartFinisher { get; set; } = true;
    public bool PvpChitenProtection { get; set; } = true;
    public bool PvpFocusDefense { get; set; } = true;
    public bool PvpRecoveryBudget { get; set; } = true;
    public bool PvpCooldownWatch { get; set; } = true;
    public bool PvpBurstWatch { get; set; } = true;
    public bool PvpLockLinks { get; set; } = true;
    public bool PvpFocusLinks { get; set; } = true;
    public bool PvpHighThreat { get; set; } = true;
    public bool PvpThreatDiagnostics { get; set; } = true;
    public bool PvpExecute { get; set; } = true;
    public bool PvpImpactPrediction { get; set; } = true;
    public bool PvpCastSafety { get; set; } = true;
    public bool PvpLimitSafety { get; set; } = true;
    public bool PvpGuardComboRelief { get; set; } = true;
    public bool PvpOffenseRecheck { get; set; } = true;
    public bool PvpMovingSight { get; set; } = true;
    public bool PvpArrivalPriority { get; set; } = true;
    public bool PvpProtectionForecast { get; set; } = true;
    public bool PvpOffenseDiagnostics { get; set; } = true;
    public bool PvpAvoidGuarded { get; set; } = true;
    public bool PvpManualGuard { get; set; }
    public bool PvpBurstAfterGuard { get; set; } = true;
    public bool PvpPredictGuard { get; set; } = true;
    public bool PvpFastCadence { get; set; } = true;
    public bool PvpSmartFocus { get; set; } = true;
    public bool PvpSmartBurst { get; set; } = true;
    public bool PvpSmartLimit { get; set; } = true;
    public bool PvpEnemyWatch { get; set; }
    public bool PvpRetreat { get; set; }
    public bool PvpRadar { get; set; }
    public PvpDistanceSettings PvpDistances { get; set => field = value ?? new(); } = new();
    public PvpMapSettings PvpMap
    {
        get;
        set => field = value ?? new();
    } = new();

    // Keep the two original radar display switches in force for old profiles.
    internal bool WantsTacticalMinimap => PvpMap.ReplaceMinimap && PvpRadar && PvpTacticalHud;
    // Preserve the previous floating map selection when the minimap is not replaced.
    public int PvpMapView { get; set => field = Math.Clamp(value, 0, 2); }
    public RadarStyle PvpRadarStyle
    {
        get;
        set => field = value is RadarStyle.Side or RadarStyle.Compact ? value : RadarStyle.Classic;
    }
    public PvpRadarColors PvpRadarColors
    {
        get;
        set => field = value ?? new();
    } = new();
    public bool PvpShowElixirOutline { get; set; } = true;
    public int PvpRadarSize { get; set; } = 100;
    public bool PvpRadarLocked { get; set; } = true;
    // Position is a fraction of the space remaining around the square. Zero size uses the native anchor.
    public bool PvpCrystalAreaLocked { get; set; }
    public int PvpCrystalAreaSize { get; set; }
    public float PvpCrystalAreaX { get; set; }
    public float PvpCrystalAreaY { get; set; }
    public float PvpRadarX { get; set; } = 100;
    public float PvpRadarY { get; set; } = 45;
    public float PvpRadarAngle { get; set; }
    public bool PvpRadarFollowCamera { get; set; }
    public int PvpRadarRangeOffset
    {
        get;
        set => field = Math.Clamp(value, PvpRadarRange.OffsetMin, PvpRadarRange.OffsetMax);
    }
    public Dictionary<uint, int> PvpRadarRanges { get; set; } = [];

    internal float ResolveDistance(PvpRangeMode mode, float custom, uint job, int basicRange, float measured) =>
        mode switch
        {
            PvpRangeMode.Job => RadarRangeFor(job, basicRange),
            PvpRangeMode.Minimap => measured > 0 && float.IsFinite(measured) ? measured : PvpMap.MinimapRange,
            _ => custom
        };

    internal bool HasRadarRange(uint job) => PvpRadarRanges != null &&
        PvpRadarRanges.TryGetValue(job, out var meters) && meters is >= PvpRadarRange.Min and <= PvpRadarRange.Max &&
        PvpRadarRange.Jobs.Contains(job);

    internal int RadarRangeFor(uint job, int basicRange = 0) => HasRadarRange(job)
        ? PvpRadarRanges[job]
        : PvpRadarRange.Unified(job, basicRange, PvpRadarRangeOffset);

    internal int RotationOffsetFor(uint job, int basicRange = 0) =>
        PvpRadarRange.ActionOffset(job, basicRange, PvpRadarRangeOffset, HasRadarRange(job) ? PvpRadarRanges[job] : 0);

    internal void SetRadarRange(uint job, int meters, int basicRange = 0)
    {
        if (!PvpRadarRange.Jobs.Contains(job)) return;
        // Presence means independent, even if the saved value happens to
        // equal the native range or the current shared value.
        if (meters is < PvpRadarRange.Min or > PvpRadarRange.Max)
            PvpRadarRanges?.Remove(job);
        else
            (PvpRadarRanges ??= [])[job] = meters;
    }

    internal void RestoreRadarRange(uint job, int basicRange) =>
        SetRadarRange(job, PvpRadarRangeOffset == 0 ? 0 : PvpRadarRange.Default(job, basicRange));

    internal void ResetRadarRanges()
    {
        PvpRadarRangeOffset = 0;
        PvpRadarRanges = [];
    }
    public bool PvpRadarSound { get; set; }
    public bool PvpRadarEnterSound { get; set; } = true;
    public bool PvpRadarExitSound { get; set; } = true;
    public bool PvpRadarStaySound { get; set; } = true;
    public bool PvpRadarBlockedSound { get; set; } = true;
    public bool PvpRadarIndependentSounds { get; set; }
    public bool PvpRadarSoundVisibleOnly { get; set; }
    internal const int RadarSoundCount = 16;
    public int PvpRadarSoundId
    {
        get;
        set => field = value is >= 1 and <= RadarSoundCount ? value : 1;
    } = 1;
    public int PvpRadarExitSoundId
    {
        get;
        set => field = value is >= 1 and <= RadarSoundCount ? value : 2;
    } = 2;
    public int PvpRadarStaySoundId
    {
        get;
        set => field = value is >= 1 and <= RadarSoundCount ? value : 3;
    } = 3;
    public int PvpRadarBlockedSoundId
    {
        get;
        set => field = value is >= 1 and <= RadarSoundCount ? value : 4;
    } = 4;
    public bool PvpTacticalHud { get; set; }
    public bool PvpTargeting { get; set; }
    public bool PvpPreferSelected { get; set; } = true;
    public bool PvpPrioritizeElixir { get; set; } = true;
    public bool PvpPursueElixir { get; set; } = true;
    public bool PvpNeutralResources { get; set; } = true;
    public bool PvpFocusFire { get; set; } = true;
    public bool PvpAllSkills { get; set; } = true;
    public bool PvpSmartDash { get; set; } = true;
    public bool PvpAutoDash { get; set; } = true;
    public PvpDashSettings PvpDash
    {
        get;
        set => field = value ?? new();
    } = new();
    public bool PvpWhileSheathed { get; set; } = true;
    public bool PvpMachinistAllAttacks { get; set; } = true;
    public bool PvpMachinistFollow { get; set; } = true;
    public bool PvpMachinistAdvance { get; set; } = true;
    public bool PvpMachinistGuardAdvance { get; set; } = true;
    public bool PvpMachinistStableIcon { get; set; } = true;
    public bool PvpMountProtection { get; set; } = true;
    public bool PvpMountDiagnostics { get; set; } = true;
    public bool PvpSealRockMount { get; set; }
    public uint PvpSealRockMountId { get; set; }
    public bool PvpSealRockStableIcon { get; set; } = true;
    public bool PvpSummonerLimit { get; set; } = true;
    public bool PvpSummonerComet { get; set; } = true;
    public bool PvpAutoLimit { get; set; } = true;
    public bool PvpGuardianFocusFirst { get; set; } = true;
    public bool PvpPaladinLimit { get; set; } = true;
    public bool PvpWarriorLimit { get; set; } = true;
    public bool PvpWarriorFrontlinePull { get; set; } = true;
    public bool PvpPractice { get; set; }
    public bool PvpAutoRecuperate { get; set; } = true;
    public bool PvpSmartRecovery { get; set; } = true;
    public int PvpHealThreshold { get; set; } = 65;
    public bool PvpAutoPurify { get; set; } = true;
    public bool PvpAutoGuard { get; set; } = true;
    public int PvpGuardThreshold { get; set; } = 25;
    public bool PvpBurstGuard { get; set; } = true;
    public bool PvpSpiteDefense { get; set; } = true;
    public bool PvpNinjaDefense { get; set; } = true;
    public bool PvpNinjaPreheal { get; set; } = true;
    public bool PvpAutoAbilities { get; set; } = true;
    public bool PvpAutoRole { get; set; } = true;
    public bool PvpAutoSprint { get; set; } = true;
    public bool PvpRetreatSprint { get; set; } = true;
    public bool PvpSprintDiagnostics { get; set; } = true;
    public bool PvpAutoElixir { get; set; } = true;

    internal Configuration Copy()
    {
        var copy = (Configuration)MemberwiseClone();
        copy.UiColors = new(UiColors);
        copy.FavoriteTools = new(FavoriteTools ?? [], StringComparer.Ordinal);
        copy.PvpRadarRanges = new(PvpRadarRanges ?? []);
        return copy;
    }
}
