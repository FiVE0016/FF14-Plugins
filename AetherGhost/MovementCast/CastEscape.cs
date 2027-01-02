using System.Numerics;
using System.Reflection;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using GameAction = Lumina.Excel.Sheets.Action;

namespace LocalToolkit.MovementCast;

internal sealed unsafe class CastEscape(IDataManager data, IPluginLog log)
{
    private const float SlideSeconds = .5f;
    private CastJournal? journal;
    private long sampled = -1;
    private float leeway;
    private string navigation = "等待移动数据";
    private string state = "等待 PvE 战斗";
    private int count;
    private uint self, territory, job;
    private bool moving;
    private int movementLock = -1;
    private long effectKey, receipt;
    private Attempt current;
    private uint closedId;
    private ushort closedSequence;
    internal string Status => $"{state}。本次加载已请求中断 {count} 次。";

    private struct Attempt
    {
        internal uint Id;
        internal ushort Sequence;
        internal int Client, Native;
        internal string Source, Timer;
        internal long Start;
        internal bool Requested, SawLive;
        internal int Remaining;
    }

    internal void Open(string path) => journal = new(path, log);
    internal void Dispose()
    {
        Reset("插件卸载或接口关闭");
        journal?.Close();
        journal = null;
    }

    internal static bool NeedsCancel(float remaining, float seconds) =>
        float.IsFinite(remaining) && float.IsFinite(seconds) && seconds >= 0 &&
        remaining - SlideSeconds > seconds;

    // A successful submission and measured native cast time are independent
    // of the client cast bar. Never extrapolate from a base sheet duration.
    internal static int Estimate(int client, int native, long elapsed, bool sameSequence, bool received) =>
        sameSequence && !received && client >= 0 && native is > 0 and <= 60000 &&
        elapsed >= 0 && elapsed < native ? native - (int)elapsed : 0;

    internal static bool Decide(int remaining, bool danger, float slack, bool requested,
        bool received, string navigation, out string reason)
    {
        if (received) reason = "收到同序号技能效果";
        else if (requested) reason = "本次已请求中断";
        else if (remaining <= 0) reason = "无有效剩余读条";
        else if (!danger) reason = navigation;
        else if (!float.IsFinite(slack) || slack < 0) reason = "无有效避险时限";
        else if (remaining / 1000f <= slack) reason = "起步前能读完";
        else if (!NeedsCancel(remaining / 1000f, slack)) reason = "可滑步避让";
        else
        {
            reason = "滑步也来不及";
            return true;
        }
        return false;
    }

    internal void Reset(string reason = "离开战斗或角色状态变化")
    {
        Finish(Environment.TickCount64, reason);
        Volatile.Write(ref self, 0);
        journal?.Flush();
        closedId = 0;
        state = "等待 PvE 战斗";
        sampled = -1;
        moving = false;
        movementLock = -1;
    }

    internal bool HasDanger(long now) => sampled >= 0 && now - sampled is >= 0 and <= 200;
    internal bool Blocks(long now, int ms, uint id) => HasDanger(now) && ms > 0 &&
        NeedsCancel(ms / 1000f, Math.Max(0, leeway - (now - sampled) / 1000f)) && OrdinaryCast(id);

    internal bool OrdinaryCast(uint id) => id is > 0 and < 1_000_000 &&
        data.GetExcelSheet<GameAction>().GetRowOrDefault(id) is { } action && CombatAction(action);

    // Job replacements (Iaijutsu, Ruby Rite, successive paints) may not be directly bindable.
    internal static bool CombatAction(GameAction action) =>
        !action.IsPvP && action.ActionCategory.RowId is 2 or 3 && action.Cast100ms > 0 &&
        (action.IsPlayerAction || action.ClassJobCategory.RowId > 1 && action.ClassJobLevel > 0);

    private static long Key(uint action, uint seq) => ((long)action << 16) | (ushort)seq;

    // Called by the existing action-effect receiver. Do not call into the
    // client, log, or retain pointers from this callback.
    internal void Effect(uint caster, uint action, uint seq)
    {
        if (caster == 0 || caster != Volatile.Read(ref self) || action == 0 || seq > ushort.MaxValue) return;
        var key = Key(action, seq);
        if (Volatile.Read(ref effectKey) == key) Interlocked.Exchange(ref receipt, key);
    }

    private bool Received => current.Id != 0 && Volatile.Read(ref receipt) == Key(current.Id, current.Sequence);

    private int Slack(long now) => HasDanger(now) ? Math.Max(0, (int)(leeway * 1000) - (int)(now - sampled)) : -1;
    private void Record(long now, string decision, string reason) =>
        journal?.Write(now, territory, job, current.Id, current.Sequence, current.Source, decision, reason,
            current.Timer, current.Client, current.Native, current.Remaining, Slack(now), movementLock, moving);

    internal void Deferred(long now, uint id, int duration, string source, string reason)
    {
        journal?.Write(now, territory, job, id, 0, source, "推迟", reason.Replace('，', ' '),
            "提交前", -1, duration, duration, Slack(now), movementLock, moving);
    }

