#if JOURNAL
using System.Numerics;

namespace LocalToolkit.WinMan;

// Load immutable snapshots without any plugin calls. A navigation ticket
// connects the initiating plugin to Sparrow; coincident times never do.
internal sealed record JournalPoint(int Ms,Vector3 Position,Vector3 Goal,Vector3? Aim,int Plan,int Next,
    string Mode,int Flags,string Status,string Event,bool Alert,Vector3? Landing,Vector3? Block,float? GroundY,
    int Replans,int Threats,string Source="");

internal sealed record JournalPath(string Id,long UtcMs,uint Zone,string Source,string Result,bool Fault,
    JournalPoint[] Frames,Vector3[][] Plans,int Format)
{
    internal bool Valid()
    {
        if(Format!=1 || !Guid.TryParseExact(Id,"N",out _) || UtcMs is <=0 or >253400000000000 ||
           Source is {Length:>64} || Result is {Length:>300} ||
           Frames is not {Length:>0 and <=3100} || Plans is not {Length:<=3100}) return false;
        static bool ValidPoint(Vector3? p)=>!p.HasValue || p.Value.LengthSquared()<1e9f;
        int last=-1;
        foreach(var line in Plans) if(line==null || line.Length>4096 || line.Any(v=>!ValidPoint(v))) return false;
        foreach(var f in Frames)
        {
            if(f==null || f.Ms<last || f.Ms is <0 or >86400000 || !ValidPoint(f.Position) ||
                !ValidPoint(f.Goal) || !ValidPoint(f.Landing) || !ValidPoint(f.Block) || !ValidPoint(f.Aim) ||
                f.Event is not {Length:<=512} || f.Status is not {Length:<=300} || f.Source is {Length:>32} ||
                f.Plan< -1 || f.Plan>=Plans.Length || f.Next<0 || f.Plan>=0 && f.Next>Plans[f.Plan].Length)
                return false;
            last=f.Ms;
        }
        return true;
    }
}

internal sealed class JournalTrip
{
    internal readonly JournalRow[] Rows;
    internal readonly int[] Entries,Incidents;
    internal readonly string Title,Summary;
    internal readonly string Id;
    internal readonly bool Manual;
    internal long Start=>Rows[0].At;
    internal long Last=>Rows[^1].At;

    internal JournalTrip(string id,JournalRow[] rows,bool marked=false)
    {
        Rows=rows;Id=id;Manual=marked;
        // Show changes in observed input even when there is no separate action.
        // Interleaved observers must not manufacture transitions for one another.
        Dictionary<(string Owner,string Trip,string Key),string> previous=[];
        List<int> entries=[];
        int events=0;
        for(int i=0;i<rows.Length;i++)
        {
            var row=rows[i];
            if(row.Action!="现场"){events++;entries.Add(i);continue;}
            var key=(row.Owner,row.Trip,row.Key);
            var source=JourneyHistory.Label(row.Source);
            if((previous.GetValueOrDefault(key)??"来源未明")!=source) entries.Add(i);
            previous[key]=source;
        }
        Entries=entries.ToArray();
        Incidents=Entries.Where(i=>rows[i].Fault).ToArray();
        var modules=rows.Select(r=>JourneyHistory.Label(r.Owner)).Distinct();
        string module=marked?"手动标记 · 同时段":string.Join(" / ",modules);
        var header=rows.FirstOrDefault(r=>r.Action!="现场" && r.Owner!="Sparrow")??
            rows.FirstOrDefault(r=>r.Action!="现场")??rows[0];
        var first=DateTimeOffset.FromUnixTimeMilliseconds(Start).LocalDateTime;
        Title=$"{first:MM-dd HH:mm:ss}  {module}  {(marked?"":header.Action)}"+(Incidents.Length>0?"  !":"");
        int attempts=rows.Where(r=>r.Key.Length>0).Select(r=>r.Key).Distinct().Count();
        if(id.StartsWith("motion",StringComparison.Ordinal))
        {
            var focus=rows[Focus()];
            Title=$"{first:MM-dd HH:mm:ss}  {focus.Action}  ·  {events} 条";
            Summary=$"{first:HH:mm:ss} 至 {DateTimeOffset.FromUnixTimeMilliseconds(Last).LocalDateTime:HH:mm:ss} · {module} · 按时间对照";
            return;
        }
        Summary=$"{(Last-Start)*.001:F1} 秒 · {events} 条事件 · {Incidents.Length} 个标记"+
            (attempts>0?$" · 快雀请求 {attempts} 次":"")+(marked?" · 仅按时间对照":$" · 编号 {id[..Math.Min(8,id.Length)]}");
    }
    internal int At(long stamp)
    {
        int lo=0,hi=Rows.Length;
        while(lo+1<hi)
        {
            int mid=(lo+hi)/2;
            if(Rows[mid].At<=stamp) lo=mid;
            else hi=mid;
        }
        return lo;
    }
    internal int Focus()
    {
        if(Id.StartsWith("motion",StringComparison.Ordinal))
        {
            int i=Array.FindIndex(Rows,r=>r.Action is "移动·反向位移" or "移动·朝向变化" or "移动·BMR 建议");
            return i<0?0:i;
        }
        int first=Array.FindIndex(Rows,r=>Manual?r.Action=="手动标记":
            r.Action.Contains("进入水中") || r.Detail.Contains("进入水中"));
        return first>=0?first:Incidents.Length>0?Incidents[0]:0;
    }
}

