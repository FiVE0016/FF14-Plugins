using Dalamud.Configuration;

namespace LocalToolkit;

public sealed class Configuration : IPluginConfiguration
{
    internal const int CurrentVersion = 18;

    public int Version { get; set; } = CurrentVersion;
    // Retain retired PvP fields as opaque JSON for migration and rollback.
    // AETHER GHOST neither interprets nor updates DREDGEN's live settings.
    [Newtonsoft.Json.JsonExtensionData]
    private IDictionary<string, Newtonsoft.Json.Linq.JToken>? legacyFields = null;
    public bool ShowWelcome { get; set; }
    public bool ShowCharacterName { get; set; } = true;
    public bool MemoryDiagnosticsEnabled { get; set; } = true;
    public bool MouseClickThrough { get; set; }
    // Replace on load. Populating a shared default would mutate other bindings via init setters.
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace, TypeNameHandling = Newtonsoft.Json.TypeNameHandling.None)]
    public ShortcutBinding InteractKey { get; set => field = value is { Valid: true } ? value : ShortcutBinding.Control; } = ShortcutBinding.Control;
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace, TypeNameHandling = Newtonsoft.Json.TypeNameHandling.None)]
    public ShortcutBinding SkipIntroKey { get; set => field = value is { Valid: true } ? value : ShortcutBinding.ShiftKey; } = ShortcutBinding.ShiftKey;
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace, TypeNameHandling = Newtonsoft.Json.TypeNameHandling.None)]
    public ShortcutBinding DockKey { get; set => field = value is { Valid: true } ? value : ShortcutBinding.ShiftKey; } = ShortcutBinding.ShiftKey;
    internal const int DefaultTransparency = 5;
    public Dictionary<string, uint> UiColors { get; set; } = [];
    public int UiTransparency
    {
        get;
        set => field = Math.Clamp(value, 5, 85);
    } = DefaultTransparency;
    public string[]? OverviewTools { get; set; }
    public HashSet<string> FavoriteTools { get; set; } = new(StringComparer.Ordinal);
    public bool AutoHideOrderHotbar { get; set; }
    public bool AutoRetryRepositories { get; set; }
    public bool LauncherShowNames { get; set; } = true;
    public bool ManageSystemMenu { get; set; } = true;
    public HashSet<string> FavoritePlugins { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool AutoFillPluginIcons { get; set; } = true;
    public bool BossFollowSelfOnLogin { get; set; }
    public bool BossMovementOnDutyEntry { get; set; } = true;
    public bool ManualActionPriority { get; set; } = true;
    public bool ManualActionDiagnostics { get; set; } = true;
    public bool ManualGuardInvalidTargets { get; set; } = true;
    public bool ManualSeparateQueue { get; set; } = true;
    public int ManualActionHoldMs { get; set => field = Math.Clamp(value, 250, 1500); } = 850;
    public int ManualBmrQueue { get; set; }
    public int ManualBmrMouseover { get; set; }
    public int ManualBmrSmartTarget { get; set; }
    public bool ManualTargetPriority { get; set; }
    // Old profiles had one switch. A missing value inherits the old choice until the
    // first preference snapshot. Never let later manual edits change this setting.
    private bool? attackWithoutTarget;
    public bool AttackWithoutTarget
    {
        get => attackWithoutTarget ?? ManualTargetPriority;
        set => attackWithoutTarget = value;
    }
    public bool PartySupportPriority { get; set; }
    public bool ReserveRaiseSwiftcast { get; set; }
    public bool? ManageRaiseSwiftcast { get; set; }
    public bool ManageManualRaise { get; set; } = true;
    public bool ManageAutomaticRaise { get; set; } = true;
    public bool InstantRaiseOnly { get; set; } = true;
    public bool AutoRaiseDutyOnly { get; set; } = true;
    public bool RaiseChatEnabled { get; set; }
    public string RaiseChatDefault { get; set; } = RaiseChat.DefaultText;
    public Dictionary<uint, string> RaiseChatByJob { get; set; } = [];
    public RaiseChannel RaiseChatAllianceChannel { get; set; } = RaiseChannel.Alliance;
    public RaiseChannel RaiseChatPartyChannel { get; set; } = RaiseChannel.Party;
    public RaiseChannel RaiseChatOutsideChannel { get; set; } = RaiseChannel.Off;
    public bool RaiseDiagnostics { get; set; } = true;
    public Dictionary<string, RaiseSetting> RaiseSettings { get; set; } = new(StringComparer.Ordinal);
    public bool AllianceHealing { get; set; }
    public bool AllianceCleanse { get; set; } = true;
    public bool AllianceRaise { get; set; } = true;
    public bool AllianceExtraHeals { get; set; } = true;
    public bool AllianceHealToFull { get; set; } = true;
    public int AllianceHealingThreshold
    {
        get;
        set => field = Math.Clamp(value, 1, 100);
    } = 50;
    public bool ManualTargetSingleTargetOnly { get; set; }
    public bool UnlockOnTargetDeath { get; set; }
    public bool PauseBossMovementWhenSheathed { get; set; }
    public bool JoinPartyAttack { get; set; } = true;
    public bool PauseAutomationWhenSheathed { get; set; } = true;
    public bool WaitForFirstCountdown { get; set; }
    public bool AllowCountdownPreparation { get; set; }
    public bool CoordinateMovementAndCast { get; set; }
    public bool EvadeBeforeCast { get; set; } = true;
    public bool MeleePositionals { get; set; }
    public bool MeleePositionalSolo { get; set; } = true;
    public bool MeleePositionalIncludeCleared { get; set; }
    public bool MeleePositionalsInAutoDuty { get; set; } = true;
    public int MeleePositionalLead { get; set; } = 1;
    public int MeleePositionalBuffer { get; set; } = 1;
    public int MeleePositionalJobs { get; set; } = 0b11_1111;
    public bool OptimizeDutyFinder { get; set; } = true;
    public bool JobGaugesBehindUi { get; set; }
    public MinimapLayer MinimapOrder
    {
        get;
        set => field = value is MinimapLayer.Top or MinimapLayer.Bottom ? value : MinimapLayer.Original;
    }
    public bool AdaptRoleActions { get; set; } = true;
    public bool QuickPanelOnTop { get; set; }
    public bool AutoAoePosition { get; set; }
    public bool SmartEvade { get; set; } = true;
    public bool EvadePreferDash { get; set; }
    public bool EvadeReserveCharge { get; set; }
    public bool EvadeSprint { get; set; } = true;
    public bool EvadeDiagnostics { get; set; } = true;
    public bool MaintainCombatRange { get; set; } = true;
    public bool CliffGuard { get; set; }
    public bool CliffGuardOutOfCombat { get; set; }
    public bool CliffGuardManual { get; set; }
    public bool CliffGuardJump { get; set; } = true;
    public bool CliffGuardDash { get; set; }
    public bool CliffGuardProbe { get; set; } = true;
    public Dictionary<uint, DashDirection> CliffDashDirections { get; set; } = [];

    internal DashDirection DirectionFor(uint action) =>
        CliffDashDirections?.GetValueOrDefault(action) ?? DashDirection.Game;

    public bool WrathTankMovementTargeting { get; set; }
    public TwoEnemySingleTargetMode WrathTwoEnemySingleTarget { get; set; }
    public bool PveAutoAttack { get; set; }
    public bool SkipInvincibleTargets { get; set; } = true;
    public bool SkipHpFloorTargets { get; set; } = true;
    public bool ApproachBlockedTarget { get; set; }
    public HashSet<string> WorldFavorites { get; set; } = [];
    public uint WorldVisitHub { get; set; }
    public Dictionary<ulong, string[]> HousingHistory { get; set; } = [];
    public Dictionary<ulong, int> HousingHistoryLimits { get; set; } = [];
    public Dictionary<ulong, HousingAddressBook> HousingBookmarks { get; set; } = [];
    public HashSet<string> TravelFavorites { get; set; } = [];
    public uint TravelInn { get; set; }
    public bool WorldVisitDiagnostics { get; set; } = true;
    public int FlagFare { get; set => field = value is >= 0 and <= 2 ? value : FlagRoute.FreeOnly; }
    public int FlagMount { get; set => field = value is >= -1 and <= ushort.MaxValue ? value : 0; }
    public bool FlagAutoMount { get; set; } = true;
    public bool FlagFlight { get; set; } = true;
    public bool FlagDismount { get; set; }
    public int ApproachNavigationMode { get; set => field = value is >= 0 and <= 2 ? value : 0; }
    public bool MarketHover { get; set; }
    public bool MarketSplitQuality { get; set; } = true;
    public bool AutoBestGearset { get; set; }
    public bool ClickClassGearset { get; set; } = true;
    public bool AutoVendorSale { get; set; }
    public int VendorSaleLimit { get; set => field = value is >= 1 and <= 999999999 ? value : 0; }
    public int VendorMarketProtection { get; set => field = value is >= 1 and <= 999999999 ? value : 0; }
    public int VendorNpcComparison { get; set; }
    public int VendorMarketComparison { get; set; } = 3;
    public HashSet<uint> VendorSaleKeep { get; set; } = [];
    public bool AutoRepairAtNpc { get; set; } = true;
    public bool AutoStoreGlamourOutfits { get; set; }
    public bool AutoStoreCabinetItems { get; set; }
    public bool AutoStoreModifiedCabinetItems { get; set; }
    public bool AutoUseHealingPotions { get; set; }
    public bool AutoUseHealingPotionsInDutyOnly { get; set; }
    public bool AutoUseHealingPotionsInCombatOnly { get; set; }
    public bool PreventIdleLogout { get; set; }
    public bool SkipStartupScreens { get; set; } = true;
    public bool HideDeveloperModeNotice { get; set; }
    public bool SkipExitCountdown { get; set; } = true;
    public bool BossModChinese { get; set; } = true;
    public HashSet<string> DisabledTranslations { get; set; } = new(StringComparer.Ordinal);
    public bool ReserveTankInvulnerability { get; set; }
    public bool TankHealTiming { get; set; }
    public int HolmgangHealTenths { get; set; } = 25;
    public int LivingDeadHealTenths { get; set; }
    public int WalkingDeadHealTenths { get; set; } = 40;
    public int RebirthHealTenths { get; set; } = 25;
    public int SuperbolideHealTenths { get; set; } = 25;
    public bool WalkingDeadRescue { get; set; } = true;
    public bool LethalInvulnerability { get; set; }
    public bool UnknownTankbusterFallback { get; set; }
    internal const int DefaultTankbusterThreshold = 35;
    public int UnknownTankbusterThreshold
    {
        get;
        set => field = Math.Clamp(value, 1, 100);
    } = DefaultTankbusterThreshold;
    public bool AutoTankStanceOnDutyEntry { get; set; }
    public bool AutoSprint { get; set; }
    public bool AutoSprintOnlyWhenSheathed { get; set; }

    internal Configuration Copy()
    {
        var copy = (Configuration)MemberwiseClone();
        copy.AttackWithoutTarget = AttackWithoutTarget;
        if (legacyFields != null) copy.legacyFields = new Dictionary<string, Newtonsoft.Json.Linq.JToken>(legacyFields);
        copy.UiColors = new(UiColors ?? []);
        copy.OverviewTools = OverviewTools?.ToArray();
        copy.WorldFavorites = new(WorldFavorites ?? []);
        copy.HousingHistory = (HousingHistory ?? []).ToDictionary(p => p.Key, p => p.Value?.ToArray() ?? []);
        copy.HousingHistoryLimits = new(HousingHistoryLimits ?? []);
        copy.HousingBookmarks = (HousingBookmarks ?? []).ToDictionary(p => p.Key, p => p.Value?.Copy() ?? new());
        copy.VendorSaleKeep = new(VendorSaleKeep ?? []);
        copy.TravelFavorites = new(TravelFavorites ?? []);
        copy.FavoriteTools = new(FavoriteTools ?? [], StringComparer.Ordinal);
        copy.FavoritePlugins = new(FavoritePlugins ?? [], StringComparer.OrdinalIgnoreCase);
        copy.CliffDashDirections = new(CliffDashDirections ?? []);
        copy.RaiseChatByJob = new(RaiseChatByJob ?? []);
        copy.RaiseSettings = new(RaiseSettings ?? [], StringComparer.Ordinal);
        copy.DisabledTranslations = new(DisabledTranslations ?? [], StringComparer.Ordinal);
        return copy;
    }
}
