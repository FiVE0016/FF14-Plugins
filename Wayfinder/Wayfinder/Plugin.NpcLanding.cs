using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;

namespace Wayfinder;

public sealed partial class Plugin
{
    // A reroute discards the travel leg, but must not forget the columns which just failed.
    private NpcLanding? npcLanding;

    private Objective? LiveLandingTarget(Objective goal)
    {
        if (goal.Territory != zone) return null;
        // Ground-targeted key items have a verified placement instead of a selectable actor.
        if (goal.GroundTarget)
            return selected != null && selected.Id == goal.GroundUse!.Quest &&
                selected.Sequence == goal.GroundUse.Stage && run.Current(selected, reader.ReadProgress(selected))
                ? goal : null;
        var kind = NpcLanding.Scenery(goal) ? ObjectKind.EventObj : ObjectKind.EventNpc;
        if (goal.ObjectId != 0)
        {
            var obj = objects.SearchById(goal.ObjectId);
            return obj is { Address: not 0, IsTargetable: true } && obj.ObjectKind == kind &&
                obj.GameObjectId == goal.ObjectId && obj.BaseId == goal.DataId && Expedition.Valid(obj.Position)
                ? goal with { Position = obj.Position } : null;
        }

        // A distant issuer can have only a placement when the trip begins.
        // Bind for landing only, without changing the quest or choosing among duplicates.
        Objective? actor = null;
        foreach (var obj in objects)
        {
            if (obj.ObjectKind != kind || obj.BaseId != goal.DataId || obj.Address == 0 ||
                !obj.IsTargetable || obj.GameObjectId is 0 or 0xE0000000 or ulong.MaxValue ||
                !Expedition.Valid(obj.Position) || Vector3.DistanceSquared(obj.Position, goal.Position) > 36) continue;
            if (actor != null) return null;
            actor = goal with { Position = obj.Position, ObjectId = obj.GameObjectId };
        }
        return actor;
    }

    private void LandingNote(string detail, bool fault = false)
    {
        Note(detail, issue: fault ? detail : null);
#if JOURNAL
        WayJournal.Note("同层降落", detail, fault);
#endif
    }

    private void RejectLanding(SpatialTrip trip, string reason, bool landed)
    {
        var plan = trip.Npc!;
        plan.Reject(landed ? position : null);
        trip.Landing = trip.TriedDescent = false;
        trip.Riding = ride.Mounted;
        trip.LandingSince = trip.LastAction = trip.SettledSince = 0;
        if (landed) ride.Reset();
        // Forget the provider's old aim even for short sidesteps within its usual retarget threshold.
        nav.Stop();
        var delta = position - plan.Actor.Position;
        LandingNote($"目标 {plan.Actor.DataId} · {reason}，排除该落点（{plan.Failures}）。水平 {new Vector2(delta.X,delta.Z).Length():F1} 米，高差 {delta.Y:F1} 米。", true);
    }

    private static Func<Vector3, Vector3, Vector3?> LandingProbe(NpcLanding plan) =>
        plan.WalkIn ? LandingGeometry.WalkInPad : LandingGeometry.Probe;

    private void PlanWalkIn(NpcLanding plan, long now)
    {
        plan.BeginWalkIn(nav.LandingOptions(plan.Actor, now), now);
        LandingNote($"目标 {plan.Actor.DataId} · 空中接近受阻，查找开阔落点，下马后步行接近原目标。");
    }

