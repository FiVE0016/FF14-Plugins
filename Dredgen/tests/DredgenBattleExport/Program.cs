using System.IO.Compression;
using System.Text.Json;
using LocalToolkit;

int checks=0;
void Check(bool ok,string label)
{
    if(!ok) throw new InvalidDataException(label);
    ++checks;
}
string root=Path.Combine(args[0],"fixture-"+Guid.NewGuid().ToString("N"));
string directory=Path.Combine(root,"Journal");
Directory.CreateDirectory(directory);
var first=Guid.NewGuid().ToString("N");
var second=Guid.NewGuid().ToString("N");
var open=Guid.NewGuid().ToString("N");
const long zero=1798719681579;
const string marker="PrivateNameXYZ";
JournalRow Row(string trip,int offset,string action,string text,string owner="Dredgen")=>
    new(zero+offset,owner,trip,555555,"AABBCCDDEEFF",action,text,false,9988,
        new(991.125f,228.5f,663.5f),new(771.25f,995.5f,413.25f),"secretTape",marker);
string Page(params JournalRow[] rows)
{
    var path=Path.Combine(directory,"journey-"+Guid.NewGuid().ToString("N")+".jgz");
    using var gz=new GZipStream(File.Create(path),CompressionLevel.Fastest);
    JsonSerializer.Serialize(gz,rows,new JsonSerializerOptions{IncludeFields=true});
    return path;
}
Page(Row(first,0,"现场","职业 31，体力 61000/64000，盾 10%，自动，战斗，敌友 6/4，锁定 2"),
    Row(first,0,"PvP 对局","区域 1357，职业 31"),
    Row(first,2,"技能确认","技能 31415，命中 7，伤害效果 420，"+marker),
    Row(first,6,"移动·位移转向请求","本地移动样本 技能 47853 "+marker),
    Row(first,8,marker,"123456789012345678"),
    Row(first,10,"面板操作",Path.Combine(root,"Users",marker,"host")),
    Row(first,12,"技能确认","技能 1234567890，目标 1029384756"),
    Row(first,15,"本人伤害效果","承受 102（2 次，末次技能 31415），造成 323（1 次，末次技能 31415）"));
var endPage=Page(Row(first,16,"技能确认","命中 631","Sparrow"),
    Row(first,2001,"对局完成","尝试 4，倒地 1"),
    Row(first,2001,"本场技能统计","技能 31415，尝试 4，编号确认 2，本地未受理 1，游戏拒绝 0，未确认 1，命中 2，总伤害 325"),
    Row(second,2002,"狼狱单挑","区域 1357，职业 31"),
    Row(second,2003,"技能确认","命中 632"),
    Row(second,3001,"单挑结束","倒地 6"),
    Row(open,3100,"PvP 对局","区域 1357，职业 31"));
File.WriteAllText(Path.Combine(directory,"journey-"+Guid.NewGuid().ToString("N")+".jgz"),"bad");
var index=BattleArchive.Scan(root);
Check(index.Unreadable==1 && index.Partial==1,"corrupt and unclosed sessions");
Check(index.Battles.Length==2 && index.Battles[0].Trip==second,"sort by actual match start");
var choice=index.Battles.Single(b=>b.Trip==first);
Check(choice.Pages.Length==2 && choice.Count==9,"span pages, exclude other owner");
BattleArchive.Labels Terms(BattleArchive.Choice b)=>new("练习场",b.Jobs.ToDictionary(x=>x,_=>"示例职业"),
    b.Skills.ToDictionary(x=>x,_=>"示例技能"));
