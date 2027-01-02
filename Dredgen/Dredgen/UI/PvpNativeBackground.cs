using System.Text;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Data.Files;

namespace LocalToolkit;

// No texture substitution provider and no changes to client files. All GPU
// objects are owned by this instance, with a single shared background per zone.
internal sealed unsafe class PvpNativeBackground : IDisposable
{
    private readonly IAddonLifecycle lifecycle;
    private readonly ITextureProvider textures;
    private readonly IDataManager data;
    private readonly IGameGui gameGui;
    private readonly PvpCombatModule combat;
    private readonly IPluginLog log;
    private readonly PvpMapImageLease area = new(), mini = new();
    private readonly bool knownLayout;
    private PvpMapSheet? sheet;
    private PvpMapSettings? settings;
    private byte[] path = [];
    private Task<byte[]>? job;
    private CancellationTokenSource? cancellation;
    private Texture* tile;
    private Texture* clear;
    private long heartbeat, retry, nextArea, nextMini, lastBound;
    internal bool Active => enabled && lastBound != 0 && Environment.TickCount64 - lastBound < 350;
    private bool enabled, disposed;
    private static readonly string[] Names = ["AreaMap", "_NaviMap"];

    internal PvpNativeBackground(IAddonLifecycle lifecycle, ITextureProvider textures, IDataManager data,
        PvpCombatModule combat, IGameGui gameGui, IPluginLog log)
    {
        this.lifecycle = lifecycle;
        this.textures = textures;
        this.data = data;
        this.gameGui = gameGui;
        this.combat = combat;
        this.log = log;
        knownLayout = PvpFrontlineProbe.Supported(data.GameData.Repositories.GetValueOrDefault("ffxiv")?.Version);
        try
        {
            lifecycle.RegisterListener(AddonEvent.PostDraw, Names, EndDraw);
            lifecycle.RegisterListener(AddonEvent.PostSetup, Names, OnRebuilt);
            lifecycle.RegisterListener(AddonEvent.PreFinalize, Names, EndDraw);
            lifecycle.RegisterListener(AddonEvent.PreUpdate, Names, EndDraw);
            lifecycle.RegisterListener(AddonEvent.PreDraw, Names, BeginDraw);
        }
        catch { Dispose(); throw; }
    }

    internal static bool SameInk(PvpMapSettings a, PvpMapSettings b) =>
        a.ShowContours == b.ShowContours && a.ShowLower == b.ShowLower &&
        a.ShowCliffs == b.ShowCliffs && a.ShowBoundaries == b.ShowBoundaries &&
        a.ContourInterval == b.ContourInterval && a.MajorWidth == b.MajorWidth &&
        a.LineWidth == b.LineWidth && a.BoundaryWidth == b.BoundaryWidth && a.CliffWidth == b.CliffWidth;

    internal void Prepare(PvpMapSheet? current, PvpMapSettings options, bool original)
    {
        enabled = false;
        if (disposed || area.Owner != 0 || mini.Owner != 0) return;
        if (current is not { IsLargeBattle: true }) current = null;
        if (current != sheet || settings != null && !SameInk(settings, options))
        {
            ReleaseTile();
            sheet = current;
            path = current == null ? [] : Encoding.ASCII.GetBytes(current.BackgroundPath);
            retry = nextArea = nextMini = lastBound = 0;
        }
        settings = options;
        if (current == null || original || combat.OriginalMapsRequested) return;
        var now = Environment.TickCount64;
        if (now < retry) return;
        try
        {
            if (tile == null)
            {
                if (job == null)
                {
                    cancellation = new();
                    var token = cancellation.Token;
                    job = Task.Run(() =>
                    {
                        var source = current.Vectors == null ? data.GetFile<TexFile>(current.BackgroundPath)?.ImageData : null;
                        token.ThrowIfCancellationRequested();
                        return PvpTerrain.Rasterize(current, options, source, token);
                    }, token);
                    return;
                }
                if (!job.IsCompleted) return;
                var pixels = job.GetAwaiter().GetResult();
                tile = Upload(PvpTerrain.NativeSide, pixels);
                job = null;
                cancellation?.Dispose();
                cancellation = null;
                log.Information("[地图底图] 区域 {Zone} 地图 {Map}，地形已就绪，原版标记由游戏绘制。", current.Zone, current.BattlefieldMapId);
            }
            if (clear == null && knownLayout && PvpBaseZones.For(current.Zone).Length == 3)
                clear = Upload(96, new byte[96 * 96 * 4]);
            heartbeat = now;
            enabled = true;
        }
        catch (Exception e)
        {
            ReleaseTile();
            retry = now + 30000;
            log.Warning("[地图底图] 区域 {Zone} 保留原图，稍后重试。{Reason}", current.Zone, DiagnosticPrivacy.Error(e));
        }
    }

    private Texture* Upload(int side, byte[] bytes)
    {
        // API 15's kernel converter has a B8G8R8A8_UNORM mapping.
        using var wrap = textures.CreateFromRaw(RawImageSpecification.Bgra32(side, side), bytes, "DREDGEN/PvP");
        var value = (Texture*)textures.ConvertToKernelTexture(wrap, leaveWrapOpen: true);
        if (value == null) throw new InvalidOperationException("地图纹理创建失败");
        if (value->TextureFormat == 0 || value->ActualWidth != side || value->ActualHeight != side)
        {
            value->DecRef();
            throw new InvalidOperationException("地图纹理格式或尺寸不符");
        }
        return value;
    }