    private void Finish(long now, string reason)
    {
        if (current.Id == 0) return;
        Interlocked.Exchange(ref effectKey, 0);
        Record(now, "结束", Received ? "收到同序号技能效果" : reason);
        closedId = current.Id;
        closedSequence = current.Sequence;
        current = default;
        journal?.Flush();
    }

    internal void Submitted(uint id, ushort sequence, long now, string source, int client, int native)
    {
        Finish(now, "新请求取代旧请求，未确认效果");
        closedId = 0;
        if (native == 0)
        {
            journal?.Write(now, territory, job, id, sequence, source, "放行", "原生判定瞬发", "原生",
                client, native, 0, Slack(now), movementLock, moving);
            return;
        }
        current = new() { Id = id, Sequence = sequence, Start = now, Client = client, Native = native,
            Remaining = native, Timer = "原生预估", Source = source };
        Interlocked.Exchange(ref receipt, 0);
        Interlocked.Exchange(ref effectKey, Key(id, sequence));
        Record(now, "起手", native < 0 ? "原生计时不可用，等待真实读条" :
            client == 0 ? "本地零秒，使用原生时长" : "技能请求序号已更新");
    }

    internal bool Update(ActionManager* manager, Assembly? reborn, IPlayerCharacter player, uint zone, long now, bool inMotion)
    {
        territory = zone;
        job = player.ClassJob.RowId;
        Volatile.Write(ref self, player.EntityId);
        moving = inMotion;
        navigation = "未连接 BossMod Reborn";
        var danger = reborn != null && EvadeNavigation.ReadCastDanger(reborn, player.GameObjectId,
            player.Position, out leeway, out navigation);
        sampled = danger ? now : -1;
        movementLock = reborn == null ? -1 : EvadeNavigation.CastLocksMovement(reborn) ? 1 : 0;
        state = danger ? "正在避让脚下机制" : navigation;
        if (manager == null) { Finish(now, "动作管理器不可用"); return false; }
        var seq = manager->LastUsedActionSequence;
        if (current.Id != 0 && (Received || seq != current.Sequence))
            Finish(now, "动作序号变化，未确认效果");

        var id = manager->CastActionId;
        var remaining = manager->CastTimeTotal - manager->CastTimeElapsed;
        var live = id != 0 && manager->CastTimeElapsed >= 0 && remaining is > 0 and <= 60;
        if (live && manager->CastActionType != ActionType.Action)
        {
            Finish(now, "其他类型动作占用");
            return false;
        }
        if (!live && player.IsCasting && player.CastActionId != 0)
        {
            if ((uint)player.CastActionType != (uint)ActionType.Action)
            {
                Finish(now, "角色正在使用其他类型动作");
                return false;
            }
            id = player.CastActionId;
            remaining = player.TotalCastTime - player.CurrentCastTime;
            live = player.CurrentCastTime >= 0 && remaining is > 0 and <= 60;
        }
        if (live && current.Id != id)
        {
            Finish(now, "当前吟唱已更换");
            if (closedId == id && closedSequence == seq || !OrdinaryCast(id)) return false;
            Submitted(id, seq, now, "现场", -1, -1);
        }
        if (current.Id == 0) return false;
        ref var cast = ref current;
        if (live)
        {
            cast.SawLive = true;
            cast.Timer = "现场";
            cast.Remaining = (int)MathF.Ceiling(remaining * 1000);
        }
        else
        {
            if (cast.SawLive) { Finish(now, "现场读条消失，未确认效果"); return false; }
            if (cast.Client == cast.Native && cast.Client > 0)
            {
                if (now - cast.Start < 200) Record(now, "保留", "等待本地起读");
                else Finish(now, "没有观察到本地起读");
                return false;
            }
            cast.Remaining = Estimate(cast.Client, cast.Native, now - cast.Start, seq == cast.Sequence, Received);
            if (cast.Remaining == 0)
            {
                Finish(now, cast.Native <= 0 ? "无可靠计时及现场读条" : "预计时限结束，未确认效果");
                return false;
            }
        }
        if (!Decide(cast.Remaining, danger, leeway, cast.Requested, Received, navigation, out var reason))
        {
            Record(now, cast.Requested ? "等待结果" : "保留", reason);
            if (danger) state = reason;
            return false;
        }
        // BMR can lose its movement-lock bit when the client reports a zero
        // cast. Never require that bit in addition to a confirmed cast.
        if (UIState.Addresses.Instance.Value == 0 || Hotbar.Addresses.CancelCast.Value == 0 || UIState.Instance() == null)
        {
            state = "当前版本的中断吟唱接口未就绪";
            Record(now, "保留", state);
            return false;
        }
        if (Received || manager->LastUsedActionSequence != cast.Sequence)
        {
            Finish(now, "中断前动作已变化");
            return false;
        }
        cast.Requested = true;
        Record(now, "请求中断", reason);
        UIState.Instance()->Hotbar.CancelCast();
        count++;
        state = "已请求中断吟唱，优先避险";
        log.Information($"[机制避险优先于吟唱] 技能 {cast.Id} 请求序号 {cast.Sequence}，{cast.Timer}剩余 {cast.Remaining} 毫秒，最迟 {Slack(now)} 毫秒后起步，已请求中断。");
        return true;
    }
}