string Inspect(string path,string trip,out int count)
{
    Check(Path.GetFileName(path).Length==22 && !path.Contains(trip),"neutral archive name");
    using var zip=ZipFile.OpenRead(path);
    Check(zip.Entries.Select(e=>e.FullName).SequenceEqual(["summary.txt","timeline.json"]),"only allowed members");
    Check(zip.Entries.All(e=>e.LastWriteTime.Year==2000),"neutral member timestamps");
    string Read(string name) { using var reader=new StreamReader(zip.GetEntry(name)!.Open());return reader.ReadToEnd(); }
    string json=Read("timeline.json"), all=Read("summary.txt")+json;
    using var doc=JsonDocument.Parse(json);
    Check(doc.RootElement.GetProperty("Format").GetInt32()==1,"compatible v1 timeline");
    var events=doc.RootElement.GetProperty("Events");
    count=events.GetArrayLength();
    Check(events[0].GetProperty("ElapsedMs").GetInt32()==0,"relative time");
    Check(events[0].GetProperty("Type").GetString()==doc.RootElement.GetProperty("Battle").GetString() &&
          events[count-1].GetProperty("Type").GetString()==doc.RootElement.GetProperty("Result").GetString(),
          "opening and settlement stay at the edges when timestamps tie");
    foreach(var s in new[]{trip,"\"At\"","\"Owner\"","\"Key\"","\"Trip\"","\"Here\"","\"Target\"","\"Tape\"","\"Zone\"",
        "AABBCCDDEEFF","secretTape","1234567890","1029384756","991.125","771.25","1798719681579",marker,"Users",second})
        Check(!all.Contains(s),"disallowed field or identifier");
    Console.WriteLine($"events={count} reduced={doc.RootElement.GetProperty("Omitted").GetInt32()}");
    return all;
}
var content=Inspect(BattleArchive.Write(root,choice,Terms(choice)),first,out int exported);
Check(!choice.Skills.Contains(47853u) && !content.Contains("本地移动样本"),"local motion events stay out of the index and archive");
Check(exported==8 && !content.Contains("命中 631") && !content.Contains("命中 632"),"single match only");
Check(content.Contains("示例技能") && content.Contains("总伤害 325") && content.Contains("命中 7") &&
      !content.Contains("31415") && !content.Contains("1357"),"public labels not row identifiers");
Check(content.Contains("承受 102") && content.Contains("造成 323") && content.Contains("敌友 6/4"),"local damage and frame");
Check(!content.Contains("自愈判断") && !content.Contains("自愈效果"),"legacy recording invents no heal evidence");
File.Delete(endPage);
try { BattleArchive.Write(root,choice,Terms(choice)); throw new Exception("stale selection exported"); }
catch(FileNotFoundException) { Check(Directory.GetFiles(Path.Combine(root,"Exports")).Length==1,"no partial archive"); }

var healthy=new BattleArchive.HealDecision(60500,64000,7000,10000,true,65,true,false,null,
    "血量充足",null,-1,"跳过");
var low=healthy with {Hp=30000,Moving=true,Reason="等待复唱",Status=582,Remaining=.375f,Result="等待"};
var critical=low with {Hp=11000,Reason="紧急",Status=0,Remaining=0,Result="已提交"};
var sampler=new BattleArchive.HealSampler();
Check(sampler.Take(0,healthy) && !sampler.Take(10,healthy with {Hp=60490}),"healthy noise suppressed");
Check((low with {Hp=32001}).Risk==1 && (low with {Hp=32000}).Risk==2 &&
    (low with {Hp=32000,Threshold=35}).Risk==0,"urgent band follows half HP and configured threshold");
Check(sampler.Take(20,low with {Hp=33000}) && sampler.Take(21,low with {Hp=10900}),"low and critical crossings bypass heartbeat");
Check(sampler.Take(21,critical with {Result="尝试"}) && sampler.Take(21,critical) && !sampler.Take(22,critical),
    "same-tick attempt and result survive sample throttle without spamming");
Check(!sampler.Take(103,low with {Hp=10900,Remaining=.125f}) && sampler.Take(1021,low with {Hp=10900}),
    "countdown ticks do not obscure low-health heartbeat");
Check(sampler.Take(1271,low with {Hp=10900,Reason="受控"}),"new blocker preserved after throttle");
sampler=default;
int samples=0;
for(int t=0;t<60000;t+=5)
    if(sampler.Take(t,low with {Moving=t%10==0,Hp=(uint)(25000+t%4999),Remaining=(60000-t)/1000f})) samples++;
Check(samples is >=60 and <=240,"bounded minute with 12000 changing observations");
Check((low with {Reason=marker,Result=marker}).Detail().Contains("原因 其他，结果 未知") &&
      !(low with {Reason=marker,Result=marker}).Detail().Contains(marker),"closed vocabulary before persistence");
Check((healthy with {Status=uint.MaxValue,Remaining=float.NaN}).Detail().Contains("技能状态 未知，复唱 未知"),
    "unchecked readiness and invalid cooldown cannot imply availability");
Check(BattleArchive.HealEffect(-1)==BattleArchive.HealEffect(0) &&
      BattleArchive.HealEffect(long.MaxValue)==BattleArchive.HealEffect(0),"unknown or impossible effects are not zero heals");

