using System.Globalization;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace LocalToolkit.WinMan;

// Only Tick, on the framework thread, touches game objects and loaded plugins.
internal sealed class OverviewStatus(IDalamudPluginInterface pi, IClientState client, IObjectTable objects,
    ICondition condition, IDataManager data)
{
    internal sealed record Snapshot(bool LoggedIn = false, string Name = "未登录", string Job = "等待角色",
        uint JobId = 0, int Level = 0, string Area = "—", uint Territory = 0,
        bool InCombat = false, bool IsPvp = false, bool PluginsKnown = false,
        bool BossMod = false, bool Reborn = false, bool WrathCombo = false, bool MappingTheRealm = false)
    {
        internal uint JobIcon => JobId == 0 ? 0 : 62000 + JobId;
        internal string FooterText(bool showName) =>
            !LoggedIn ? Name : showName ? $"守护者   {Name}    ·    {Area}" : Area;
        internal string ProfileTooltip(bool showName) =>
            (showName ? Name + "   " : "") + $"{Job} Lv. {Level}\n{Area}";
    }

    internal readonly record struct Entry(string Time, string Category, string Message);
    private readonly object eventLock = new();
    private volatile Entry[] events = [];
    private volatile Snapshot current = new();
    private Snapshot? lastPlayer;
    private ulong playerId;
    private long nextSample, nextPlugins;

    internal Snapshot Current => current;
    internal IReadOnlyList<Entry> Events => events;

    // UI actions and game-state changes can arrive on different threads. Readers
    // keep their own immutable view, and no event is saved in the configuration.
    internal void Record(string category, string message)
    {
        lock (eventLock)
        {
            var old = events;
            var recent = new Entry[Math.Min(old.Length + 1, 20)];
            recent[0] = new(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), category, message);
            Array.Copy(old, 0, recent, 1, recent.Length - 1);
            events = recent;
        }
    }

    internal void Tick()
    {
        var now = Environment.TickCount64;
        if (now < nextSample) return;
        nextSample = now + 250;
        var state = current;
        if (now >= nextPlugins)
        {
            nextPlugins = now + 1_000;
            state = ReadPlugins(state);
        }
        try
        {
            if (!client.IsLoggedIn || condition[ConditionFlag.LoggingOut])
            {
                if (lastPlayer != null)
                {
                    lastPlayer = null;
                    playerId = 0;
                    lock (eventLock) events = [];
                }
                current = WithoutPlayer(state, "未登录");
                return;
            }
            if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
                objects.LocalPlayer is not { Address: not 0 } player || player.ClassJob.RowId == 0)
            {
                current = WithoutPlayer(state, "读取中");
                return;
            }

            var previous = lastPlayer;
            var id = player.GameObjectId;
            var name = previous != null && playerId == id ? previous.Name : player.Name.TextValue;
            if (string.IsNullOrWhiteSpace(name))
            {
                current = WithoutPlayer(state, "读取中");
                return;
            }
            if (previous != null && name != previous.Name)
            {
                previous = null;
                lock (eventLock) events = [];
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
            // A missing player during a zone transition isn't evidence of leaving combat.
            if (previous != null)
            {
                if (previous.JobId != job) Record("职业", $"切换为{state.Job}");
                if (previous.Territory != zone && zone != 0) Record("区域", $"进入{state.Area}");
                if (previous.InCombat != inCombat) Record("战斗", inCombat ? "进入战斗" : "脱离战斗");
            }
            playerId = id;
            lastPlayer = current = state;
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

    private Snapshot ReadPlugins(Snapshot state)
    {
        bool original = false, reborn = false, wrath = false, realm = false;
        try
        {
            foreach (var plugin in pi.InstalledPlugins)
            {
                if (!plugin.IsLoaded) continue;
                switch (plugin.InternalName)
                {
                    case BossProvider.Original: original = true; break;
                    case BossProvider.Reborn: reborn = true; break;
                    case "WrathCombo": wrath = true; break;
                    case "MappingTheRealm": realm = true; break;
                }
            }
        }
        catch (Exception)
        {
            // An unavailable plugin list is distinct from observing a plugin unload.
            return state with { PluginsKnown = false, BossMod = false, Reborn = false, WrathCombo = false, MappingTheRealm = false };
        }
        if (state.PluginsKnown)
        {
            if (original == state.BossMod && reborn == state.Reborn && wrath == state.WrathCombo && realm == state.MappingTheRealm)
                return state;
            if (original != state.BossMod) Changed("BossMod", original);
            if (reborn != state.Reborn) Changed("BossMod Reborn", reborn);
            if (wrath != state.WrathCombo) Changed("WrathCombo", wrath);
            if (realm != state.MappingTheRealm) Changed("MappingTheRealm", realm);
        }
        return state with { PluginsKnown = true, BossMod = original, Reborn = reborn, WrathCombo = wrath, MappingTheRealm = realm };

        void Changed(string title, bool loaded) => Record("联动", title + (loaded ? " 已加载" : " 已卸载"));
    }
}
