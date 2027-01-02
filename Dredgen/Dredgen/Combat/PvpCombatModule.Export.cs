using System.Diagnostics;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private Task<BattleArchive.Index>? battleScan;
    private Task<string>? battleWrite;
    private BattleArchive.Index? battleIndex;
    private int battleSelection=-1;
    private string[] battleLabels=[];
    private string? archivePath;
    private string archiveMessage="";
    private bool openedHistory;

    private string BattleMap(uint zone) =>
        data.GetExcelSheet<TerritoryType>().GetRowOrDefault(zone)?.PlaceName.ValueNullable?.Name
            .ExtractText(useSoftHyphen:false) is {Length:>0} name ? name : "未知战场";

    private string BattleLabel(BattleArchive.Choice match)
    {
        var at=DateTimeOffset.FromUnixTimeMilliseconds(match.Start).ToLocalTime();
        var span=TimeSpan.FromMilliseconds(match.End-match.Start);
        string result=match.Result is "对局完成" or "单挑结束"?"":" · 片段";
        return $"{at:yyyy-MM-dd HH:mm:ss}  ·  {BattleMap(match.Zone)}  ·  {GaugeJob(match.Job)}  ·  {(int)span.TotalMinutes}:{span.Seconds:00}{result}";
    }

    // Resolve public game terms on the plugin thread. The archive worker
    // receives only strings from standard game sheets, never game services.
    private BattleArchive.Labels BattleNames(BattleArchive.Choice match)
    {
        var actions=data.GetExcelSheet<Lumina.Excel.Sheets.Action>();
        var skills=new Dictionary<uint,string>();
        int unknown=0;
        foreach(uint id in match.Skills)
        {
            var name=actions.GetRowOrDefault(id)?.Name.ExtractText(useSoftHyphen:false);
            skills[id]=string.IsNullOrWhiteSpace(name)?$"未命名技能 {++unknown}":name;
        }
        return new(BattleMap(match.Zone),match.Jobs.ToDictionary(id=>id,GaugeJob),skills);
    }

    private void LoadHistory()
    {
        if(battleScan!=null || battleWrite!=null) return;
        openedHistory=true;
        archiveMessage="";
        var directory=pi.ConfigDirectory.FullName;
        battleScan=Task.Run(()=>BattleArchive.Scan(directory));
    }

    private void PollArchive()
    {
        if(battleScan is {IsCompleted:true} scan)
        {
            battleScan=null;
            var old=battleIndex!=null && battleSelection>=0 ? battleIndex.Battles[battleSelection].Trip : null;
            battleSelection=-1;
            battleIndex=null;
            try
            {
                var index=scan.GetAwaiter().GetResult();
                battleLabels=index.Battles.Select(BattleLabel).ToArray();
                battleIndex=index;
                battleSelection=Array.FindIndex(index.Battles,b=>b.Trip==old);
                if(battleSelection<0) archivePath=null;
            }
            catch(Exception) { archiveMessage="未能读取本机对局，请稍后刷新。"; }
        }
        if(battleWrite is {IsCompleted:true} output)
        {
            battleWrite=null;
            try
            {
                archivePath=output.GetAwaiter().GetResult();
                archiveMessage="已生成 "+Path.GetFileName(archivePath)+"。只需分享这个 ZIP。";
            }
            catch(Exception)
            {
                archivePath=null;
                archiveMessage="导出失败。请刷新列表确认记录仍在，并检查保存目录和磁盘空间。";
            }
        }
    }

    internal void DrawBattleExport()
    {
        ToolboxUi.Section("匿名导出单场战斗");
        if(!openedHistory) LoadHistory();
        PollArchive();
        var busy=battleScan!=null || battleWrite!=null;
        ImGui.BeginDisabled(busy);
        try
        {
            if(ImGui.Button("刷新对局")) LoadHistory();
            if(battleIndex is {} index)
            {
                ImGui.SameLine();
                ImGui.TextWrapped($"本机留存 {index.Battles.Length} 场或片段"+
                    (index.Partial>0?$"，未结算或缺少边界 {index.Partial} 项":"")+
                    (index.Unreadable>0?$"，未能读取 {index.Unreadable} 页":""));
                if(index.Battles.Length>0)
                {
                    ImGui.SetNextItemWidth(-1);
                    if(ImGui.BeginCombo("##DredgenHistory",battleSelection<0?"按本机时间、战场和职业选择一场":battleLabels[battleSelection]))
                    {
                        try
                        {
                            for(int i=0;i<battleLabels.Length;i++)
                            {
                                if(!ImGui.Selectable(battleLabels[i]+"###battle"+i,i==battleSelection)) continue;
                                battleSelection=i;
                                archivePath=null;
                                archiveMessage="";
                            }
                        }
                        finally { ImGui.EndCombo(); }
                    }
                    if(battleSelection>=0)
                    {
                        var match=index.Battles[battleSelection];
                        ImGui.TextWrapped($"{match.Kind} · {match.Result} · {match.Count} 条本机记录");
                        if(ImGui.Button("导出匿名 ZIP") && battleScan==null && battleWrite==null)
                        {
                            archiveMessage="";
                            archivePath=null;
                            try
                            {
                                var folder=pi.ConfigDirectory.FullName;
                                var names=BattleNames(match);
                                battleWrite=Task.Run(()=>BattleArchive.Write(folder,match,names));
                            }
                            catch(Exception) { archiveMessage="游戏数据尚未就绪，请稍后重试。"; }
                        }
                        if(archivePath is {} file)
                        {
                            ImGui.SameLine();
                            if(ImGui.Button("定位压缩包"))
                            {
                                try
                                {
                                    if(!File.Exists(file)) throw new FileNotFoundException();
                                    using var explorer=Process.Start(new ProcessStartInfo("explorer.exe",
                                        "/select,\""+file+"\""){UseShellExecute=true});
                                }
                                catch(Exception) { archiveMessage="未能定位文件，请检查 Dredgen 的 Exports 目录。"; }
                            }
                        }
                    }
                }
                else ImGui.TextWrapped("没有可导出的记录。启用故障回放记录，等对局结束后再刷新。");
            }
        }
        finally { ImGui.EndDisabled(); }
        if(battleScan!=null) ImGui.TextWrapped("正在整理本机对局…");
        else if(battleWrite!=null) ImGui.TextWrapped("正在生成匿名压缩包…");
        else if(archiveMessage.Length>0) ImGui.TextWrapped(archiveMessage);
        ImGui.TextWrapped("仅生成本地文件。保留战场、职业、技能及相对时间，省略角色名、玩家编号、服务器、坐标和实际时间。不会自动发送。");
    }
}