string healTrip=Guid.NewGuid().ToString("N");
Page(Row(healTrip,4000,"PvP 对局","区域 1357，职业 31"),
    Row(healTrip,4010,"现场","职业 31，体力 30000/64000，魔力 7000/10000，移动 是，自动，战斗"),
    Row(healTrip,4020,"自愈判断",healthy.Detail()),
    Row(healTrip,4030,"自愈判断",low.Detail()),
    Row(healTrip,4040,"自愈判断",critical.Detail()),
    Row(healTrip,4050,"技能确认","技能 29711，返回码 0，命中 0，伤害效果 0，"+BattleArchive.HealEffect(14800)) with {Source="Dredgen"},
    Row(healTrip,4060,"技能确认","技能 29711，返回码 0，命中 0，伤害效果 0，"+BattleArchive.HealEffect(0)),
    Row(healTrip,4070,"技能确认","技能 31415，自身回复效果 9900"),
    Row(healTrip,4071,"技能确认","技能 31415，返回码 0，命中 0，伤害效果 0，自愈效果 14701") with {Source="Dredgen"},
    Row(healTrip,4072,"外部技能","技能 29711，返回码 0，命中 0，伤害效果 0，自愈效果 14702") with {Source="Dredgen"},
    Row(healTrip,4073,"后续效果","技能 29711，返回码 0，命中 0，伤害效果 0，自愈效果 14703") with {Source="玩家输入"},
    Row(healTrip,4074,"游戏拒绝","技能 29711，返回码 579，命中 0，伤害效果 0，自愈效果 14704") with {Source="Dredgen"},
    Row(healTrip,4075,"自愈判断",low.Detail().Replace("等待复唱",marker)),
    Row(healTrip,4076,"自愈判断",critical.Detail().Replace("已提交",marker)),
    Row(healTrip,4077,"自愈判断",low.Detail().Replace("7000", "1029384756")),
    Row(healTrip,4078,"自愈判断",low.Detail()+"，"+marker),
    Row(healTrip,4079,"自愈判断",low.Detail().Replace("等待复唱","无记录的原因")),
    Row(healTrip,4080,"技能确认","自愈效果 1234567890，魔力 1029384756/10000，移动 "+marker),
    Row(healTrip,4090,"对局完成","尝试 1，倒地 0"));
var healed=BattleArchive.Scan(root).Battles.Single(b=>b.Trip==healTrip);
var evidence=Inspect(BattleArchive.Write(root,healed,Terms(healed)),healTrip,out int healEvents);
Check(!evidence.Contains("自愈效果 1470"),"ignore other skills, manual or untrusted sources and declined actions");
Check(healEvents==14 && evidence.Contains("自愈判断抽样 3 条") && !evidence.Contains("无记录的原因"),
    "invalid decisions dropped rather than exporting free-form fields");
Check(evidence.Contains("魔力 7000/10000，移动 是，自动") && evidence.Contains("体力 30000/64000，魔力 7000/10000") &&
    evidence.Contains("自动自愈 开，阈值 65%，智能恢复 开，恢复预算 关") &&
    evidence.Contains("移动 是，技能状态 不可用（582），复唱 375 毫秒，原因 等待复唱，结果 等待") &&
    evidence.Contains("移动 未知，技能状态 未知，复唱 未知") &&
    evidence.Contains("技能状态 可用（0），复唱 0 毫秒，原因 紧急，结果 已提交"),"decision state preserved in anonymous export");
Check(evidence.Contains("自愈效果回执 1 条，观测合计 14800") && evidence.Contains("自愈效果 14800") &&
    evidence.Contains("自愈效果未观测") && !evidence.Contains("自愈效果 0") &&
    evidence.Contains("自身回复效果 9900") && !evidence.Contains("29711"),"only measured recuperate contributes, no raw skill ID");
var pending=new BattleArchive.ExternalSamples();
pending.Add(100,31415,false,true,false,"Sparrow");
pending.Add(101,31415,false,true,false,null);
pending.Add(102,31415,true,false,true,null);
pending.Add(103,31415,true,true,true,"Wayfinder");
pending.Add(104,31415,false,true,false,marker);
Check(pending.Take(250,out var sample) && sample.Source=="Sparrow" &&
    pending.Take(250,out sample) && sample.Source=="来源未明" &&
    pending.Take(250,out sample) && sample.Type=="辅助位移" && sample.Source=="混合输入" && !sample.Sent &&
    pending.Take(250,out sample) && sample.Source=="Wayfinder" && sample.Type=="外部位移" &&
    pending.Take(250,out sample) && sample.Source=="来源未明" && !pending.Take(250,out _),
    "one frame preserves exact per-action scope, unknown owner and assistance without inferring a player");
