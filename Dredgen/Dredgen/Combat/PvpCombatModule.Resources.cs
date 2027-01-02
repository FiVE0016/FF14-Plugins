using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skill = Lumina.Excel.Sheets.Action;
using Blm = LocalToolkit.PvpBlackMagePolicy;
using Mch = LocalToolkit.PvpMachinistPolicy;
using Resources = LocalToolkit.PvpResourcePolicy;
using System.Numerics;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long nextResourceLog;

    private static bool ActiveResource(uint zone, IBattleNpc npc) =>
        npc is { Address: not 0, IsDead: false, IsTargetable: true, CurrentHp: > 0, GameObjectId: not (0 or 0xE0000000) } &&
        PvpResourcePolicy.Objective(zone, npc.BaseId, npc.NameId, npc.OwnerId, npc.MaxHp);

    private static bool ResourceTarget(uint zone, IBattleNpc npc, ulong visible, IPlayerCharacter player) =>
        ActiveResource(zone, npc) && PvpResourcePolicy.AcceptsSelection(visible, player.GameObjectId, npc.GameObjectId);

    private bool ResourceSkill(ActionManager* manager, uint job, out Skill skill)
    {
        var step = PvpFullRotation.Step(job, manager->Combo.Action, manager->Combo.Timer);
        var button = step == 0 ? PvpTargetPolicy.BasicAttack(job) : step;
        var id = job == Blm.Job ? BlackMageButton(manager, SummonerStationary() ? Blm.Fire : Blm.Blizzard)
            : AdjustJobAction(manager, job, button);
        skill = default;
        if (!PvpResourcePolicy.Routine(job, id) || data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not
            { IsRoleAction: false, ActionCategory.RowId: 2 or 3, CooldownGroup: 58, AdditionalCooldownGroup: 0 } row ||
            !IsHostile(row, job, true)) return false;
        skill = row;
        return true;
    }

    // An objective never becomes a player contact or a new visible target.
    // JobActions resolves live replacements. Restrict them again after resolution.
    internal static bool ResourceOutput(Skill row, uint job)
    {
        var id = row.RowId;
        if (!row.IsPvP || row.IsRoleAction || job == 0 || row.ClassJob.RowId != job ||
            row.ActionCategory.RowId is not (2 or 3 or 4) || row.AffectsPosition ||
            !Resources.Allowed(job, id, true, true)) return false;
        if (row.TargetArea) return id is 29094 or Mch.Turret;
        if (row.CanTargetHostile)
            return IsHostile(row, job, true) && (Resources.Routine(job, id) || Resources.Damaging(id));
        return row.CanTargetSelf && (Resources.SetupRange(id) > 0 || row.EffectRange > 0 && Resources.Damaging(id));
    }

    private bool TryNeutralResource(ActionManager* manager, Field field, ReadOnlySpan<uint> self)
    {
        var zone = client.TerritoryType;
        if (!Resources.Zone(zone) || !Preferences.Current.PvpNeutralResources || !InPvpFight ||
            completed || waitingForTurn || hasSoftTarget() || !Driving ||
            ActionManager.MemberFunctionPointers.CanUseActionOnTarget == null) return false;
        var player = field.Player;
        var basic = PvpTargetPolicy.BasicAttack(field.Job);
        var limit = RotationRange(25);
        IBattleNpc? chosen = null;
        var best = float.PositiveInfinity;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IBattleNpc npc || !ResourceTarget(zone, npc, field.Visible, player)) continue;
            var distance = DirectedEdge(player, npc);
            if (!(distance <= limit && distance < best) || !CanDamageResource(basic, player, npc) ||
                !InPvpSight(npc)) continue;
            chosen = npc;
            best = distance;
        }
        if (chosen == null) return false;
        var clear = AreaClear(player, forMount: false);
        var f = new Field(player, field.Visible, field.Now, field.Combat, field.Job, field.ZoneUse, 0, field.Gcd,
            field.Hp, null, Edge(player, chosen), 1, 0, false, chosen.CurrentHp, null, default, null, null, field.Focused);

        if (clear && TryResourceOutput(manager, f, chosen, zone, self)) return true;
        // If a player entered the radius while planning, fall back to a
        // freshly resolved basic combo. Never queue a second hit.
        if (!ResourceSkill(manager, field.Job, out var attack) || !(best <= RotationRange(attack.Range))) return false;
        if (f.Gcd > 0)
        {
            diagnostics.Wait(RotationCheck.Gcd);
            state = clear ? "中立资源在射程内，等待公共冷却。" : "附近有敌人，等待对资源使用基础连击。";
            return true;
        }
        return TryResourceAction(manager, f, chosen, zone, attack, self, false);
    }

    private bool TryResourceOutput(ActionManager* manager, Field f, IBattleNpc npc, uint zone, ReadOnlySpan<uint> self)
    {
        Span<uint> buttons = stackalloc uint[18];
        var job = f.Job;
        var count = NinjaEnabled(job) ? NinjaActions(manager, f, self, buttons, resource: true) :
            job == Blm.Job ? BlackMageActions(manager, f.Player, self, buttons, f.Gcd, f.Distance <= 6, false, false) :
            JobActions(manager, f, self, buttons);
        var cfg = Preferences.Current;
        if (job == Mch.Job && cfg.PvpMachinistAllAttacks && Mch.TurretWindow(f.Gcd))
            buttons[count++] = Mch.Turret;
        var sheet = data.GetExcelSheet<Skill>();
        // Resolve a combo separately below so it remains available if a
        // stronger candidate fails the native target or timing check.
        var boosted = job == Mch.Job && f.Gcd == 0 ? Mch.BoostedTool(self, buttons[..count]) : 0;
        for (var pass = 0; pass < 4; ++pass)
        {
            foreach (var id in buttons[..count])
            {
                if (sheet.GetRowOrDefault(id) is not { } row || !ResourceOutput(row, job)) continue;
                var gcd = row.CooldownGroup == 58 || row.AdditionalCooldownGroup == 58;
                var regular = Resources.Routine(job, id);
                var urgent = id == boosted || PvpFullRotation.Urgent(id, row.IsPlayerAction, regular, self);
                var stage = urgent ? 0 : regular ? 3 : gcd ? 1 : 2;
                if (stage != pass || !gcd && !cfg.PvpAutoAbilities ||
                    !gcd && f.Gcd > 0 && !PvpAbilityPolicy.Weave(f.Gcd) && !urgent ||
                    job == PvpSagePolicy.Job && !SageTargetReady(f, npc, id) ||
                    !PvpFullRotation.Utility(id, f.Hp, Health(npc), 1, f.Distance, self, default) ||
                    id is 29091 or 29738 && !PvpJobTiming.Shadowbringer(f.Hp, self) ||
                    id == 39213 && (self.Contains(4102u) || !SummonerStationary() || summonerStand.ElapsedMs < 850))
                    continue;
                if (TryResourceAction(manager, f, npc, zone, row, self, true)) return true;
            }
        }
        return false;
    }

    private bool TryResourceAction(ActionManager* manager, Field f, IBattleNpc npc, uint zone,
        Skill skill, ReadOnlySpan<uint> self, bool full)
    {
        var id = skill.RowId;
        var player = f.Player;
        var target = npc.GameObjectId;
        if (!CanTry(manager, f, skill) || !Resources.Allowed(f.Job, id, full, full)) return false;
        var direct = skill.CanTargetHostile && !skill.TargetArea;
        // Avoid repeating the full area scan for every button on cooldown.
        if (!skill.TargetArea && manager->GetActionStatus(ActionType.Action, id,
                direct ? target : player.GameObjectId) is not (0 or 565)) return false;
        var check = direct ? id : PvpTargetPolicy.BasicAttack(f.Job);
        var turn = false;
        if (direct)
        {
            if (DirectedEdge(player, npc) > RotationRange(skill.Range) ||
                WaitForTarget(player, npc, skill.Range, f.Now) ||
                !ActionManager.CanUseActionOnTarget(id, (GameObject*)npc.Address)) return false;
            var code = ActionManager.GetActionInRangeOrLoS(id, (GameObject*)player.Address, (GameObject*)npc.Address);
            if (code is not (0 or 565) || code == 565 && !skill.NeedToFaceTarget) return false;
            turn = code == 565;
        }
        else
        {
            var setup = Resources.SetupRange(id);
            if (setup > 0)
            {
                if (f.Distance > Math.Min(setup, RotationRange(setup))) return false;
                if (id == Mch.Analysis)
                {
                    var tool = AdjustJobAction(manager, f.Job, Mch.Drill);
                    if (!Mch.AnalysisWindow(f.Gcd, tool, self) ||
                        ActionManager.MemberFunctionPointers.GetCurrentCharges == null ||
                        manager->GetCurrentCharges(Mch.Drill) == 0 ||
                        data.GetExcelSheet<Skill>().GetRowOrDefault(tool) is not { } toolRow ||
                        !Mch.AnalysisTarget(f.Distance, toolRow.Range,
                            manager->GetActionStatus(ActionType.Action, tool, target, false, false))) return false;
                }
            }
            else if (id != Mch.Turret && Vector3.Distance(player.Position, npc.Position) >
                (id == 29094 ? 5 : skill.EffectRange) + npc.HitboxRadius) return false;
        }

        // Do not spend a weave, setup, area hit or ground action on an old
        // empty-area reading. Recheck the object itself as well as the area.
        if (!Preferences.Current.PvpNeutralResources || !CanSendFull(manager, f) || zone != client.TerritoryType ||
            objects.SearchById(target) is not IBattleNpc live || live.GameObjectId != target ||
            !ResourceTarget(zone, live, f.Visible, player) || !CanDamageResource(check, player, live) ||
            !Resources.Allowed(f.Job, id, full, full && AreaClear(player, forMount: false))) return false;
        if (direct)
        {
            if (turn) return TryFace(manager, live, skill, true);
            if (DirectedEdge(player, live) > RotationRange(skill.Range) ||
                ActionManager.GetActionInRangeOrLoS(id, (GameObject*)player.Address, (GameObject*)live.Address) != 0)
                return false;
        }
        else if (!InPvpSight(live)) return false;

        var before = submitted;
        bool handled;
        if (id == Mch.Turret)
        {
            if (!TurretReady(manager, player, f.Now) ||
                !TryPvpGround(player.Position, live.Position, Math.Min(PvpTurretPolicy.Range, RotationRange(skill.Range)), out var point) ||
                Vector3.Distance(point, live.Position) > PvpTurretPolicy.Radius + live.HitboxRadius) return false;
            handled = SendTurret(manager, player, live, f.Visible, f.Now, point);
        }
        else if (skill.TargetArea) handled = FullGround(manager, f, skill, live);
        else handled = SendFull(manager, f, new(id, direct ? target : player.GameObjectId, target));
        if (submitted != before)
        {
            if (skill.TargetArea && AutoMount) diagnostics.Mount.Attacked(f.Now);
            if (f.Now >= nextResourceLog)
            {
                nextResourceLog = f.Now + 15000;
                log.Information("[PvP] 已提交中立资源攻击，区域 {Zone}，资源 {Base}，技能 {Action}，策略 {Mode}。",
                    zone, live.BaseId, id, full ? "常规输出" : "基础连击");
            }
        }
        return handled;
    }
}
