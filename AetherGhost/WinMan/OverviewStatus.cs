using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace LocalToolkit.WinMan;

// Only Tick, on the framework thread, touches game objects.
internal sealed class OverviewStatus(IClientState client, IObjectTable objects,
    ICondition condition, IDataManager data)
{
    internal sealed record Snapshot(bool LoggedIn = false, string Name = "未登录", string Job = "等待角色",
        uint JobId = 0, int Level = 0, string Area = "—", uint Territory = 0,
        bool InCombat = false, bool IsPvp = false)
    {
        internal uint JobIcon => JobId == 0 ? 0 : 62000 + JobId;
        internal string FooterText(bool showName) =>
            !LoggedIn ? Name : showName ? $"守护者   {Name}    ·    {Area}" : Area;
        internal string ProfileTooltip(bool showName) =>
            (showName ? Name + "   " : "") + $"{Job} Lv. {Level}\n{Area}";
    }

    private volatile Snapshot current = new();
    private ulong playerId;
    private long nextSample;

    internal Snapshot Current => current;

    internal void Tick()
    {
        var now = Environment.TickCount64;
        if (now < nextSample) return;
        nextSample = now + 250;
        var state = current;
        try
        {
            if (!client.IsLoggedIn || condition[ConditionFlag.LoggingOut])
            {
                playerId = 0;
                current = WithoutPlayer(state, "未登录");
                return;
            }
            if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
                objects.LocalPlayer is not { Address: not 0 } player || player.ClassJob.RowId == 0)
            {
                current = WithoutPlayer(state, "读取中");
                return;
            }

            var id = player.GameObjectId;
            var name = state.LoggedIn && playerId == id ? state.Name : player.Name.TextValue;
            if (string.IsNullOrWhiteSpace(name))
            {
                current = WithoutPlayer(state, "读取中");
                return;
            }
            var job = player.ClassJob.RowId;
            var zone = client.TerritoryType;
            var level = player.Level;
            var inCombat = condition[ConditionFlag.InCombat];
            var isPvp = client.IsPvP;
            if (!state.LoggedIn || state.Name != name || state.JobId != job || state.Level != level ||
                state.Territory != zone || state.InCombat != inCombat || state.IsPvp != isPvp)
            {
                state = state with
                {
                    LoggedIn = true, Name = name, JobId = job, Level = level, Territory = zone,
                    Job = state.JobId == job ? state.Job : player.ClassJob.Value.Name.ExtractText(useSoftHyphen: false),
                    Area = state.Territory == zone ? state.Area : ReadArea(zone),
                    InCombat = inCombat, IsPvp = isPvp,
                };
            }
            playerId = id;
            current = state;
        }
        catch (Exception)
        {
            // Object table and sheets can briefly be unavailable during a transfer.
            current = WithoutPlayer(state, "读取中");
        }
    }

    private static Snapshot WithoutPlayer(Snapshot state, string name) =>
        !state.LoggedIn && state.Name == name ? state : state with
        {
            LoggedIn = false, Name = name, Job = "等待角色", JobId = 0, Level = 0,
            Area = "—", Territory = 0, InCombat = false, IsPvp = false,
        };

    private string ReadArea(uint zone)
    {
        if (zone == 0) return "—";
        var name = data.GetExcelSheet<TerritoryType>().GetRowOrDefault(zone)?.PlaceName.Value.Name
            .ExtractText(useSoftHyphen: false);
        return string.IsNullOrWhiteSpace(name) ? $"区域 {zone}" : name;
    }
}