    private void BeginDraw(AddonEvent evt, AddonArgs args)
    {
        if (!enabled || disposed || tile == null || sheet == null || Environment.TickCount64 - heartbeat > 350 ||
            combat.PvPMapZone != sheet.Zone || combat.OriginalMapsRequested) return;
        var owner = args.Addon.Address;
        var small = args.AddonName == "_NaviMap";
        var cfg = combat.Preferences.Current;
        if (owner == 0 || !(small ? cfg.WantsTacticalMinimap : cfg.PvpMap.ReplaceMap)) return;
        var target = small ? mini : area;
        if (target.Owner != 0) return;
        try
        {
            var agent = AgentMap.Instance();
            if (!PvpMapImageLease.SameMap(sheet, agent, small)) return;
            AtkImageNode* image;
            var nav = (AddonNaviMap*)owner;
            var large = (AddonAreaMap*)owner;
            if (small)
            {
                image = nav->MapImage;
                if (image == null || image == nav->Mask || nav->MapImageAsset == null ||
                    PvpMapImageLease.Asset(image) != nav->MapImageAsset)
                {
                    Report(true, "原版小地图图像未就绪", 0, 0);
                    return;
                }
            }
            else
            {
                var map = large->ComponentMap;
                if (map == null || map->OwnerNode == null) return;
                image = map->BaseMapImage;
                if (image == null || image == map->MapFrameImage || image == map->DiscoveryPartsImage ||
                    image == map->PlayerCone) return;
            }
            if (!PvpMapImageLease.Matches(PvpMapImageLease.Asset(image), path) || !target.Bind(owner, image, tile))
            {
                Report(small, "底图资源未匹配，保留原图", 0, 0);
                return;
            }
            if (clear != null && knownLayout)
            {
                Span<System.Numerics.Vector2> home = stackalloc System.Numerics.Vector2[3];
                home = home[..PvpMapImageLease.HomeLocations(agent, sheet.Zone, home)];
                if (small) target.MiniBadges(nav, sheet.Zone, clear, home);
                else target.AreaBadges(large, sheet.Zone, clear, home);
            }
            lastBound = Environment.TickCount64;
            if (settings?.FieldDiagnostics == true && lastBound >= (small ? nextMini : nextArea))
                Report(small, "仅替换底图", target.Count - 1, small ? CountMini(nav) : CountArea(large));
        }
        catch (Exception e)
        {
            target.Restore(owner);
            Report(small, DiagnosticPrivacy.Error(e), 0, 0);
        }
    }

    private static int CountMini(AddonNaviMap* nav)
    {
        var n = 0;
        foreach (ref readonly var p in nav->NaviMap.NaviMapMarkers)
            if ((p.IconId | p.SecondaryIconId) != 0 && p.ComponentNode != null) n++;
        return n;
    }

    private static int CountArea(AddonAreaMap* addon)
    {
        if (addon->AreaMap.MarkerMemory == null || addon->AreaMap.MarkerMemorySize > 301) return -1;
        var n = 0;
        foreach (ref readonly var p in addon->AreaMap.Markers)
            if (p.NodeContainer != null) n++;
        return n;
    }

    private void Report(bool small, string reason, int hidden, int assigned)
    {
        ref var next = ref (small ? ref nextMini : ref nextArea);
        var now = Environment.TickCount64;
        if (now < next || settings?.FieldDiagnostics != true) return;
        if (reason != "仅替换底图")
        {
            next = now + 5000;
            log.Information("[地图底图] 区域 {Zone} {Layer}，{Result}。本次保留原版，未统计标记。",
                sheet?.Zone ?? 0, small ? "小地图" : "大地图", reason);
            return;
        }
        next = now + 30000;
        log.Information("[地图底图] 区域 {Zone} {Layer}，{Result}，原版标记容器 {Assigned}（含非人员），替换基地图像 {Hidden}。",
            sheet?.Zone ?? 0, small ? "小地图" : "大地图", reason, assigned, hidden);
    }

    private void OnRebuilt(AddonEvent evt, AddonArgs args)
    {
        // Setup starts a new node generation, even if the addon address was reused.
        (args.AddonName == "_NaviMap" ? mini : area).ForgetRetired();
    }

    private void EndDraw(AddonEvent evt, AddonArgs args)
    {
        if (area.Owner == 0 && mini.Owner == 0) return;
        var owner = args.Addon.Address;
        area.Restore(owner);
        mini.Restore(owner);
    }

    private void ReleaseTile()
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
        job = null;
        var old = tile;
        tile = null;
        if (old != null) old->DecRef();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lifecycle.UnregisterListener(BeginDraw);
        lifecycle.UnregisterListener(EndDraw);
        lifecycle.UnregisterListener(OnRebuilt);
        if (area.Owner != 0 && gameGui.GetAddonByName("AreaMap", 1).Address != area.Owner) area.ForgetRetired();
        if (mini.Owner != 0 && gameGui.GetAddonByName("_NaviMap", 1).Address != mini.Owner) mini.ForgetRetired();
        area.Dispose();
        mini.Dispose();
        ReleaseTile();
        if (clear != null) clear->DecRef();
        clear = null;
    }
}
