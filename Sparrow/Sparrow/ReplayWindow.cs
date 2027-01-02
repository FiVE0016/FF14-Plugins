using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;

namespace Sparrow;

public sealed partial class Plugin
{
    private ReplayTape? replay;
    private ReplayTape[] historyTapes=[];
    private int replayIndex;
    private bool focusedReplay=true;
    private int playMs;
    private bool analysing;
    private Task<ReplayAnalysis.Site[]>? analysis;
    private readonly RoadHistory roads=new();
    private Task<RoadHistory.Sample[]>? restoreRoads;
    private bool learnedEnabled,startedRoads;
    private long nextReview;
    private int confirmedRoads;

    private void ClearCorrections(long now)
    {
        roads.Clear();
        settings.CorrectionsClearedAt=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        savedAt=now+350;
        confirmedRoads=0;
        obstacles.SetHints(0,0,now,[]);
    }

    // Loading and inspecting old recordings never steers a character. All
    // scene queries stay on the framework thread and recheck the live layer.
    partial void UpdateCorrections(long now)
    {
        try
        {
            if(!settings.RecordRoutes)
            {
                if(learnedEnabled) ClearCorrections(now);
                learnedEnabled=false;
                return;
            }
            learnedEnabled=true;
            if(!Stable || client.IsPvP) return;
            if(!startedRoads && OpenArchive() is {} store)
            {
                startedRoads=true;
                var request=store.LoadAsync();
                restoreRoads=Task.Run(async ()=>RoadHistory.Past(await request.ConfigureAwait(false)));
            }
            if(restoreRoads is {IsCompleted:true} job)
            {
                restoreRoads=null;
                if(job.IsCompletedSuccessfully)
                {
                    var utc=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    foreach(var mark in job.Result) roads.Remember(mark,utc,settings.CorrectionsClearedAt);
                }
                else _=job.Exception;
            }
            if(recording is {Any:true} recorder && recorder.Evidence is {} item)
                roads.Remember(item,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),settings.CorrectionsClearedAt);
            if(roads.Count==0 || now<nextReview) return;
            nextReview=now+900;
            confirmedRoads=0;
            uint area=client.TerritoryType,copy=client.Instance;
            if(area==0 || atlasZone!=area || atlas==null || !scene.Ready || flags[ConditionFlag.InCombat] ||
                objects.LocalPlayer is not {IsDead:false} player)
            {
                obstacles.SetHints(0,0,now,[]);
                return;
            }
            var verified=roads.Review(new(area,copy,atlas.Count),player.Position,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                (from,to)=>terrain.DryFooting(from) && terrain.BlockedEdge(from,to,out var last) &&
                    Vector3.DistanceSquared(last,from)<.65f*.65f);
            confirmedRoads=verified.Length;
            obstacles.SetHints(area,copy,now,verified);
        }
        catch
        {
            obstacles.SetHints(0,0,now,[]);
            confirmedRoads=0;
            nextReview=now+5000;
            recorderWarning="地形修正未能核实，继续常规选路";
        }
    }

    private void AnalysisPanel(ReplayTape? current)
    {
        if(ImGui.Button("清空地形修正")) ClearCorrections(Environment.TickCount64);
        ImGui.SameLine();
        ImGui.TextColored(Muted,settings.RecordRoutes?$"本机观察 {roads.Count} 条 · 附近复核 {confirmedRoads} 处":"记录已关闭，未使用修正");
        ImGui.TextWrapped("同一地形在多个片段重复受阻，且现场仍不可通行时，暂时提高该方向的绕行优先级。修正最久保留一小时，清空不影响已有回放。");
        if(analysis is not {IsCompleted:true} task)
        {
            ImGui.TextColored(Muted,reading!=null || analysis!=null?"正在分析本机记录…":"暂无记录");
            return;
        }
        if(!task.IsCompletedSuccessfully) { _=task.Exception; ImGui.TextWrapped("本次分析未完成，请刷新记录。"); return; }
        var sites=task.Result;
        if(sites.Length==0) { ImGui.TextWrapped("最近记录内没有地形受阻、重规划或楼层偏差线索。"); return; }
        ImGui.Spacing();
        ImGui.TextWrapped("按出现次数排列，优先显示所选区域。受阻表示现场检测未通过，路网差异和楼层偏差只用于排查。点位置可查看原始片段。");
        int shown=0;
        for(int pass=0;pass<2;pass++)
        foreach(var site in sites)
        {
            if((site.Tape.Zone==current?.Zone)!=(pass==0) || shown>=24) continue;
            var p=site.Point;
            string label=$"区域 {site.Tape.Zone} · X {p.X:F1}  Y {p.Y:F1}  Z {p.Z:F1}";
            if(ImGui.Selectable(label+"##site"+shown))
            {
                SelectReplay(site.Tape);
                replayIndex=site.Frame;
                focusedReplay=true;
                analysing=false;
                return;
            }
            ImGui.TextWrapped($"{site.Runs.Count} 段 · 受阻 {site.Blocks} · 重规划 {site.Replans} · 路网差异 {site.Disagreements} · 楼层偏差 {site.Levels}");
            ImGui.Spacing();
            shown++;
        }
    }

    private void SelectReplay(ReplayTape? tape)
    {
        replay=tape;
        playAt=0;
        replayIndex=0;
        if(tape==null) return;
        int index=Array.FindIndex(tape.Frames,f=>f.Event.Contains("进入水中"));
        if(index<0) index=tape.Find(0,1,true);
        replayIndex=Math.Max(0,index);
        focusedReplay=index>=0;
    }

    private static string Title(ReplayTape t)=>
        $"{DateTimeOffset.FromUnixTimeMilliseconds(t.UtcMs).LocalDateTime:MM-dd HH:mm:ss}   {t.Zone} · {t.Source} · {t.Result}"+(t.Fault?"  !":"");

    private void ReplayPanel()
    {
        if(reading is { IsCompleted:true } task)
        {
            reading=null;
            if(task.IsCompletedSuccessfully)
            {
                var tapes=task.Result;
                historyTapes=tapes;
                analysis=Task.Run(()=>ReplayAnalysis.Scan(tapes));
                SelectReplay(historyTapes.FirstOrDefault());
            }
            else { _=task.Exception; recorderWarning="历史记录读取失败"; }
        }
        if(ImGui.Button(analysing?"返回回放":"地形分析"))
        {
            analysing=!analysing;
            playAt=0;
        }
        if(analysing) { AnalysisPanel(replay); return; }
        if(replay is not {} tape)
        {
            if(reading==null) ImGui.TextWrapped("还没有记录。开始导航后，点顶部的刷新图标查看当前片段。预览和 PvP 不记录。");
            else ImGui.TextColored(Muted,"正在读取本机记录…");
            return;
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if(ImGui.BeginCombo("##replayList",Title(tape)))
        {
            try
            {
                foreach(var row in historyTapes)
                    if(ImGui.Selectable(Title(row)+"##"+row.Id,row.Id==tape.Id))
                        SelectReplay(row);
            }
            finally { ImGui.EndCombo(); }
        }
        if(replay!=tape) return;
        long now=Environment.TickCount64;
        var frames=tape.Frames;
        int end=frames[^1].Ms;
        void Seek(int i)
        {
            if(i<0) return;
            replayIndex=Math.Clamp(i,0,frames.Length-1);
            playAt=0;
        }
        if(playAt!=0)
        {
            long elapsed=playMs+Math.Max(0,now-playAt);
            replayIndex=tape.At((int)Math.Min(end,elapsed));
            if(elapsed>=end) playAt=0;
        }
        var gap=ImGui.GetStyle().ItemSpacing.X;
        var width=ImGui.GetContentRegionAvail().X;
        var cols=width>=6*(ImGui.CalcTextSize("下个异常").X+ImGui.GetFontSize())+5*gap?6:3;
        var button=new Vector2(Math.Max(1,MathF.Floor((width-(cols-1)*gap)/cols)),ImGui.GetFrameHeight());
        if(ImGui.Button(playAt==0?"播放":"暂停",button))
        {
            if(playAt==0)
            {
                if(replayIndex==frames.Length-1) replayIndex=0;
                playMs=frames[replayIndex].Ms;
                playAt=now;
            }
            else playAt=0;
        }
        ImGui.SameLine();
        if(ImGui.Button("上一帧",button)) Seek(replayIndex-1);
        ImGui.SameLine();
        if(ImGui.Button("下一帧",button)) Seek(replayIndex+1);
        if(cols==6) ImGui.SameLine();
        if(ImGui.Button("上个异常",button)) Seek(tape.Find(replayIndex-1,-1,true));
        ImGui.SameLine();
        if(ImGui.Button("下个异常",button)) Seek(tape.Find(replayIndex+1,1,true));
        ImGui.SameLine();
        if(ImGui.Button(focusedReplay?"看全程":"看局部",button)) focusedReplay=!focusedReplay;

        int ms=frames[replayIndex].Ms;
        ImGui.SetNextItemWidth(-1);
        if(ImGui.SliderInt("##replayTime",ref ms,0,Math.Max(1,end),$"{ms/1000f:F2} / {end/1000f:F2} 秒"))
            Seek(tape.At(ms));
        var draw=ImGui.GetWindowDrawList();
        Vector2 bar=ImGui.GetCursorScreenPos();
        float w=ImGui.GetContentRegionAvail().X;
        foreach(var item in frames)
        {
            if(item.Event.Length==0) continue;
            float dx=w*item.Ms/Math.Max(1,end);
            draw.AddLine(bar+new Vector2(dx,0),bar+new Vector2(dx,item.Alert?7:3),
                item.Alert?0xff7372ff:0xff80928e,item.Alert?2:1);
        }
        ImGui.Dummy(new(w,8));
        ReplayMap(tape,frames[replayIndex]);
    }

    private void ReplayDetails()
    {
        ImGui.TextColored(Amber,settings.RecordRoutes?"回放诊断 · 只读":"回放诊断 · 记录已关闭");
        if (replay is not { } tape)
        {
            ImGui.TextUnformatted("暂无记录。开启记录后，正常导航的路段会保存在本机。");
            return;
        }
        var frames=tape.Frames;
        var f=frames[replayIndex];
        int last=tape.Find(replayIndex,-1,false);
        if(last>=0)
        {
            var entry=frames[last];
            ImGui.TextColored(entry.Alert?new(1,.5f,.42f,1):Amber,$"{entry.Ms/1000f:F2} 秒");
            ImGui.SameLine();
            ImGui.TextUnformatted(entry.Event);
        }
        var state=f.Flags;
        string condition=state.HasFlag(Motion.Dive)?"潜水":state.HasFlag(Motion.Swim)?"水中":
            state.HasFlag(Motion.Fly)?"飞行":state.HasFlag(Motion.Jump)?"离地":"地面";
        string extra=(state.HasFlag(Motion.Mount)?" · 骑乘":"")+(state.HasFlag(Motion.Combat)?" · 战斗":"")+
            (state.HasFlag(Motion.Loading)?" · 加载":"")+(state.HasFlag(Motion.Risk)?" · 沿途威胁":"");
        string steer=state.HasFlag(Motion.Steering)?"引导中":"无引导";
        string input=string.IsNullOrEmpty(f.Source)?"旧记录未区分":f.Source;
        ImGui.TextUnformatted($"{f.Mode}路线 · {condition} · {steer}{extra} · 输入 {input} · 重规划 {f.Replans} 次 · {f.Status}");
        var p=f.Position;
        string floor=f.GroundY is {} y?$"{y:F2}":"未知";
        ImGui.TextUnformatted($"位置  X {p.X:F2}   Y {p.Y:F2}   Z {p.Z:F2}   ·   网格地高 {floor}   ·   实时威胁 {f.Threats}");
        if(f.Landing is {} landing)
            ImGui.TextUnformatted($"预计落点  X {landing.X:F2}   Y {landing.Y:F2}   Z {landing.Z:F2}");
        ImGui.TextColored(Muted,"紫线 规划   青线 实际   黄线 引导   红点 异常");
    }

    private void ReplayMap(ReplayTape tape,ReplayFrame f)
    {
        var draw=ImGui.GetWindowDrawList();
        var low=ImGui.GetCursorScreenPos();
        var size=Vector2.Max(Vector2.One,ImGui.GetContentRegionAvail());
        ImGui.InvisibleButton("##replayChart",size);
        if(ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) focusedReplay=!focusedReplay;
        var high=low+size;
        var view=new RouteView(f.Position);
        Vector3[] plan=f.Plan<0?[]:tape.Plans[f.Plan];
        if(focusedReplay)
        {
            view.Include(f.Position+new Vector3(8,0,8));
            view.Include(f.Position-new Vector3(8,0,8));
        }
        else
        {
            foreach(var frame in tape.Frames) view.Include(frame.Position);
            foreach(var point in plan) view.Include(point);
            view.Include(f.Goal);
        }
        var center=view.Center;
        float scale=view.Scale(size,Math.Min(38,size.Y*.4f));
        Vector2 At(Vector3 p)=>low+size*.5f+(RouteView.Flat(p)-center)*scale;
        draw.AddRectFilled(low,high,0xff201d19,5);
        draw.PushClipRect(low,high,true);
        try
        {
            float step=RouteView.Grid(scale)*scale;
            var origin=At(Vector3.Zero)-low;
            for(float x=origin.X%step;x<size.X;x+=step) draw.AddLine(low+new Vector2(x,0),low+new Vector2(x,size.Y),0x16ffffff);
            for(float y=origin.Y%step;y<size.Y;y+=step) draw.AddLine(low+new Vector2(0,y),low+new Vector2(size.X,y),0x16ffffff);
            for(int i=1;i<plan.Length;i++) draw.AddLine(At(plan[i-1]),At(plan[i]),0xffffa991,2);
            if(f.Next<plan.Length) draw.AddLine(At(f.Position),At(plan[f.Next]),0xaaffaa91,2);
            for(int i=1;i<tape.Frames.Length;i++)
            {
                var a=tape.Frames[i-1]; var b=tape.Frames[i];
                if(b.Ms-a.Ms<850 && Vector3.DistanceSquared(a.Position,b.Position)<15*15)
                    draw.AddLine(At(a.Position),At(b.Position),i<=replayIndex?0xffe4d149:0x44e4d149,2.6f);
            }
            foreach(var item in tape.Frames)
                if(item.Alert) draw.AddCircleFilled(At(item.Position),3.5f,0xff6164ff);
            var here=At(f.Position);
            if(f.Aim is {} aim)
            {
                draw.AddLine(here,At(aim),0xff55baff,2.8f);
                draw.AddCircleFilled(At(aim),3.5f,0xff55baff);
            }
            if(f.Block is {} block) { draw.AddCircle(At(block),7,0xff6164ff,16,2);draw.AddText(At(block)+new Vector2(9,0),0xff9496ff,"末个支撑点"); }
            if(f.Landing is {} jump) { draw.AddCircle(At(jump),6,0xff55baff,16,2);draw.AddText(At(jump)+new Vector2(9,0),0xff55baff,"预计落点"); }
            draw.AddCircle(At(f.Goal),6,0xff92eead,16,2);
            draw.AddCircleFilled(here,6,0xff191919);
            draw.AddCircleFilled(here,4,0xffffffff);
            if(size.Y>4*ImGui.GetFontSize())
                draw.AddText(low+new Vector2(9,7),0xffddd9d2,$"上方为北   每格 {RouteView.Grid(scale):G3} 米");
        }
        finally { draw.PopClipRect(); }
    }
}