    // True consumes the tick. The original objective remains authoritative for interaction.
    private bool PrepareNpcLanding(SpatialTrip trip, long now, bool offer)
    {
        var goal = trip.Target;
        if (trip.Water || trip.BeforeTransfer || trip.Ground || trip.HuntPoint.HasValue ||
            !NpcLanding.Applies(goal)) return false;
        var distance2 = Vector3.DistanceSquared(position, goal.Position);
        var distant = !trip.Landing && distance2 > NpcLanding.ApproachRadius * NpcLanding.ApproachRadius;
        var early = trip.Npc == null && distant;
        if (early && !NpcLanding.CanPreview(distance2, ride.Flying, nav.SparrowFlight)) return false;

        var actor = LiveLandingTarget(trip.Npc?.Actor ?? goal);
        // A distant NPC or its platform may still be streaming. Keep the
        // existing approach and never charge these probes as failed landings.
        if (distant && nav.SparrowFlight && (actor == null || !LandingGeometry.Ready)) return false;
        // Static scenery may be hidden until another objective is credited.
        // Preserve the normal approach to its placement, never bind a stale instance.
        if (actor == null && NpcLanding.Scenery(goal) && trip.Npc == null && goal.ObjectId == 0)
            return false;
        if (actor == null || !LandingGeometry.Ready)
        {
            if (nav.Running || nav.GroundLeg) nav.StopForInteraction(now);
            if (trip.ProbeWait == 0) trip.ProbeWait = now;
            var reason = actor == null ? "等待重新确认现场目标" : "等待地形载入后查找同层落点";
            if (now - trip.ProbeWait < 2400) { Note(reason); return true; }
            // Some NPCs are not spawned until the player reaches their marker.
            // Keep discovery on the ground and never descend onto an unverified column.
            if (!ride.Flying && actor == null && goal.ObjectId == 0)
            {
                trip.Npc = null;
                trip.Landing = false;
                trip.Ground = true;
                return false;
            }
            Recover(reason, failure: false);
            return true;
        }
        trip.ProbeWait = 0;
        var key = RecoveryKey;
        if (trip.Npc == null || !trip.Npc.Matches(key, actor))
        {
            var candidate = npcLanding != null && npcLanding.Matches(key, actor) &&
                (npcLanding.LastRejected == 0 || now - npcLanding.LastRejected < 90_000)
                ? npcLanding : new NpcLanding(key, actor);
            if (ride.Flying && !candidate.WalkIn && LandingGeometry.Covered(actor.Position))
            {
                npcLanding = candidate;
                PlanWalkIn(candidate, now);
            }
            if (candidate.WaitingForPads(now)) return !early;
            if (nav.Running || nav.GroundLeg)
            {
                // Never advance a previous failed plan's search cursor with
                // distant probes. Changed live actors must use the old handoff.
                bool refined = ride.Flying && nav.SparrowFlight && trip.Npc == null && !trip.Landing &&
                    (!early || candidate != npcLanding || candidate.WalkIn && candidate.Failures == 0) &&
                    candidate.Select(position, LandingProbe(candidate)) &&
                    candidate.Aligned(candidate.Aim, LandingProbe(candidate)) &&
                    nav.RefineFlight(position, candidate.Aim, now);
                if (!refined)
                {
                    if (early) return false;
                    if (!nav.CanReleaseAtGoal(position, now, retarget: true))
                    { Recover("前一条路线已被接管，重新核对目标。", failure: false); return true; }
                    nav.StopForInteraction(now);
                    return true;
                }
                LandingNote(candidate.WalkIn
                    ? $"目标 {actor.DataId} · 沿当前 SPARROW 航段转往开阔落点 {candidate.Floor:F2}，保留步行终点。"
                    : $"目标 {actor.DataId} · 已核实同层落点，沿当前 SPARROW 航段接续悬停位置。");
            }
            trip.Npc = npcLanding = candidate;
            trip.Landing = trip.TriedDescent = false;
            trip.LandingSince = trip.LastAction = trip.SettledSince = 0;
        }
        var plan = trip.Npc;
        if (plan.Floor == null)
        {
            // An eave or wall may block approach even where the sky directly
            // over the actor is clear. Don't keep flying into the same facade.
            if (ride.Flying && !plan.WalkIn && (plan.Failures >= 2 || plan.Exhausted))
                PlanWalkIn(plan, now);
            if (plan.WaitingForPads(now)) return true;
            if (!plan.Select(position, LandingProbe(plan)))
            {
                if (!plan.Exhausted) { Note("正在核对目标周围的同层站位。"); return true; }
                if (ride.Flying && !plan.WalkIn)
                {
                    PlanWalkIn(plan, now);
                    return true;
                }
                const string reason = "目标周围没有其他可用的同层落点";
                if (ride.Flying)
                {
                    // No blind descent. Release the current leg before re-evaluating other routes.
                    if (offer) { mapSpatial = null; DeferOffer(reason); }
                    else RouteFailure(now, reason, exhausted: true);
                    return true;
                }
                trip.Ground = true;
                trip.Npc = null;
                nav.AvoidRealmForWalk();
                LandingNote(reason + "，改走地面路线。", true);
                return false;
            }
            if (plan.Floor is not { } floor) return true;
            LandingNote(plan.WalkIn
                ? $"目标 {actor.DataId} · 已核实开阔落点 ({floor.X:F2}, {floor.Y:F2}, {floor.Z:F2})，着陆后步行。"
                : $"目标 {actor.DataId} · 已核实同层落点 ({floor.X:F2}, {floor.Y:F2}, {floor.Z:F2})，飞到落点上方再降落。");
        }
        trip.Point = plan.Aim;
        if (!trip.Landing && !ride.Flying && !ride.Pending && !nav.Running &&
            plan.OnFloor(position) && (dialog.CanReach(actor) ||
                Expedition.NeedsNativeRange(actor) && !QuestInteraction.NativeRangeAvailable))
            trip.Landing = true;
        return false;
    }

