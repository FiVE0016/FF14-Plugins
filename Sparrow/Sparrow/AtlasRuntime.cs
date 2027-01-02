using System.Diagnostics;
using System.Numerics;
using Lumina;
using Lumina.Excel.Sheets;

namespace Sparrow;

public sealed partial class Plugin
{
    private sealed record AreaResult(AtlasMesh? Mesh,string Text,long Elapsed);
    private CancellationTokenSource? atlasLifetime;
    private Task<AreaResult>? baking;
    private AtlasMesh? atlas;
    private uint atlasZone;
    private string atlasStatus="等待区域";
    private long nextAtlasSample,previousMove,atlasRetry;
    private Vector3 previousPlace;
    private float speed;
    private Task<AtlasMesh.FloorMap?>? pendingMap;
    private AtlasMesh.FloorMap? floorMap;

    private void ReleaseAtlas()
    {
        if(atlasLifetime is { } lifetime)
        {
            lifetime.Cancel(); lifetime.Dispose();
            atlasLifetime=null;
        }
        atlasZone=0; atlas=null;
        baking=null;
        pendingMap=null;
        floorMap=null;
        speed=0;previousMove=nextAtlasSample=atlasRetry=0;
        atlasStatus="等待区域";
    }

    private void UpdateAtlas(long now)
    {
        uint area=client.IsLoggedIn && !client.IsPvP ? client.TerritoryType : 0;
        if(area!=atlasZone) ReleaseAtlas();
        if(area==0 || !scene.Ready || objects.LocalPlayer is not { } me) return;
        if(baking is { IsCompleted:true } pendingBake)
        {
            baking=null;
            if(pendingBake.IsCompletedSuccessfully)
            {
                var result=pendingBake.Result;
                atlas=result.Mesh;
                atlasStatus=result.Text;
                if(atlas==null) atlasRetry=now+120000;
                log.Information("[SPARROW] 区域 {Area} 网格 {Status} · {Count} 个地表 · 用时 {Ms} ms",
                    area,atlasStatus,atlas?.Count??0,result.Elapsed);
            }
            else { atlasStatus="本区局部选路";atlasRetry=now+120000; }
        }
        if(atlasRetry!=0 && now>=atlasRetry && !ActiveLeg) ReleaseAtlas();
        if(atlasZone==0)
        {
            atlasZone=area;
            try
            {
                string? game=Path.GetDirectoryName(System.Environment.ProcessPath);
                if(game==null || !Directory.Exists(Path.Combine(game,"sqpack")))
                { atlasStatus="局部选路"; return; }
                string bg=data.GetExcelSheet<TerritoryType>().GetRow(area).Bg.ToString();
                if(!bg.Contains("/level/") || bg.Contains(".."))
                {atlasStatus="无静态场景";return;}
                string cache=Path.Combine(pi.GetPluginConfigDirectory(),"Atlas");
                atlasLifetime=new();
                var token=atlasLifetime.Token;
                atlasStatus="正在准备本区";
                baking=Task.Run(()=>LoadArea(area,bg,cache,game,token),token);
            }
            catch(Exception ex)
            {
                atlasStatus="局部选路";
                atlasRetry=now+120000;
                log.Warning("[SPARROW] 区域网格暂不可用 {Type}",ex.GetType().Name);
            }
        }
        if(!open || now<previousMove+150) return;
        var pos=me.Position;
        double elapsed=(now-previousMove)*.001;
        float measured=elapsed is >0 and <.7?Vector3.Distance(pos,previousPlace)/(float)elapsed:0;
        speed=measured is >.02f and <50?speed>0?speed*.55f+measured*.45f:measured:0;
        previousMove=now;previousPlace=pos;
        if(panel!=Panel.Navigation || atlas is not { } mesh || atlasLifetime==null || !Valid(pos)) return;
        if(pendingMap is { } job)
        {
            if(!job.IsCompleted) return;
            pendingMap=null;
            if(job.IsFaulted)
            {
                log.Warning("[SPARROW] 地形图暂不可用 {Reason}",job.Exception!.GetBaseException().GetType().Name);
                nextAtlasSample=now+10000;
            }
            else if(job.IsCompletedSuccessfully && job.Result is { } ready && mesh.OnSheet(ready,pos))
                floorMap=ready;
        }
        if(floorMap is { } old && !mesh.OnSheet(old,pos)) floorMap=null;
        if(now<nextAtlasSample) return;
        bool debug=settings.ShowMapSamples;
        if(floorMap is { } shown && shown.Debug==debug &&
            Vector3.DistanceSquared(shown.Center,pos)<8*8 && MathF.Abs(shown.Center.Y-pos.Y)<1.5f) return;
        nextAtlasSample=now+400;
        // No game or UI objects cross the thread boundary. The area's token
        // also cancels an in-flight chart when the player changes territory.
        var lifetime=atlasLifetime.Token;
        pendingMap=Task.Run(()=>mesh.Chart(pos,debug,lifetime),lifetime);
    }