internal sealed class JourneyHistory
{
    internal static readonly string[] Names=["LocalToolkit","Dredgen","Wayfinder","Sparrow"];
    internal static string Label(string? source)=>source switch
    {
        "LocalToolkit" or "AETHER GHOST"=>"机灵","Wayfinder" or "WAYFINDER"=>"寻迹者",
        "Sparrow" or "SPARROW"=>"快雀","Dredgen" or "DREDGEN"=>"DREDGEN",
        null or ""=>"来源未明",
        _=>string.IsNullOrWhiteSpace(source) || source.Any(char.IsControl)?"来源未明":source
    };
    internal static string Attribution(JournalRow row)
    {
        var source=Label(row.Source);
        string origin=source=="来源未明"?source:$"来源 {source}";
        string request=row.Owner!="Sparrow" || row.Key.Length==0 && row.Tape.Length==0 ? "" :
            row.Caller.Length>0?$" · 导航由{Label(row.Caller)}发起":" · 导航发起方未明";
        return $"{origin}{request} · {Label(row.Owner)}记录";
    }
    internal readonly Dictionary<string,JournalPath> Paths=[];
    internal JournalTrip[] Trips=[];
    internal JournalTrip[] Movement=[];
    internal string FaultSummary="";
    internal int Skipped;
    internal bool Truncated;
    internal static JourneyHistory Load(string root)
    {
        var result=new JourneyHistory();
        List<JournalRow> rows=[];
        foreach(string owner in Names)
        {
            string folder=Path.Combine(root,owner,"Journal");
            if(!Directory.Exists(folder)) continue;
            int count=0;
            try
            {
                foreach(var file in JourneyJournal.Files(folder).Take(64))
                {
                    try
                    {
                        var segment=JourneyJournal.Read<JournalRow[]>(file);
                        if(segment is not {Length:>0 and <=1200}) { result.Skipped++;continue; }
                        foreach(var item in segment)
                        {
                            if(item==null || item.Owner!=owner || !Guid.TryParseExact(item.Trip,"N",out _) ||
                                item.At is <=0 or >253400000000000 || item.Action is not {Length:<=64} ||
                                item.Detail is not {Length:<=220} || item.Tape is not {Length:<=32} ||
                                item.Key is not {Length:<=16} || item.Source is {Length:>32} ||
                                item.Here is {} p && !(p.LengthSquared()<1e9f) ||
                                item.Target is {} q && !(q.LengthSquared()<1e9f)) {result.Skipped++;continue;}
                            rows.Add(item);
                        }
                        count+=segment.Length;
                        if(count>=16000){result.Truncated=true;break;}
                    }
                    catch {result.Skipped++;}
                }
            }
            catch {result.Skipped++;}
        }
        var replay=Path.Combine(root,"Sparrow","Replay");
        if(Directory.Exists(replay))
        try
        {
            foreach(var file in new DirectoryInfo(replay).EnumerateFiles("sparrow-replay-*.sgr")
                .Where(f=>(f.Attributes&FileAttributes.ReparsePoint)==0)
                .OrderByDescending(f=>f.LastWriteTimeUtc).Take(16))
            {
                try
                {
                    var t=JourneyJournal.Read<JournalPath>(file,8*1024*1024);
                    if(t==null || !t.Valid() || file.Name!="sparrow-replay-"+t.Id+".sgr")
                    { result.Skipped++;continue; }
                    result.Paths[t.Id]=t;
                }
                catch {result.Skipped++;}
            }
        }
        catch {result.Skipped++;}
        result.Join(rows);
        return result;
    }

