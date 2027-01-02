using System.Runtime.Serialization;

namespace LocalToolkit;

internal enum PvpRadarTeam : byte { Unknown, Maelstrom, Adder, Flames }

// Packed ImGui colors (AABBGGRR). Immutable so saved preferences and picker previews can share a palette.
public sealed record PvpRadarColors
{
    private const uint DefaultAlert = 0xFF2091FF; // #FF9120

    public uint Flames { get; init; } = 0xFFD94E18;     // #184ED9
    public uint Maelstrom { get; init; } = 0xFF2521B8; // #B82125
    public uint Adder { get; init; } = 0xFF22EDFF;     // #FFED22
    public uint InRange { get; init; } = 0xFFFF55AE;
    public uint Threat { get; init; } = 0xFFB15BFF;
    public uint GuardOutline { get; init; } = 0xFFEBCE87; // #87CEEB
    public uint ElixirOutline { get; init; } = 0xFF65EB39; // #39EB65
    public uint HeightBars { get; init; } = 0xFFFFEA50; // #50EAFF
    public uint RangeBars { get; init; } = 0xFF56DDFF; // #FFDD56
    private uint? protectedOutline = DefaultAlert;
    public uint ProtectedOutline { get => protectedOutline ?? InnerAlert; init => protectedOutline = value; }
    public uint InnerClear { get; init; } = 0xFFFFFFFF;
    public uint InnerAlert { get; init; } = DefaultAlert;
    public uint OuterClear { get; init; } = 0xFFFFFFFF;
    public uint OuterAlert { get; init; } = DefaultAlert;
    public uint Enemy { get; init; } = 0xFF7773FF;
    public uint Ally { get; init; } = 0xFFF1DA68;

    internal static readonly PvpRadarColors Defaults = new();

    // 据点、基地与事件
    public uint UpcomingSite { get; init; } = 0xFF85D958;
    public uint NeutralSite { get; init; } = 0xFF85D958;
    public uint UnknownMark { get; init; } = 0xFFA9A9A9;
    public uint EventLabel { get; init; } = 0xFFF0EAB5;
    public uint? BaseMaelstrom { get; init; }
    public uint? BaseAdder { get; init; }
    public uint? BaseFlames { get; init; }
    public uint? BaseOther { get; init; }
    public uint Flag { get; init; } = 0xFF4596FF;

    // 人物、方位与提示
    public uint You { get; init; } = 0xFFFFFFFF;
    public uint Facing { get; init; } = 0xFFFFFFFF;
    public uint Sight { get; init; } = 0xFFFFDE73;
    public uint North { get; init; } = 0xFFFFFFFF;
    public uint RetreatGreen { get; init; } = 0xFF84FF45;
    public uint Warning { get; init; } = 0xFF68CEFF;
    public uint ContactRim { get; init; } = 0xFFA59990;
    public uint ThreatRim { get; init; } = 0xFFECE8FF;
    public uint StatusRim { get; init; } = 0xFF261D16;

    // 地形与地图控件
    public uint Canvas { get; init; } = 0xFF000000;
    public uint MinorLine { get; init; } = 0xFFFFFFFF;
    public uint MajorLine { get; init; } = 0xFFFFFFFF;
    public uint LowerLine { get; init; } = 0xFFFFFFFF;
    public uint BoundaryLine { get; init; } = 0xFFFFFFFF;
    public uint CliffLine { get; init; } = 0xFFFFFFFF;
    public uint Grid { get; init; } = 0xFF867767;
    public uint ScaleInk { get; init; } = 0xFFDADADA;
    public uint TacticalSwitch { get; init; } = 0xFF7373FF;
    public uint OriginalSwitch { get; init; } = 0xFF76D7FF;
    public uint ZoomInk { get; init; } = 0xFFFFFFFF;
    public uint HudText { get; init; } = 0xFFF6F4EF;
    public uint HudSecondary { get; init; } = 0xFFD4C9BE;
    public uint HudBack { get; init; } = 0xFF161214;
    public uint HudMove { get; init; } = 0xFFABD976;

    internal static uint Opacity(uint color, byte alpha) => (color & 0xFFFFFFu) | ((uint)alpha << 24);
    internal uint BaseTint(int team) => team switch
    {
        0 => BaseMaelstrom ?? Dark(Maelstrom),
        1 => BaseAdder ?? Dark(Adder),
        2 => BaseFlames ?? Dark(Flames),
        _ => BaseOther ?? Dark(UnknownMark)
    };
    private static uint Dark(uint color) => 0xFF000000u | ((color & 0xFEFEFEu) >> 1);

    // Older palettes have no outline. Copy their inner alert once after all
    // colors are loaded, so subsequent edits to the ring remain independent.
    [OnDeserializing]
    private void BeginLoad(StreamingContext _) => protectedOutline = null;

    [OnDeserialized]
    private void FinishLoad(StreamingContext _) => protectedOutline ??= InnerAlert;

    // Frontline assignment includes freelancers. Battalion zero is also a generic friendly
    // value outside Frontline, so never infer a company in other PvP modes.
    internal static PvpRadarTeam TeamFor(bool frontline, byte battalion) => !frontline ? PvpRadarTeam.Unknown :
        battalion switch
        {
            0 => PvpRadarTeam.Maelstrom,
            1 => PvpRadarTeam.Adder,
            2 => PvpRadarTeam.Flames,
            _ => PvpRadarTeam.Unknown
        };

    internal static int Layer(in PvpAwareness.Contact c, int range) =>
        c.Enemy && c.DistanceSquared <= range * range ? (c.LockedOn || c.Attacking ? 2 : 1) : 0;

    // The ring remains a horizontal footprint. Only the last skill check
    // can add bars. A triangle alone never implies a range failure.
    internal readonly record struct Bars(uint Color, bool Horizontal);
    internal Bars? DistanceBars(in PvpAwareness.Contact c, int range) =>
        !c.ShowDistance || c.DistanceSquared > range * range ? null :
        c.HeightBlocked ? new(HeightBars, true) : new(RangeBars, false);

    internal (uint Color, bool Threat, uint? Outline) Marker(in PvpAwareness.Contact c, int range)
    {
        var layer = Layer(c, range);
        if (layer != 0)
        {
            var threat = layer == 2;
            return (threat ? Threat : InRange, threat,
                c.Guarding ? GuardOutline : c.RadarBlocked && !c.ShowDistance ? ProtectedOutline : null);
        }
        return (c.Team switch
        {
            PvpRadarTeam.Flames => Flames,
            PvpRadarTeam.Maelstrom => Maelstrom,
            PvpRadarTeam.Adder => Adder,
            _ => c.Enemy ? Enemy : Ally
        }, false, !c.Enemy && c.Guarding ? GuardOutline : null);
    }

    internal (uint Inner, uint Outer) Rings(PvpAwareness view, int range) => DistanceRings(view.NearestEnemySquared, range);

    internal (uint Inner, uint Outer) DistanceRings(float nearestSquared, int range, float outer = PvpAwareness.Radius) =>
        (nearestSquared <= range * range ? InnerAlert : InnerClear,
         nearestSquared <= outer * outer ? OuterAlert : OuterClear);
}
