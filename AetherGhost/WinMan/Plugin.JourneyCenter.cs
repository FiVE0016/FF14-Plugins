#if JOURNAL
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace LocalToolkit.WinMan;

internal sealed partial class WindowManagerModule
{
    private JourneyCenter? journeyCenter;
    private void DrawJourneyCenter() => (journeyCenter??=new JourneyCenter()).Draw();
}

// Read-only view: no pointer to a game service, IPC or movement component.
internal sealed class JourneyCenter
{
    private static readonly Vector4 Amber=new(1,.74f,.4f,1),Warning=new(1,.5f,.45f,1),Quiet=new(.65f,.73f,.8f,1);
    private JourneyHistory? history;
    private Task<JourneyHistory>? pending;
    private JournalTrip? trip;
    private int cursor,filter;
    private long playing,offset,marked;
    private bool closeUp,alerts,failed,focusMark,movement;
    private JournalTrip[] Groups(JourneyHistory data)=>movement?data.Movement:data.Trips;
    private string? summary;

    private void Refresh(bool mark=false)
    {
        if(JourneyJournal.Root is not {} root) {failed=true;return;}
        focusMark=mark;
        JourneyJournal.RequestFlush();
        pending=Task.Run(async ()=>{
            // Requests are consumed by each owner's framework update. No
            // dependency is created on the order in which plugins are loaded.
            await Task.Delay(450).ConfigureAwait(false);
            return JourneyHistory.Load(root);
        });
    }

    private bool Visible(JournalTrip group)=>(!alerts || group.Incidents.Length>0) &&
        (filter==0 || group.Rows.Any(r=>r.Owner==JourneyHistory.Names[filter-1]));
    private void Select(JournalTrip? item)
    {
        trip=item;
        cursor=item?.Focus()??0;
        summary=null;
        playing=0;
        closeUp=item?.Incidents.Length>0;
    }

    private static void Text(string value)
    {
        ImGui.PushTextWrapPos(0);
        try {ImGui.TextUnformatted(value);}
        finally {ImGui.PopTextWrapPos();}
    }
    private static string Clock(long t)=>DateTimeOffset.FromUnixTimeMilliseconds(t).LocalDateTime.ToString("HH:mm:ss.fff");
    private static string Line(JournalRow r)=>$"{Clock(r.At)}  {r.Action}  {JourneyHistory.Attribution(r)}"+
        (r.Attempt>0?$" · 第 {r.Attempt} 次":"")+
        (r.Detail.Length>0?"   "+r.Detail:"");
    private void Seek(int index)
    {
        if(trip==null || index<0 || index>=trip.Rows.Length) return;
        playing=0;cursor=index;summary=null;
    }
    private void Jump(bool forward)
    {
        if(trip==null) return;
        var list=movement?trip.Entries:trip.Incidents;
        if(list.Length==0) return;
        int at=Array.BinarySearch(list,cursor);
        at=at>=0?at+(forward?1:-1):~at-(forward?0:1);
        Seek(list[(at+list.Length)%list.Length]);
        closeUp=true;
    }