pending.Add(500,31415,false,true,false,"Sparrow");
Check(!pending.Take(1501,out _),"no expired action attribution");
for(uint i=1;i<=BattleArchive.ExternalSamples.Capacity+1;i++) pending.Add(1600,i,false,true,false,null);
Check(pending.Take(1600,out sample) && sample.Skill==2,"bounded external sample queue retains newest");
pending.Clear();
Check(!pending.Take(1600,out _),"no cross-match actions");

string sourceTrip=Guid.NewGuid().ToString("N");
JournalRow Input(int time,string type,string detail,string source="Dredgen")=>
    Row(sourceTrip,5000+time,type,detail) with {Source=source};
Page(Input(0,"PvP 对局","区域 1357，职业 31"),
    Input(1,"自动技能尝试","技能 31415，已提交，等待确认"),
    Input(2,"一键技能尝试","技能 31415，已提交，等待确认"),
    Input(3,"本场技能统计","技能 31415，尝试 2，命中 1"),
    Input(4,"本场技能统计","技能 31415，尝试 222，命中 123","Sparrow"),
    Input(5,"面板操作","单次连招","玩家输入"),
    Input(6,"外部技能","技能 31415，已观察到提交","LocalToolkit"),
    Input(7,"外部技能","技能 31415，已观察到提交",marker),
    Input(8,"外部位移","技能 31415，已观察到提交","玩家输入"),
    Input(9,"辅助位移","技能 31415，提交未确认","混合输入"),
    Input(10,"已确认地面追击路线","Sparrow"),
    Input(11,"已确认地面追击路线","TanLuZhe","TanLuZhe"),
    Input(12,"已确认地面追击路线","vnavmesh","Navex"),
    Input(13,"净化判断","变形时魔力不足"),
    Input(14,"圣灵药判断","等待安全站定，"+marker),
    Input(15,"对局完成","尝试 2，自动尝试 1，一键尝试 1，编号确认 1"));
var sourced=BattleArchive.Scan(root).Battles.Single(b=>b.Trip==sourceTrip);
var sourceFile=BattleArchive.Write(root,sourced,Terms(sourced));
var combined=Inspect(sourceFile,sourceTrip,out int inputCount);
Check(inputCount==16 && !combined.Contains("TanLuZhe") && !combined.Contains("vnavmesh") &&
    !combined.Contains("Navex") && !combined.Contains("自动操作统计"),"closed external labels and no automatic-only claim");
using(var zip=ZipFile.OpenRead(sourceFile))
{
    using var reader=new StreamReader(zip.GetEntry("summary.txt")!.Open());
    string summary=reader.ReadToEnd();
    Check(combined.Contains("变形时魔力不足") && combined.Contains("等待安全站定") && !combined.Contains(marker),
        "cleanse and elixir reasons retain only recognized terms");
    Check(summary.Contains("自动与一键合计") && summary.Contains("自动尝试 1，一键尝试 1") &&
        summary.Contains("尝试 2，命中 1") && !summary.Contains("尝试 222") &&
        summary.Contains("玩家面板操作与标记 1 条") && summary.Contains("（AETHER GHOST）抽样 1 条") &&
        summary.Contains("（来源未明）抽样 2 条") && summary.Contains("（混合输入）抽样 1 条"),
        "do not mix one-key presses, player panel events and outside scopes into automatic totals");
    using var stream=zip.GetEntry("timeline.json")!.Open();
    using var doc=JsonDocument.Parse(stream);
    var entries=doc.RootElement.GetProperty("Events");
    string? Origin(int index)=>entries[index].GetProperty("Source").GetString();
    Check(Origin(5)=="玩家输入" && Origin(8)=="来源未明" && Origin(10)=="SPARROW" &&
        Origin(11)=="其他插件" && Origin(12)=="来源未明","explicit input, legacy driver and conflicting driver");
}
if(args.Length>1)
{
    var actual=BattleArchive.Scan(args[1]);
    foreach(var match in actual.Battles.Take(2))
    {
        var path=BattleArchive.Write(root,match,Terms(match));
        Inspect(path,match.Trip,out int size);
        Check(size>1 && size<=match.Count,"bounded real timeline");
        File.Delete(path);
    }
}
Console.WriteLine($"PASS {checks}");
