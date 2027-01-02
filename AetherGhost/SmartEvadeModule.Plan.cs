using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace LocalToolkit;

internal sealed unsafe partial class SmartEvadeModule
{
    private const ulong NoTarget = 0xE0000000;
    private const uint Sprint = 3;
    private readonly record struct Candidate(uint Skill, ulong Target, Vector2 Landing, float Score);
    private readonly record struct Contact(ulong Id, Vector3 Position, long Time);
    private readonly Contact[] recent = new Contact[9];

    private static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    private void Plan(ActionManager* m, IPlayerCharacter me, EvadeNavigation.Frame frame, long now)
    {
        var origin = Flat(me.Position);
        var delta = frame.Destination - origin;
        var length = delta.Length();
        if (!(length is > .3f and < 80)) return;
        var toward = delta / length;
        var age = (now - planAt) * .001f;
        var remaining = frame.DangerIn > 0 ? frame.DangerIn - age : 0;
        if (frame.DangerIn > 0 && remaining <= .18f) { Trace(now, "预警时间过短，继续走位。"); return; }
        if (!frame.Returning && frame.LeewaySeconds > 0 && !preferences.Current.EvadePreferDash)
        { Status = "步行仍有余量。"; return; }
        // GScore covers the entire route, often beyond the orange telegraph.
        // Cap it at the first clear spot along the planned leg when possible.
        var walk = frame.Returning ? 0 : frame.TimeToGoal;
        for (float d = .25f; !frame.Returning && d < Math.Min(32, length + .25f); d += .25f)
        {
            var step = Math.Min(d, length);
            if (!frame.Safe(origin + toward * step, .1f)) continue;
            walk = Math.Min(walk, step / frame.Speed);
            break;
        }
        var intent = frame.Returning ? EvadePolicy.Intent.Return : EvadePolicy.Decide(preferences.Current.EvadePreferDash, frame.DangerIn,
            frame.LeewaySeconds, walk, age);
        if (intent == EvadePolicy.Intent.Walk)
        {
            Trace(now, "步行来得及或缺少明确截止时间，保留位移。");
            return;
        }
        Candidate best = default;
        var candidates = 0;
        var unstable = false;
        var selection = targets.Target?.GameObjectId ?? 0;
        var offered = returnTarget;
        if (frame.Returning && !CanReturn(now)) return;
        var priorEnemy = recent[8];
        var startSeq = m->LastUsedActionSequence;
        foreach (var skill in EvadeJobs.For(job))
        {
            if (frame.Returning && skill.Kind != EvadeKind.Enemy) continue;
            if (skill.Level > me.Level || m->GetAdjustedActionId(skill.Id) != skill.Id) continue;
            switch (skill.Kind)
            {
                case EvadeKind.Friendly:
                    for (int i = 0; i < Math.Min(8, party.Length); i++)
                        if (party[i] is { } row && row.EntityId != me.EntityId &&
                            objects.SearchByEntityId(row.EntityId) is IPlayerCharacter ally && ally.EntityId == row.EntityId)
                            ContactPoint(ally, i, skill);
                    break;
                case EvadeKind.Enemy:
                case EvadeKind.Backstep:
                    const StatusFlags engaged = StatusFlags.Hostile | StatusFlags.InCombat;
                    if (frame.Returning)
                    {
                        if (objects.SearchById(offered) is IBattleNpc foe && foe.GameObjectId == offered &&
                            (foe.StatusFlags & engaged) == engaged && !wrath.IsInvincible(foe) &&
                            !wrath.IsSightBlocked(foe) && CanSpend(skill.Id))
                            ContactPoint(foe, 8, skill);
                        break;
                    }
                    if (targets.Target is IBattleNpc enemy && (enemy.StatusFlags & engaged) == engaged &&
                        enemy.GameObjectId == selection && (enemy.TargetObjectId == me.GameObjectId ||
                            priority.RecentCombatAttack(now).Target == selection) &&
                        priority.ManualCombatLock() is var locked &&
                        (locked == 0 || locked == selection) && !wrath.IsInvincible(enemy) && !wrath.IsSightBlocked(enemy))
                        ContactPoint(enemy, 8, skill);
                    break;
                case EvadeKind.Ground:
                    if (m->GetActionStatus(ActionType.Action, skill.Id, NoTarget) != 0) break;
                    // Do not open a placement cursor. Stay on the ray BMR chose.
                    var distance = Math.Clamp(length, 1.5f, skill.Range - .25f);
                    for (float extra = 0; extra <= 3 && distance + extra < skill.Range; extra += .5f)
                    {
                        var aim = origin + toward * (distance + extra);
                        if (CliffDash.TryDestination(skill.Id, origin, me.Rotation, null, aim, null, out var ground)
                            && Consider(skill.Id, NoTarget, ground, .85f)) break;
                    }
                    break;
                case EvadeKind.Forward:
                case EvadeKind.Backward:
                    // UseActionLocation uses the actual current facing. Do not rotate
                    // the player or enqueue a camera-relative manual action.
                    if (m->GetActionStatus(ActionType.Action, skill.Id, NoTarget) == 0 &&
                        CliffDash.TryDestination(skill.Id, origin, me.Rotation, null, null, null, out var facing))
                        Consider(skill.Id, NoTarget, facing, 1.15f);
                    break;
            }
        }

        if (best.Skill == 0 && unstable && remaining > .45f)
        {
            Status = "等待确认位移目标的位置。";
            return;
        }
        if (best.Skill == 0 && EvadePolicy.Sprint(intent, preferences.Current.EvadeSprint, walk, remaining) &&
            m->GetActionStatus(ActionType.GeneralAction, 4, NoTarget) == 0 &&
            m->GetAdjustedActionId(Sprint) == Sprint && m->GetActionStatus(ActionType.Action, Sprint, me.GameObjectId) == 0)
            best = new(Sprint, me.GameObjectId, origin, 0);
        if (best.Skill == 0)
        {
            if (frame.Returning) Status = "继续步行回到近战范围。";
            else Trace(now, candidates > 0 ? "落点、路径、耗时或地面复核不通过，继续走位。" : "没有可用的位移或紧急冲刺，继续走位。");
            return;
        }
        if ((targets.Target?.GameObjectId ?? 0) != selection || m->LastUsedActionSequence != startSeq ||
            !CanSubmit(m, me, Environment.TickCount64) || !EvadePolicy.Fresh(planAt, Environment.TickCount64) ||
            m->GetAdjustedActionId(best.Skill) != best.Skill ||
            m->GetActionStatus(ActionType.Action, best.Skill, best.Target) != 0) return;
        Vector3 point = default;
        if (best.Skill != Sprint)
        {
            if (!frame.SafePath(origin, best.Landing) ||
                !cliff.EvadeFloor(zone, me.Position, best.Landing, out var place)) return;
            if (CliffDash.UsesGround(best.Skill)) point = place;
        }
        var submittedAt = Environment.TickCount64;
        if (!EvadePolicy.Fresh(planAt, submittedAt) ||
            frame.DangerIn > 0 && frame.DangerIn <= (submittedAt - planAt) * .001f +
                (best.Skill == Sprint ? .25f : .18f + Vector2.Distance(origin, best.Landing) / 42f)) return;
        if (frame.Returning)
        {
            if (!CanReturn(submittedAt) || !CanSpend(best.Skill)) return;
            nextReturn = now + 800;
        }
        else nextAction = now + 800;
        var ok = OwnedGameAction.Location(m, best.Skill, best.Target, &point);
        var seq = m->LastUsedActionSequence;
        var request = seq != startSeq ? seq : 0u;
        if (ok || request != 0)
        {
            // A return's retry timer and receipt must never lock out a new
            // emergency. The actual animation lock and queue still apply.
            pendingReturn = frame.Returning;
            if (frame.Returning) nextReturn = now + 1800;
            else nextAction = now + 1800;
            sequence = request;
            sentAt = now;
            Volatile.Write(ref confirmed, 0);
            Volatile.Write(ref pending, best.Skill);
        }
        Status = request != 0 ? "已观察到技能请求，等待回执。" : ok ? "本地受理，尚无请求序号。" : "本地未受理，继续走位。";
        if (preferences.Current.EvadeDiagnostics)
            log.Information("[智能位移避险] 职业 {Job}，{Mode}，步行约 {Walk:F2} 秒，危险倒计时 {Remaining:F2} 秒，余量 {Slack:F2} 秒，#{Action}，预计位移 {Distance:F1} 米，提交 {Accepted}，请求序号 {Seq}。{Status}",
                job, frame.Returning ? "安全回近战" : intent == EvadePolicy.Intent.Urgent ? "步行不足" : "优先位移",
                walk, remaining, frame.LeewaySeconds, best.Skill, Vector2.Distance(origin, best.Landing), ok, request, Status);

        bool CanReturn(long at)
        {
            var hit = priority.RecentCombatAttack(at);
            return preferences.Current.SmartEvade && preferences.Current.MaintainCombatRange &&
                offered == returnTarget && EvadePolicy.ReturnTarget(offered, selection, priority.ManualCombatLock(),
                    hit.Target, hit.Confirmed);
        }

        bool CanSpend(uint action)
        {
            if (ActionManager.MemberFunctionPointers.GetMaxCharges == null ||
                ActionManager.MemberFunctionPointers.GetCurrentCharges == null) return false;
            var max = ActionManager.GetMaxCharges(action, me.Level);
            return max == EvadeJobs.ChargesAt(action, me.Level) &&
                EvadeJobs.CanSpend((int)m->GetCurrentCharges(action), max, preferences.Current.EvadeReserveCharge);
        }

        void ContactPoint(IBattleChara actor, int index, EvadeSkill skill)
        {
            if (actor is not { Address: not 0, IsDead: false, CurrentHp: > 0, IsTargetable: true } ||
                MathF.Abs(actor.Position.Y - me.Position.Y) > .65f ||
                ActionManager.MemberFunctionPointers.GetActionInRangeOrLoS == null ||
                ActionManager.MemberFunctionPointers.CanUseActionOnTarget == null ||
                !ActionManager.CanUseActionOnTarget(skill.Id, (GameObject*)actor.Address) ||
                ActionManager.GetActionInRangeOrLoS(skill.Id, (GameObject*)me.Address, (GameObject*)actor.Address) != 0 ||
                m->GetActionStatus(ActionType.Action, skill.Id, actor.GameObjectId) != 0) return;
            var center = Flat(actor.Position);
            var target = skill.Kind == EvadeKind.Backstep ? center :
                CliffDash.TargetContact(origin, center, me.HitboxRadius, actor.HitboxRadius);
            if (!CliffDash.TryDestination(skill.Id, origin, me.Rotation, target, null, null, out var landing)) return;
            var previous = index == 8 ? priorEnemy : recent[index];
            if (previous.Time != now) recent[index] = new(actor.GameObjectId, actor.Position, now);
            if (previous.Id != actor.GameObjectId || now - previous.Time is <= 0 or > 200)
            { unstable = true; return; }
            if (Vector3.Distance(previous.Position, actor.Position) > .06f + .001f * (now - previous.Time)) return;
            if (frame.Returning && !EvadePolicy.ReturnUseful(origin, landing, frame.Destination, frame.Speed,
                Vector2.Distance(origin, center) - actor.HitboxRadius, out walk)) return;
            if (skill.Kind == EvadeKind.Friendly && !frame.Safe(center, .9f)) return;
            Consider(skill.Id, actor.GameObjectId, landing, 1.15f);
        }

        bool Consider(uint id, ulong target, Vector2 end, float margin)
        {
            candidates++;
            if (!frame.Returning && !EvadePolicy.Useful(origin, end, frame.Destination, frame.Speed, walk, remaining) ||
                !frame.Safe(end, margin) || !frame.SafePath(origin, end)) return false;
            var cost = Vector2.DistanceSquared(end, frame.Destination);
            if (best.Skill != 0 && cost >= best.Score) return false;
            if (!cliff.EvadeFloor(zone, me.Position, end, out _)) return false;
            best = new(id, target, end, cost);
            return true;
        }
    }
}