    internal void Draw()
    {
        long now=System.Environment.TickCount64;
        if(history==null && pending==null && !failed) Refresh();
        if(pending is {IsCompleted:true} ready)
        {
            pending=null;
            if(ready.IsCompletedSuccessfully)
            {
                history=ready.Result;failed=false;
                Select(focusMark?history.Trips.FirstOrDefault(g=>g.Manual)??history.Trips.FirstOrDefault():
                    Groups(history).FirstOrDefault(Visible));
            }
            else { _=ready.Exception; failed=true; }
            focusMark=false;
        }
        bool narrow=ImGui.GetContentRegionAvail().X<ImGui.GetFontSize()*33;
        bool enabled=JourneyJournal.Enabled;
        if(ImGui.Button("标记刚才") && enabled)
        {
            JourneyJournal.Mark();
            marked=now+15000;filter=0;alerts=movement=false;Refresh(true);
        }
        ImGui.SameLine();
        if(ImGui.Button("刷新记录") && pending==null) Refresh();
        if(!narrow) ImGui.SameLine();
        if(ImGui.Checkbox("本次统一记录",ref enabled)) JourneyJournal.Pause(!enabled);
        if(ImGui.IsItemHovered()) ImGui.SetTooltip("仅影响四款插件的统一记录。本机存储，重启游戏后开启。原有专项记录沿用各自设置。");
        if(!enabled) Text("统一记录已暂停。已有片段仍可回放。");
        if(marked>now) ImGui.TextColored(Amber,$"已标记 · 继续收集 {(marked-now+999)/1000} 秒");
        else if(marked!=0 && pending==null) {marked=0;Refresh(true);}
        if(pending!=null) ImGui.TextColored(Quiet,"正在读取本机记录…");
        if(failed || JourneyJournal.Error!=null) Text(JourneyJournal.Error??"暂时无法读取回放，请刷新。");
        if(history is not {} data) return;
        if(data.Skipped>0) Text($"已跳过 {data.Skipped} 条损坏或不可读的记录。");
        if(data.Truncated) Text("仅显示近期片段，较早的行程可能只保留后半段。");
        if(data.FaultSummary.Length>0) Text("近期标记   "+data.FaultSummary);
        ImGui.SetNextItemWidth(narrow?130:170);
        if(ImGui.BeginCombo("##owner",filter==0?"全部记录方":JourneyHistory.Label(JourneyHistory.Names[filter-1])+"记录"))
        {
            try
            {
                for(int i=0;i<=JourneyHistory.Names.Length;i++)
                {
                    if(!ImGui.Selectable(i==0?"全部记录方":JourneyHistory.Label(JourneyHistory.Names[i-1])+"记录",i==filter)) continue;
                    filter=i;Select(Groups(data).FirstOrDefault(Visible));
                }
            }
            finally{ImGui.EndCombo();}
        }
        ImGui.SameLine();
        if(ImGui.Checkbox("移动取证",ref movement))
        {
            alerts=false;Select(Groups(data).FirstOrDefault(Visible));
        }
        if(movement)
        {
            Text("按时间对照方向输入、移动建议、实际写轴与位置变化。行程活跃不代表正在写轴。");
        }
        else
        {
            if(!narrow) ImGui.SameLine();
            if(ImGui.Checkbox("仅异常",ref alerts)) Select(Groups(data).FirstOrDefault(Visible));
        }
        if(trip==null)
        {
            Text("暂无符合筛选的记录。行程中可以标记刚才，保存已采集的前 60 秒及后 15 秒。");
            return;
        }
        ImGui.SetNextItemWidth(-1);
        if(ImGui.BeginCombo("##trips",trip.Title))
        {
            try
            {
                foreach(var item in Groups(data))
                {
                    if(!Visible(item)) continue;
                    if(ImGui.Selectable(item.Title+"##"+item.Id,trip==item)) Select(item);
                }
            }
            finally{ImGui.EndCombo();}
        }
        if(trip is not {} g) return;
        Text(g.Summary);
        var rows=g.Rows;
        if(playing!=0)
        {
            long stamp=offset+Math.Max(0,now-playing);
            cursor=g.At(stamp);
            if(stamp>=g.Last) playing=0;
        }
        if(ImGui.Button(playing==0?"播放":"暂停"))
        {
            if(playing!=0) playing=0;
            else {if(cursor>=rows.Length-1) cursor=0;playing=now;offset=rows[cursor].At;summary=null;}
        }
        ImGui.SameLine();
        if(ImGui.Button("上一帧")) Seek(cursor-1);
        ImGui.SameLine();
        if(ImGui.Button("下一帧")) Seek(cursor+1);
        if(!narrow) ImGui.SameLine();
        if(ImGui.Button(movement?"上条事件":"上个异常")) Jump(false);
        ImGui.SameLine();
        if(ImGui.Button(movement?"下条事件":"下个异常")) Jump(true);
        ImGui.SameLine();
        if(ImGui.Button("摘要")) {playing=0;summary=summary==null?BuildSummary(g,cursor):null;}
        float sec=(rows[cursor].At-g.Start)*.001f;
        ImGui.SetNextItemWidth(-1);
        if(ImGui.SliderFloat("##timeline",ref sec,0,Math.Max(.01f,(g.Last-g.Start)*.001f),"%.2f 秒"))
            Seek(g.At(g.Start+(long)Math.Round(sec*1000)));
        var left=ImGui.GetCursorScreenPos();
        float width=ImGui.GetContentRegionAvail().X;
        var draw=ImGui.GetWindowDrawList();
        foreach(int index in g.Incidents)
        {
            float x=width*(rows[index].At-g.Start)/Math.Max(1,g.Last-g.Start);
            draw.AddLine(left+new Vector2(x,0),left+new Vector2(x,6),0xff6164ff,2);
        }
        ImGui.Dummy(new(width,7));
        var row=rows[cursor];
        ImGui.TextColored(row.Fault?Warning:Amber,Clock(row.At)+"  "+row.Action+
            (row.Attempt>0?$"  第 {row.Attempt} 次":""));
        Text(JourneyHistory.Attribution(row));
        if(ImGui.IsItemHovered()) ImGui.SetTooltip("来源说明这条记录对应的操作。导航发起方按 SPARROW 票据核对。\n没有输入证据的现场和缺少来源的旧记录均标为来源未明。");
        if(row.Detail.Length>0) Text(row.Detail);
        if(summary!=null)
        {
            if(ImGui.Button("复制诊断摘要")) ImGui.SetClipboardText(summary);
            Text(summary);
        }
        DrawScene(data,g,cursor);
        ImGui.Separator();
        ImGui.TextColored(Quiet,"事件与输入来源变化 · 点击定位");
        int anchor=Array.BinarySearch(g.Entries,cursor);
        if(anchor<0) anchor=~anchor-1;
        int start=Math.Clamp(anchor-3,0,Math.Max(0,g.Entries.Length-8));
        for(int i=start;i<Math.Min(g.Entries.Length,start+8);i++)
        {
            int index=g.Entries[i];
            var evt=rows[index];
            if(evt.Fault) ImGui.PushStyleColor(ImGuiCol.Text,Warning);
            try
            {
                var line=Line(evt);
                if(ImGui.Selectable(line+"##evt"+index,anchor==i)) Seek(index);
                if(ImGui.IsItemHovered()) ImGui.SetTooltip(line.Replace("%","％"));
            }
            finally{if(evt.Fault) ImGui.PopStyleColor();}
        }
        if(g.Entries.Length>8)
        {
            if(ImGui.Button("更早事件")) Seek(g.Entries[Math.Max(0,start-5)]);
            ImGui.SameLine();
            if(ImGui.Button("之后事件")) Seek(g.Entries[Math.Min(g.Entries.Length-1,start+8)]);
        }
    }