    private void Join(List<JournalRow> rows)
    {
        static bool Ticket(string key)=>key.Length==16 && key!="0000000000000000" && key.All(char.IsAsciiHexDigit);
        var links=rows.Where(r=>r.Owner!="Sparrow" && r.Action!="现场" && Ticket(r.Key))
            .GroupBy(r=>r.Key,StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Select(r=>(r.Owner,r.Trip,r.Attempt)).Distinct().Count()==1)
            .ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
        foreach(var group in rows.Where(r=>r.Owner=="Sparrow" && Ticket(r.Key))
            .GroupBy(r=>r.Key,StringComparer.OrdinalIgnoreCase))
            if(group.Select(r=>r.Trip).Distinct().Count()!=1) links.Remove(group.Key);
        for(int i=0;i<rows.Count;i++)
        {
            var r=rows[i];
            if(r.Owner=="Sparrow" && links.TryGetValue(r.Key,out var caller))
                rows[i]=r with {Trip=caller.Trip,Attempt=caller.Attempt,Caller=caller.Owner};
        }
        var tapes=rows.Where(r=>r.Owner=="Sparrow" && r.Tape.Length>0)
            .GroupBy(r=>r.Tape).Where(g=>g.Select(r=>(r.Trip,r.Key)).Distinct().Count()==1)
            .ToDictionary(g=>g.Key,g=>g.First());
        rows.RemoveAll(r=>r.Owner=="Sparrow" && tapes.ContainsKey(r.Tape) && Paths.ContainsKey(r.Tape) &&
            r.Action is "现场" or "导航异常" or "导航事件" or "路线快照");
        foreach(var t in Paths.Values)
        {
            tapes.TryGetValue(t.Id,out var parent);
            for(int i=0;i<t.Frames.Length;i++)
            {
                var f=t.Frames[i];
                string type=f.Event.Length==0?"现场":f.Alert?"导航异常":"导航事件";
                string text=f.Event.Length==0?f.Status:f.Event;
                if(i==0 && parent==null) { type="历史路线";text=t.Source+" · "+t.Result+" · "+text; }
                // Tape.Source describes the route, never the input at a frame.
                rows.Add(new JournalRow(t.UtcMs+f.Ms,"Sparrow",parent?.Trip??t.Id,parent?.Attempt??0,
                    parent?.Key??"",type,text,f.Alert,t.Zone,f.Position,f.Aim,t.Id,f.Source)
                    { Caller=parent?.Caller??"" });
            }
        }
        var all=rows.OrderBy(r=>r.At).ToArray();
        // Separate time slices across plugins. Do not assign an initiating
        // plugin by time proximity or alter actual trip/ticket associations.
        var motion=all.Where(r=>r.Action.StartsWith("移动·",StringComparison.Ordinal) ||
            r.Action.Contains("探路者",StringComparison.Ordinal) || r.Action.Contains("传送",StringComparison.Ordinal) ||
            r.Action is "旅行让出操作" or "快雀调整站位" or "手动标记").ToArray();
        List<JournalTrip> windows=[];
        for(int start=0;start<motion.Length;)
        {
            int end=start+1;
            uint zone=motion[start].Zone;
            while(end<motion.Length && motion[end].At-motion[end-1].At<=10000 && motion[end].At-motion[start].At<45000)
            {
                uint next=motion[end].Zone;
                if(zone!=0 && next!=0 && next!=zone) break;
                if(next!=0) zone=next;
                end++;
            }
            windows.Add(new("motion"+start,motion[start..end]));
            start=end;
        }
        windows.Reverse();
        Movement=windows.ToArray();
        var groups=all.GroupBy(r=>r.Trip).Select(g=>new JournalTrip(g.Key,g.ToArray())).ToList();
        foreach(long at in all.Where(r=>r.Action=="手动标记").Select(r=>r.At).Distinct().TakeLast(16))
        {
            var slice=all.Where(r=>r.At>=at-60000 && r.At<=at+15000).ToArray();
            groups.Add(new("mark"+at,slice,true));
        }
        Trips=groups.OrderByDescending(g=>g.Last).ThenByDescending(g=>g.Manual).ToArray();
        var reasons=all.Where(r=>r.Fault && r.Action!="手动标记").GroupBy(r=>
            r.Owner=="Sparrow" && r.Detail.Contains("进入水中")?"入水":
            r.Owner=="Sparrow" && r.Detail.Contains("重规划")?"重规划":r.Action)
            .OrderByDescending(g=>g.Count()).Take(4).Select(g=>$"{g.Key} ×{g.Count()}");
        FaultSummary=string.Join("  ·  ",reasons);
    }
}
#endif