    // The worker owns its Lumina reader. It never dereferences a game
    // pointer, user setting, framework service or mutable route.
    private static AreaResult LoadArea(uint area,string bg,string cache,string game,CancellationToken token)
    {
        var watch=Stopwatch.StartNew();
        try
        {
            var version=Path.Combine(game,"ffxivgame.ver");
            string revision=File.Exists(version)?File.ReadAllText(version).Trim():"";
            string key=AtlasMesh.CacheKey(bg,revision);
            string path=Path.Combine(cache,$"{area}.bin");
            if(revision.Length>0 && File.Exists(path))
            {
                try
                {
                    var loaded=AtlasMesh.Load(path,key,token);
                    return new(loaded,"已载入",watch.ElapsedMilliseconds);
                }
                catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
            }
            token.ThrowIfCancellationRequested();
            using var gameData=new GameData(Path.Combine(game,"sqpack"),
                new LuminaOptions{DefaultExcelLanguage=Lumina.Data.Language.ChineseSimplified});
            var built=AtlasMesh.Build(bg,p=>gameData.GetFile(p)?.Data,token);
            string text="仅内存";
            if(revision.Length>0)
            {
                try
                {
                    Directory.CreateDirectory(cache);
                    built.Save(path,key,token);
                    text="已生成";
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ }
            }
            return new(built,text,watch.ElapsedMilliseconds);
        }
        catch(OperationCanceledException){return new(null,"地图已切换",watch.ElapsedMilliseconds);}
        catch(Exception ex) {return new(null,"局部选路 · "+ex.GetType().Name,watch.ElapsedMilliseconds);}
    }

    private AtlasView AtlasDisplay()
    {
        var leg=route;
        bool valid=atlasZone!=0 && atlasZone==client.TerritoryType;
        return new(valid?atlasStatus:"换区中",leg?.CompletePath??[],leg?.CompleteIndex??0,
            valid?floorMap:null,speed,leg?.Repairs??0);
    }

    private void PlanArea(long now)
    {
        if(route==null || boundGround || shortPvp || surface || zone!=atlasZone || atlas==null ||
            trip?.Stage==Segment.Enter) return;
        if(route.Mode!=TravelMode.Ground) { route.OfferAir(atlas,position,risk,now); return; }
        route.Offer(atlas,position,risk,now);
        if(route.TakeNotice() is { } note)
        {
            route.Observe(note,note.Contains("超时") || note.Contains("未通过"));
            log.Information("[SPARROW] 区域 {Zone} · {Notice}",zone,note);
        }
    }

    private bool PinFloor(Vector3 near,out Vector3 floor) => PinFloor(near,out floor,out _);

    private bool PinFloor(Vector3 near,out Vector3 floor,out string report)
    {
        bool live=terrain.ProjectFlag(near,out floor,out var wet);
        report="";
        if(live && wet)
        {
            if(terrain.DeckOverWater(floor,out var deck))
            {
                report=$"旗标复核：水面上方 {deck.Y-floor.Y:F2} 米有可站立平台，采用陆地层";
                floor=deck;
                return true;
            }
            report="旗标命中水层，未核实上方平台，保留水中目标";
        }
        if(!live && scene.Ready && terrain.Nearest(near,4f,.85f) is {} verge)
        {
            // Keep the requested X/Z. A nearby dry point can supply height,
            // but cannot turn an unreachable marker into an exact arrival.
            floor=near with { Y=verge.Y };
            report="中心没有地面，按邻近地面高度核对原旗标";
            live=true;
        }
        if(client.TerritoryType!=atlasZone || atlas==null || objects.LocalPlayer is not { } me) return live;
        bool close=Vector3.DistanceSquared(me.Position,near)<=20*20;
        if(live && (close && wet || atlas.Connected(me.Position,floor))) return true;
        if(!atlas.Pin(me.Position,near,out var connected)) return live;
        if(close)
        {
            // A disconnected roof may hide the reachable walkway below.
            // Near the pin require live support on the proposed floor too.
            if(live && Math.Abs(connected.Y-floor.Y)<=1.55f ||
                terrain.Nearest(connected,0,.55f) is not {} checkedFloor) return live;
            connected=checkedFloor;
            report="已复核与当前道路连通的旗标楼层";
        }
        // A distant vertical ray can land on a roof or the water below
        // the road. Only a heightless map pin may switch the projection.
        if(live && Math.Abs(connected.Y-floor.Y)>1.55f)
            log.Information("[SPARROW] 旗标高度与可达地面不一致，沿连通楼层接近并复核");
        floor=connected;
        if(wet) report="旗标水层上方未命中现场平台，采用已连通的道路层";
        return true;
    }
}