    private bool VerifyNpcTouchdown(SpatialTrip trip, long now)
    {
        if (trip.Npc is not { } plan) return true;
        if (ride.Mounted || ride.Pending || ride.Flying || ride.Transition ||
            objects.LocalPlayer is not { IsDead: false, IsCasting: false }) return false;
        if (trip.SettledSince == 0) trip.SettledSince = now;
        var actor = LiveLandingTarget(plan.Actor);
        if (actor == null || !plan.Matches(RecoveryKey, actor))
        {
            if (now - trip.SettledSince >= 600)
                Recover("落地后目标实例或位置有变化，重新核对现场。", failure: false);
            return false;
        }
        if (plan.WalkIn)
        {
            if (!plan.AtPad(position) || LandingGeometry.WalkInPad(position, actor.Position) is not { } ground ||
                Math.Abs(position.Y - ground.Y) > .65f)
            {
                if (now - trip.SettledSince >= 600)
                    Recover("落地位置变化，按实际地面重新规划。", failure: false);
                return false;
            }
            // Reaching the pad never completes the NPC leg. Release the mount,
            // keep the actor, and let ordinary ground routing find the entrance.
            trip.WalkInTarget = actor;
            trip.WalkInPlan = plan;
            trip.Npc = null;
            npcLanding = plan;
            trip.Ground = true;
            trip.Landing = trip.TriedDescent = trip.Riding = trip.WasAirborne = false;
            trip.LandingSince = trip.LastAction = trip.SettledSince = 0;
            trip.ReturnFlight = null;
            nav.AvoidRealmForWalk();
            LandingNote($"目标 {actor.DataId} · 已在开阔处着陆并下马，沿地面路线步行接近。");
            return false;
        }
        if (plan.OnFloor(position) && Expedition.NeedsNativeRange(actor) && !QuestInteraction.NativeRangeAvailable)
        {
            // Return control to the issuer/quest runner without authorizing a click.
            npcLanding = null;
            LandingNote($"目标 {actor.DataId} · 已落地，尚未确认交互范围。");
            return true;
        }
        bool reachable = actor.Emote is { } emote
            ? emote.InRange(position, actor.Position)
            : dialog.CanReach(actor);
        if (plan.Reached(position, reachable))
        {
            npcLanding = null;
            LandingNote($"目标 {actor.DataId} · 落地后已确认在同层交互范围。");
            return true;
        }
        // Do not reject a valid spot while dismount and targetability settle.
        if (now - trip.SettledSince < 600) return false;
        RejectLanding(trip, MathF.Abs(position.Y - actor.Position.Y) > 1.65f
            ? "着地楼层与目标不符" : "落地后无法交互", landed: true);
        return false;
    }
}
