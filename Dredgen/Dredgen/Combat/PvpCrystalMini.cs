using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace LocalToolkit;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(PvpCrystalAnchor))]
internal sealed partial class CrystalAnchorJson : JsonSerializerContext;

// No addon handles or player identifiers in the layout cache. Only sample a
// settled, visible disk outside Crystalline Conflict, including in normal towns.
internal readonly record struct PvpCrystalAnchor(float X, float Y, float Width, float Height, float Radius,
    uint Layer, ushort Order)
{
    internal bool Valid => Width > 0 && Height > 0 && float.IsFinite(Width + Height) &&
        Radius >= 8 && Radius <= 1024 && X >= Radius && Y >= Radius &&
        X <= Width - Radius && Y <= Height - Radius && Layer < 13;

    internal PvpNativeMini Place(Vector2 origin, Vector2 size, float font, int range)
    {
        var limit = MathF.Min(size.X, size.Y) * .5f;
        if (!float.IsFinite(limit) || limit < 8 || !float.IsFinite((origin + size).LengthSquared())) return default;
        var radius = Math.Min(limit, Valid ? Radius : Math.Clamp(6 * font, 64, 160));
        var gap = radius + MathF.Max(8, font * 1.5f);
        var local = Valid ? new Vector2(X / Width * size.X, Y / Height * size.Y) : new Vector2(size.X - gap, gap);
        var mid = Vector2.Clamp(local, new Vector2(radius), size - new Vector2(radius));
        return new(origin + mid, radius) { Range = range };
    }

    internal static (uint Layer, ushort Order) StandaloneLayer(uint layer, ushort order) =>
        MinimapLayerLink.Resolve(layer, order, true);

    internal static int Step(int range, bool closer) =>
        Math.Clamp(closer ? Math.Min(range - 1, (int)Math.Round(range / 1.25f))
                          : Math.Max(range + 1, (int)Math.Round(range * 1.25f)),
            PvpMapSettings.RangeMin, PvpMapSettings.RangeMax);
}

internal sealed unsafe partial class PvpCombatModule
{
    private PvpCrystalAnchor crystalAnchor, lastSample;
    private long nextAnchorSample;
    private string? anchorPath;
    private bool anchorLoaded, cacheWarned;
    private uint loggedCrystal;
    private int? lastPolicy;

    internal bool UsesCrystalMini(uint zone) => !OriginalMapsRequested && CrystalLayout(zone);

    internal bool CrystalLayout(uint zone) =>
        zone != 0 && Preferences.Current is
            { WantsTacticalMinimap: true, PvpMap.CrystalIndependent: true } &&
        PvpMapSheet.Find(zone) is { IsCrystal: true };

    // Screen geometry only. No inherited zoom, object pointers or marker data.
    private Vector4? crystalAreaAnchor;
    private Vector2 crystalAreaScreen;

    internal Vector4? CrystalAreaAnchor(Vector2 screen)
    {
        if (crystalAreaScreen != screen) crystalAreaAnchor = null;
        crystalAreaScreen = screen;
        try
        {
            var map = gameGui.GetAddonByName<AddonAreaMap>("AreaMap", 1);
            if (map != null && map->IsReady && map->RootNode != null &&
                PvpNativeMaps.Bounds(map->RootNode, out var top, out var size, out _) &&
                top.X >= 0 && top.Y >= 0 && top.X < screen.X * .5f && top.Y < screen.Y * .5f &&
                size.X >= 200 && size.Y >= 200 && top.X + size.X <= screen.X && top.Y + size.Y <= screen.Y)
                crystalAreaAnchor = new(top, size.X, size.Y);
        }
        catch (Exception ex) { NativeMapFailure(ex); }
        return crystalAreaAnchor;
    }

    private void LoadAnchor()
    {
        if (anchorLoaded) return;
        anchorLoaded = true;
        try
        {
            anchorPath = Path.Combine(pi.GetPluginConfigDirectory(), "crystal-minimap-layout.json");
            if (!File.Exists(anchorPath) || new FileInfo(anchorPath).Length > 1024) return;
            var value = JsonSerializer.Deserialize(File.ReadAllText(anchorPath), CrystalAnchorJson.Default.PvpCrystalAnchor);
            if (value.Valid) crystalAnchor = value;
        }
        catch (Exception ex) { AnchorWarning(ex); }
    }

    private void AnchorWarning(Exception ex)
    {
        if (cacheWarned) return;
        cacheWarned = true;
        log.Warning("[PvP] 水晶冲突小地图位置缓存不可用，优先采用本次登录采样。{Error}", DiagnosticPrivacy.Error(ex));
    }

