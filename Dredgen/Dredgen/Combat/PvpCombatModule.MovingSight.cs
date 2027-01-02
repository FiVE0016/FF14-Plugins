using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpMovingSight sight = new();
    private long nextSightLog, nextDeferredSightLog;
    private readonly record struct SightRequest(long At, uint Id, uint Seq, float Distance,
        PvpMovingSight.Forecast Prediction);
    private readonly SightRequest[] sightRequests = new SightRequest[16];
    private bool UseMovingSight => Preferences.Current.PvpOffenseRecheck &&
        Preferences.Current.PvpMovingSight && AutomaticOffense;

    private long nextRepeatedSightLog;
    private bool StableEnemySight(IPlayerCharacter player, IBattleChara enemy, Skill row, long now)
    {
        var code = CheckDirected(player, enemy, row).Code;
        var clear = (code is 0 or 565) && GroundLineClear(player.Position, enemy.Position) &&
            !CheckMovingSight(player, enemy, row, now, false).Risk;
        var pass = stats.TargetRetry.StableSight(now, enemy.GameObjectId, clear);
        if (Preferences.Current.PvpOffenseDiagnostics && now >= nextRepeatedSightLog)
        {
            nextRepeatedSightLog = now + 900;
            log.Information("[进攻判断] 同一目标连续 562，技能 {Action}，原生码 {Code}，{Result}。仅自动进攻，保留其他目标。",
                row.RowId, code, pass ? "已连续两次可见" : clear ? "等待第二次可见采样" : "当前仍有遮挡或距离风险");
        }
        return pass;
    }

    private static bool BothHeightsBlocked(Vector3 from, Vector3 to) =>
        !GroundLineClear(from, to) && !GroundLineClear(from - Vector3.UnitY, to - Vector3.UnitY);

    private PvpMovingSight.Forecast CheckMovingSight(IPlayerCharacter player, IBattleChara enemy,
        Skill row, long now, bool final)
    {
        if (!UseMovingSight || enemy is not IPlayerCharacter || row.AffectsPosition || row.TargetArea ||
            !row.CanTargetHostile || row.Range < 10 || PvpDisplacementCatalog.Get(row.RowId).IsMovement ||
            Vector3.DistanceSquared(player.Position, enemy.Position) <= 25 ||
            BGCollisionModule.MemberFunctionPointers.RaycastMaterialFilter == null) return default;
        return sight.Check(now, player.GameObjectId, enemy.GameObjectId, player.Position, enemy.Position,
            final, BothHeightsBlocked);
    }

    private void TraceMovingSight(long now, uint action, PvpMovingSight.Forecast forecast, bool deferred)
    {
        ref var next = ref (deferred ? ref nextDeferredSightLog : ref nextSightLog);
        if (!Preferences.Current.PvpOffenseDiagnostics || now < next) return;
        next = now + 1500;
        log.Information("[进攻判断] 移动视线，技能 {Action}，未来 120 毫秒预计自身移动 {Mine:F2} 米，目标 {Theirs:F2} 米，{Risk}，{Decision}。",
            action, forecast.SelfShift, forecast.TargetShift,
            forecast.Result == PvpMovingSight.Verdict.Closing ? "两处预测位置均被遮挡" : "远端预测位置被遮挡",
            deferred ? "本次暂缓，未提交" : "存在遮挡风险，仅为候选判断");
    }

    private void RecordSightRequest(long at, uint id, uint seq, PvpTargetRetry.Aim aim)
    {
        if (aim.Target == 0 || !UseMovingSight || !Preferences.Current.PvpOffenseDiagnostics) return;
        sightRequests[seq % 16] = new(at, id, seq, aim.Edge, aim.Sight);
    }

    private void ResolveSight(PvpMatchStats.Reply reply)
    {
        if (reply.Sequence == 0 || reply.Error != 562 || !Preferences.Current.PvpOffenseDiagnostics) return;
        var shot = sightRequests[reply.Sequence % 16];
        if (shot.Seq != reply.Sequence || shot.Id != reply.Action || reply.At - shot.At is < 0 or > 6000) return;
        var verdict = shot.Prediction.Result switch
        {
            PvpMovingSight.Verdict.Clear => "预测可见",
            PvpMovingSight.Verdict.Still => "双方稳定",
            PvpMovingSight.Verdict.Edge => "远端受挡",
            PvpMovingSight.Verdict.Closing => "两处受挡后放行",
            _ => "无有效预测"
        };
        log.Information("[进攻判断] 移动视线，自动技能 {Action} 序号 {Seq}，游戏拒绝 562，耗时 {Ms} 毫秒，出手边缘距离 {Distance:F1} 米，{Verdict}，预计自身移动 {Mine:F2} 米，目标 {Theirs:F2} 米。",
            shot.Id, shot.Seq, reply.At - shot.At, shot.Distance, verdict, shot.Prediction.SelfShift, shot.Prediction.TargetShift);
    }
}