    private static string BuildSummary(JournalTrip trip,int index)
    {
        int[] nearby=trip.Entries.Append(index).Distinct().OrderBy(i=>Math.Abs(i-index)).Take(7).Order().ToArray();
        return trip.Title+"\n"+trip.Summary+"\n"+
            string.Join("\n",nearby.Select(i=>Line(trip.Rows[i])));
    }

    private void DrawScene(JourneyHistory data,JournalTrip g,int index)
    {
        var rows=g.Rows;
        int sample=index;
        while(sample>=0 && rows[sample].Here==null && rows[index].At-rows[sample].At<3000) sample--;
        if(sample<0 || rows[sample].Here is not {} p || rows[index].At-rows[sample].At>=3000) return;
        var point=rows[sample];
        var zone=point.Zone;
        Vector3[] plan=[];
        Vector3? landing=null,goal=null,block=null;
        if(data.Paths.TryGetValue(point.Tape,out var path))
        {
            int f=Array.FindLastIndex(path.Frames,v=>v.Ms<=point.At-path.UtcMs);
            if(f>=0)
            {
                var a=path.Frames[f];
                if(a.Plan>=0) plan=path.Plans[a.Plan];
                goal=a.Goal; landing=a.Landing;block=a.Block;
                string state=(a.Flags&8)!=0?"潜水":(a.Flags&4)!=0?"水中":(a.Flags&16)!=0?"飞行":"地面";
                if((a.Flags&32)!=0) state+=" · 骑乘";
                if((a.Flags&2)!=0) state+=" · 离地";
                if((a.Flags&1)!=0) state+=" · 引导中";
                Text($"{state} · {a.Status} · 高度 {p.Y:F2} 米"+
                    (a.GroundY is {} h?$" · 网格地高 {h:F2} 米":""));
            }
        }
        if(ImGui.Button(closeUp?"全程":"局部")) closeUp=!closeUp;
        ImGui.SameLine();
        ImGui.TextColored(Quiet,$"区域 {zone}  ·  青线轨迹  紫线规划  黄线引导");
        Vector2 low=ImGui.GetCursorScreenPos();
        var size=new Vector2(Math.Max(120,ImGui.GetContentRegionAvail().X),Math.Clamp(ImGui.GetContentRegionAvail().Y*.55f,140,390));
        ImGui.InvisibleButton("##scene",size);
        var draw=ImGui.GetWindowDrawList();
        var high=low+size;
        Vector2 Flat(Vector3 a)=>new(a.X,a.Z);
        var min=Flat(p);var max=min;
        void Include(Vector3 a){ min=Vector2.Min(Flat(a),min);max=Vector2.Max(Flat(a),max); }
        bool Same(JournalRow r)=>r.Zone==zone && r.Owner==point.Owner && r.Here!=null && r.Trip==point.Trip;
        if(!closeUp)
        {
            foreach(var r in rows) if(Same(r)) Include(r.Here!.Value);
            foreach(var a in plan) Include(a);
            if(goal is {} end) Include(end);
        }
        var center=(max+min)*.5f;
        var extent=Vector2.Max(max-min,new(16,16));
        float scale=Math.Max(.0001f,Math.Min((size.X-28)/extent.X,(size.Y-28)/extent.Y));
        Vector2 At(Vector3 a)=>low+size*.5f+(Flat(a)-center)*scale;
        draw.AddRectFilled(low,high,0xff201d19,5);
        draw.PushClipRect(low,high,true);
        try
        {
            for(int i=1;i<10;i++)
            {
                float x=low.X+size.X*i/10;
                draw.AddLine(new(x,low.Y),new(x,high.Y),0x13ffffff);
                float y=low.Y+size.Y*i/10;
                draw.AddLine(new(low.X,y),new(high.X,y),0x13ffffff);
            }
            for(int i=1;i<plan.Length;i++) draw.AddLine(At(plan[i-1]),At(plan[i]),0xffffa991,2);
            JournalRow? prev=null;
            for(int i=0;i<rows.Length;i++)
            {
                var next=rows[i];
                if(!Same(next)) continue;
                if(prev?.Here is {} a && next.At-prev.At<1650 && next.Key==prev.Key &&
                   Vector3.DistanceSquared(a,next.Here!.Value)<28*28)
                    draw.AddLine(At(a),At(next.Here.Value),i<=index?0xffe4d149:0x48e4d149,2);
                if(next.Fault) draw.AddCircleFilled(At(next.Here!.Value),4,0xff6164ff);
                prev=next;
            }
            if(goal is {} last) draw.AddCircle(At(last),6,0xff92eead,16,2);
            if(point.Target is {} aim) draw.AddLine(At(p),At(aim),0xff55baff,3);
            if(block is {} wall) draw.AddCircle(At(wall),8,0xff6164ff,16,2);
            if(landing is {} land) draw.AddCircle(At(land),6,0xff55baff,16,2);
            draw.AddCircleFilled(At(p),6,0xff201d19);
            draw.AddCircleFilled(At(p),4,0xffffffff);
            draw.AddText(low+new Vector2(6,5),0xffcccccc,"北 ↑  "+JourneyHistory.Label(point.Owner)+"记录");
        }
        finally {draw.PopClipRect();}
    }
}
#endif