    internal void SampleCrystalAnchor()
    {
        var now = Environment.TickCount64;
        if (disposed || now < nextAnchorSample || gameGui == null || client is not { IsLoggedIn: true }) return;
        nextAnchorSample = now + 1000;
        var policy = MinimapLayerLink.Current;
        if (lastPolicy != policy)
        {
            lastPolicy = policy;
            loggedCrystal = 0;
            log.Information("[地图层级] {Policy}", policy switch
            {
                3 => "跟随 AETHER GHOST · 始终置顶",
                4 => "跟随 AETHER GHOST · 原版机制",
                5 or 6 => "跟随 AETHER GHOST · 始终置底",
                _ => "AETHER GHOST 已卸载，跟随本地地图",
            });
        }
        if (client.TerritoryType == 0 || PvpMapSheet.Find(client.TerritoryType) is { IsCrystal: true }) return;
        loggedCrystal = 0;
        CrystalAreaAnchor(ImGui.GetMainViewport().Size);
        try
        {
            if (VisibleHudStage() == null) return;
            var view = ImGui.GetMainViewport();
            var nav = gameGui.GetAddonByName<AddonNaviMap>("_NaviMap", 1);
            if (!PvpNativeMaps.Mini(nav, Vector2.Zero, view.Size, out var disk)) return;
            var sample = new PvpCrystalAnchor(disk.Center.X, disk.Center.Y, view.Size.X, view.Size.Y,
                disk.Radius, nav->DepthLayer, nav->DrawOrderIndex);
            if (!sample.Valid || sample.Order is 0 or ushort.MaxValue) return;
            LoadAnchor();
            // AG may park _NaviMap at the very back or in front. Never save
            // that temporary order as the standalone default after AG unloads.
            if (policy != null && sample.Layer is 3 or >= 5)
                sample = sample with { Layer = 4, Order = crystalAnchor is { Valid: true, Layer: 4 } ? crystalAnchor.Order : (ushort)0 };
            if (lastSample != sample) { lastSample = sample; return; }
            // Do not rewrite the cache for transient changes to other windows' draw order.
            if (crystalAnchor with { Order = sample.Order } == sample)
            {
                crystalAnchor = sample;
                return;
            }
            crystalAnchor = sample;
            if (anchorPath != null)
            {
                File.WriteAllText(anchorPath + ".tmp", JsonSerializer.Serialize(sample, CrystalAnchorJson.Default.PvpCrystalAnchor));
                File.Move(anchorPath + ".tmp", anchorPath, true);
            }
            log.Information("[PvP] 已记住水晶冲突小地图的局外位置，半径 {Radius} 像素，层 {Layer}。", sample.Radius, sample.Layer);
        }
        catch (Exception ex) { AnchorWarning(ex); }
    }

    // The CC HUD intentionally omits _NaviMap. Its unit visibility and the raw
    // unit-manager UiHidden flag must never veto this independent projection.
    internal static string? CrystalPause(bool transition, bool hidden, bool cutscene, bool editing, bool fading) =>
        transition ? "水晶冲突切换区域" : hidden ? "游戏界面已隐藏" : cutscene ? "正在播放过场" :
        editing ? "正在编辑界面" : fading ? "游戏界面淡入淡出" : null;

    internal bool TryCrystalMini(uint zone, PvpMiniLayers layers, out PvpNativeMini mini, out string? pause)
    {
        mini = default;
        pause = "当前不使用水晶冲突独立小地图";
        if (!CrystalLayout(zone)) return false;
        return TryCrystalAnchor(zone, layers, out mini, out pause);
    }

    // A CC map switch can need a position even when the player has disabled
    // the independent radar or the client has no native minimap addon.
    internal bool TryCrystalAnchor(uint zone, PvpMiniLayers layers, out PvpNativeMini mini, out string? pause)
    {
        mini = default;
        pause = null;
        if (PvPMapZone != zone || PvpMapSheet.Find(zone) is not { IsCrystal: true }) return false;
        var stage = AtkStage.Instance();
        var units = stage == null ? null : stage->RaptureAtkUnitManager;
        pause = CrystalPause(condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
            condition[ConditionFlag.LoggingOut], gameGui.GameUiHidden,
            condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.WatchingCutscene] ||
            condition[ConditionFlag.WatchingCutscene78], units != null && units->IsEditingHudLayout,
            units != null && units->IsUiFading);
        if (pause != null) return false;
        LoadAnchor();
        var view = ImGui.GetMainViewport();
        mini = crystalAnchor.Place(view.Pos, view.Size, ImGui.GetFontSize(), Preferences.Current.PvpMap.CrystalRange);
        if (!(mini.Radius >= 8)) { pause = "主视口尺寸无效"; return false; }
        var (layer, order) = PvpCrystalAnchor.StandaloneLayer(crystalAnchor.Valid ? crystalAnchor.Layer : 4u, crystalAnchor.Order);
        CaptureMiniLayers(stage, layers, zone, mini, null, layer, order);
        if (!layers.Ready) { pause = "等待界面图层就绪"; return false; }
        if (loggedCrystal != zone && UsesCrystalMini(zone) && !ShortcutKeys.Held(Preferences.Current.OriginalMapKey))
        {
            loggedCrystal = zone;
            log.Information("[PvP] 水晶冲突独立小地图，区域 {Zone}，定位 {Anchor}，半径 {Pixels} 像素，视野 {Range} 米，层级 {Layer}，绘序 {Order}。",
                zone, crystalAnchor.Valid ? "局外布局" : "右上备用", mini.Radius, mini.Range,
                layer switch
                {
                    MinimapLayerLink.InFrontOfHud => "始终置顶",
                    MinimapLayerLink.BehindAll => "始终置底",
                    _ => layer.ToString(),
                }, order);
        }
        return true;
    }
}
