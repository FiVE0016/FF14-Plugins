using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using Lumina.Excel.Sheets;

namespace LocalToolkit;

// Passive subscriber on the existing action-effect receiver. No action hooks, chat listeners,
// timers or delayed sends of its own. No player name or message is stored in the receipts/log.
internal sealed class RaiseAnnouncements(ToolboxPreferences prefs, IClientState client, ICondition flags,
    IObjectTable objects, IPartyList party, IDataManager data, IPluginLog log)
{
    private sealed record Scope(uint Player, uint Job, uint Zone, ulong Party, bool Alliance, bool InDuty);
    private sealed record Receipt(Scope Context, uint Target, uint Sequence, long At);
    private Scope? watching;
    private Receipt? pending;
    private readonly RaiseChatHistory history = new();
    private long retryAt;

    internal string Status { get; private set; } = "等待本人复活队友。";

    internal void Observe(uint caster, uint spell, uint target, uint sequence, bool invited)
    {
        var scope = Volatile.Read(ref watching);
        if (scope == null || !RaiseChat.ForPlayer(scope.Player, scope.Job, caster, spell, target, invited)) return;
        Interlocked.CompareExchange(ref pending, new(scope, target, sequence, Environment.TickCount64), null);
    }

    internal void Stop()
    {
        Volatile.Write(ref watching, null);
        Interlocked.Exchange(ref pending, null);
    }

    internal void Tick()
    {
        var config = prefs.Current;
        if (!config.RaiseChatEnabled && watching == null) return;
        try
        {
            if (!config.RaiseChatEnabled || Environment.TickCount64 < retryAt || !client.IsLoggedIn || client.IsPvP ||
                flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51] || flags[ConditionFlag.LoggingOut] ||
                client.TerritoryType == 0 || objects.LocalPlayer is not { EntityId: not 0 } player ||
                !RaisePolicy.PartyJob(player.ClassJob.RowId))
            {
                if (watching != null) Stop();
                return;
            }

            var context = watching;
            var job = player.ClassJob.RowId;
            var group = unchecked((ulong)party.PartyId);
            var alliance = party.IsAlliance;
            var duty = RaisePolicy.InDuty(flags);
            if (context == null || player.EntityId != context.Player || job != context.Job ||
                client.TerritoryType != context.Zone || context.Party != group ||
                context.Alliance != alliance || context.InDuty != duty)
            {
                Stop();
                Volatile.Write(ref watching, new(player.EntityId, job, client.TerritoryType, group, alliance, duty));
                Status = "等待本人复活队友。";
                return;
            }
            if (Interlocked.Exchange(ref pending, null) is not { } receipt ||
                !ReferenceEquals(receipt.Context, context)) return;
            if (!history.Accept(Environment.TickCount64, receipt.At, receipt.Sequence, receipt.Target))
            {
                Note("跳过重复或过期的邀请回执。");
                return;
            }

            var target = MemberName(receipt.Target, alliance, out var own);
            if (string.IsNullOrWhiteSpace(target)) { Note("目标不在当前队伍，未发言。"); return; }
            var raid = duty && data.GetExcelSheet<TerritoryType>().GetRowOrDefault(client.TerritoryType) is { } zone &&
                zone.ContentFinderCondition.IsValid && PartySupport.IsAllianceRaid(zone.ContentFinderCondition.Value);
            var channel = RaiseChat.Channel(config, duty, raid, alliance, own, !own);
            if (channel == RaiseChannel.Off) { Note("当前场景不发言或频道不可用。"); return; }
            var message = RaiseChat.Format(RaiseChat.Template(config, job), job, target, player.Name.TextValue);
            var command = RaiseChat.Command(channel, message);
            if (command == null || !Submit(command)) { Note("发言内容或聊天接口不可用，已跳过。"); return; }
            Note($"已向游戏提交{RaiseChat.ChannelName(channel)}发言，未核实送达。");
        }
        catch (Exception error)
        {
            Stop();
            retryAt = Environment.TickCount64 + 5000;
            Status = "发言接口异常，已停止本次发送。";
            if (config.RaiseDiagnostics) log.Warning("[复活发言] 已跳过，不重试。{Type}", error.GetType().Name);
        }
    }

    private string? MemberName(uint target, bool alliance, out bool own)
    {
        own = true;
        for (var i = 0; i < Math.Min(8, party.Length); i++)
            if (party[i] is { } row && row.EntityId == target) return row.Name.TextValue;
        own = false;
        if (!alliance) return null;
        for (var i = 0; i < 20; i++)
        {
            var address = party.GetAllianceMemberAddress(i);
            if (address != 0 && party.CreateAllianceMemberReference(address) is { } row &&
                row.EntityId == target) return row.Name.TextValue;
        }
        return null;
    }

    private void Note(string status)
    {
        Status = status;
        if (prefs.Current.RaiseDiagnostics) log.Information("[复活发言] {Status}", status);
    }

    private static unsafe bool Submit(string line)
    {
        var ui = UIModule.Instance();
        if (ui == null) return false;
        var text = Utf8String.FromString(line);
        if (text == null) return false;
        try
        {
            text->SanitizeString((AllowedEntities)639 | AllowedEntities.CJK);
            if (!string.Equals(text->ToString(), line, StringComparison.Ordinal)) return false;
            ui->ProcessChatBoxEntry(text, 0, false);
            return true;
        }
        finally { text->Dtor(true); }
    }
}
