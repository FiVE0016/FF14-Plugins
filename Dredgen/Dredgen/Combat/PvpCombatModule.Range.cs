using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skill = Lumina.Excel.Sheets.Action;
using Reach = LocalToolkit.PvpAttackRange.Result;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long nextRangePassLog, nextRangeBlockLog, nextRangeStatusLog, nextRadarRangeLog;
    private readonly record struct DirectedCheck(uint Code, Reach Result, PvpAttackRange Distance);

    // This is a cheap candidate distance ONLY. Keep true 3D Edge for aid,
    // hit radii, position changes, ground placement and non-automatic paths.
    private float DirectedEdge(IBattleChara player, IBattleChara enemy) =>
        PvpAttackRange.SearchEdge(enemy.Position - player.Position,
            player.HitboxRadius + enemy.HitboxRadius, AutomaticOffense);

    private static bool DirectHostile(Skill action) =>
        action.CanTargetHostile && !action.TargetArea && action.Range > 0 &&
        !action.AffectsPosition && !PvpDisplacementCatalog.Get(action.RowId).IsMovement;

    // One verdict for a real action on a loaded character. No cooldown query
    // here: the radar describes reach, not the current global cooldown.
    private static DirectedCheck CheckDirected(IPlayerCharacter player, IBattleChara enemy, Skill action,
        bool targetChecked = false, bool checkAmbiguousCover = false)
    {
        var origin = player.Position;
        var to = enemy.Position;
        var delta = to - origin;
        var distance = PvpAttackRange.Measure(delta, player.HitboxRadius + enemy.HitboxRadius);
        var target = (GameObject*)enemy.Address;
        if (!distance.Valid || player.Address == 0 || target == null || !enemy.IsTargetable ||
            enemy.IsDead || enemy.CurrentHp == 0 || action.RowId is 0 or >= PvpTargetPolicy.SingleTarget ||
            !action.IsPvP || !action.CanTargetHostile || action.TargetArea || action.Range <= 0 ||
            !targetChecked && !ActionManager.CanUseActionOnTarget(action.RowId, target))
            return new(563, Reach.Invalid, distance);

        var code = ActionManager.GetActionInRangeOrLoS(action.RowId, (GameObject*)player.Address, target);
        bool? clear = null;
        var turn = false;
        if (code == 565)
        {
            var dot = distance.Horizontal > 0 ?
                (MathF.Sin(player.Rotation) * delta.X + MathF.Cos(player.Rotation) * delta.Z) / distance.Horizontal : 1;
            turn = PvpAbilityPolicy.MayFace(code, action.NeedToFaceTarget, distance.FlatEdge, action.Range, dot);
            if (checkAmbiguousCover && BGCollisionModule.MemberFunctionPointers.RaycastMaterialFilter != null)
                clear = !BothHeightsBlocked(origin, to);
        }
        return new(code, distance.Resolve(action.Range, code, clear, turn), distance);
    }

    private void TraceRange(long now, Skill action, DirectedCheck check, string step, uint status = 0)
    {
        if (!Preferences.Current.PvpOffenseDiagnostics || !AutomaticOffense) return;
        var d = check.Distance;
        // Keep confirmation, refusal and skill-readiness samples independent.
        if (step == "雷达基础攻击")
        {
            if (now < nextRadarRangeLog ||
                check.Result is not (Reach.Cover or Reach.Elevation or Reach.OutOfRange)) return;
            nextRadarRangeLog = now + 5000;
        }
        else if (status != 0)
        {
            if (now < nextRangeStatusLog) return;
            nextRangeStatusLog = now + 3000;
        }
        else if (check.Result == Reach.Reachable)
        {
            if (Math.Abs(d.Height) < 3 || now < nextRangePassLog) return;
            nextRangePassLog = now + 4000;
        }
        else
        {
            if (now < nextRangeBlockLog) return;
            nextRangeBlockLog = now + 1800;
        }
        var why = status != 0 ? "射程通过，技能状态未通过" : check.Result switch
        {
            Reach.Reachable => "原生射程与视线通过",
            Reach.OutOfRange => "普通超距",
            Reach.Elevation => "平面在射程内，疑似高差超距",
            Reach.Cover => "视线被挡",
            Reach.Invalid => "目标或技能不可用",
            Reach.Turn => "方向或范围待复查",
            _ => "射程或视线未知"
        };
        log.Information("[进攻判断] [射程核查] {Step} 技能 {Action}，{Reason}，水平 {Flat:F2} 米，高差 {Height:F2} 米，平面边距 {Edge:F2} 米，三维边距 {Space:F2} 米，技能射程 {Range} 米，搜索偏移 {Offset} 米，本地检查码 {Code}，技能状态码 {Status}。本次为候选检查，提交与回执另计。",
            step, action.RowId, why, d.Horizontal, d.Height, d.FlatEdge, d.SpaceEdge,
            action.Range, ActiveOffset, check.Code, status);
    }
}
