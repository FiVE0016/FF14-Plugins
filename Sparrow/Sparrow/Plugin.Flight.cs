using System.Numerics;
using Dalamud.Game.ClientState.Conditions;

namespace Sparrow;

public sealed partial class Plugin
{
    private readonly SpatialExperience spatial = new();
    private AirTransfer? transfer;
    private CancellationTokenSource? padCancel;
    private Task<AtlasMesh.Landing[]>? padSearch;
    private long nextTrackGoal;

    private SpatialExperience? Experience(TravelMode mode)
    {
        if (preview || mode==TravelMode.Ground) return null;
        spatial.Bind(identity.ContentId,zone,instance,mode);
        return spatial;
    }

    private bool Retarget(ulong id,Vector3 point) =>
        CanRetarget(id,point,out var here) && ChangeEndpoint(here,point,Environment.TickCount64);

    private bool CanRetarget(ulong id,Vector3 point,out Vector3 here)
    {
        here=default;
        if (!framework.IsInFrameworkUpdateThread || !Ready || !external || id==0 || id!=ticket ||
            preview || trip!=null || boundGround || shortPvp || directSlide || personal!=null ||
            route is not { State:Phase.Active } leg || !Stable || !scene.Ready || drive.Manual ||
            client.TerritoryType!=zone || client.Instance!=instance || !Valid(point) ||
            objects.LocalPlayer is not { IsDead:false } me || me.GameObjectId!=actor ||
            !Valid(me.Position) || Natural!=leg.Mode || PathfinderHold()!=null) return false;
        here=me.Position;
        return true;
    }

    private bool ChangeEndpoint(Vector3 here,Vector3 point,long now)
    {
        if (route==null || padSearch!=null || transfer is { LandAtFlag:true } ||
            transfer is { Stage:not (AirTransfer.Step.Direct or AirTransfer.Step.WalkIn) }) return false;
        if (route.Goal==point) return true;
        if (!route.MoveGoal(here,point,risk,now)) return false;
        DropTransfer();
        drive.Pause();
        if(route.Mode==TravelMode.Ground) GroundObstacles(point,now);
        return true;
    }

    private void TrackMovingTarget(long now)
    {
        if (personal is not { Ignore: >0, Waiting:false, Travel:false } goal ||
            goal.Ignore!=exclude || route is not { State:Phase.Active } leg ||
            leg.Mode!=Natural || targets.Target is not { IsTargetable:true } selected ||
            selected.GameObjectId!=goal.Ignore) return;
        var point=selected.Position;
        if (!Valid(point)) return;
        bool arrived=Vector3.DistanceSquared(position,goal.Point)<=goal.Radius*goal.Radius;
        if (arrived && Vector3.DistanceSquared(position,point)<=goal.Radius*goal.Radius) return;
        // Do not keep restarting a search as the target walks. Wait until
        // steering has resumed unless the old endpoint would end this trip.
        if (!arrived && (now<nextTrackGoal || !leg.Aim.HasValue ||
            Vector3.DistanceSquared(point,goal.Point)<1.5f*1.5f)) return;
        if (ChangeEndpoint(position,point,now))
        {
            goal.Point=point;
            nextTrackGoal=now+750;
        }
    }

    private bool FlightDestination(Vector3 near,out Vector3 point)
    {
        if (terrain.FlightGoal(near,out point)) return true;
        // Only a heightless flag on confirmed dry ground may use a covered
        // destination. Never move an explicit XYZ point to another floor.
        return terrain.ProjectFlag(near,out point,out bool wet) && !wet &&
            terrain.Nearest(point,0,.25f)!=null && Covered(point);
    }

    private bool FlagOnGround => !flags[ConditionFlag.InFlight] && !flags[ConditionFlag.Diving] &&
        !flags[ConditionFlag.Swimming] && !flags[ConditionFlag.Jumping] && !flags[ConditionFlag.Jumping61] &&
        terrain.DryFooting(position);

    private bool Covered(Vector3 foot) =>
        scene.Cast(foot+Vector3.UnitY*.12f,Vector3.UnitY,5,out var hit) && hit!=null;

    private Vector3? VerifyPad(Vector3 point)
    {
        if (terrain.Nearest(point,0,.45f) is not { } foot || !terrain.DryFooting(foot) ||
            !scene.Cast(foot+Vector3.UnitY*.12f,Vector3.UnitY,5,out var hit) || hit!=null ||
            !terrain.Clear(foot,foot+AirTransfer.Hover,TravelMode.Flight) ||
            !terrain.Clear(foot+AirTransfer.Hover,foot,TravelMode.Flight)) return null;
        return foot;
    }

    private void EndPadSearch()
    {
        padCancel?.Cancel();
        padCancel?.Dispose();
        padCancel=null;
        padSearch=null;
    }

    private void DropTransfer()
    {
        EndPadSearch();
        transfer=null;
        nextTrackGoal=0;
    }

    private void SearchPads(AirTransfer plan, AtlasMesh mesh, bool departure,long now)
    {
        var anchor=departure?position:plan.Goal;
        var from=departure?plan.Goal:position;
        var radius=departure?1f:plan.Radius;
        plan.Departing=departure;
        plan.Anchor=anchor;
        plan.Since=now;
        padCancel=new();
        var token=padCancel.Token;
        padSearch=Task.Run(()=>mesh.LandingOptions(from,anchor,radius,true,token),token);
        drive.Pause();
        message=departure?"寻找可步行到达的起飞点":"寻找能走到终点的落脚点";
    }

    private void NeedPads(AirTransfer plan,bool departure,long now)
    {
        drive.Pause();
        if (atlasZone==zone && atlas!=null) { SearchPads(plan,atlas,departure,now); return; }
        if (plan.WaitingSince==0) plan.WaitingSince=now;
        if (baking!=null && now-plan.WaitingSince<3000)
        { message="上方有遮挡，等待地面地图确认起降点"; return; }
        Finish(Phase.Failed,"上方有遮挡，未能核实附近的地面通路");
    }

    private void TransferLeg(Vector3 target,float radius,TravelMode mode,long now,string text)
    {
        drive.Pause();
        if (route is { State:Phase.Active }) route.End(Phase.Cancelled,text);
        route=new(LegTerrain(mode),position,target,radius,mode,risk,now,
            obstacles:mode==TravelMode.Ground?GroundObstacles(target,now):null,experience:Experience(mode));
        route.Observe(text);
        message=text;
        refresh=false;
        log.Information("[SPARROW] {Stage}", text);
    }

    private void SelectPad(AirTransfer plan,long now)
    {
        if (!plan.Next(VerifyPad,now))
        {
            Finish(Phase.Failed,plan.Departing?"未确认连通且有净空的起飞点":"未确认连通且有净空的落脚点");
            return;
        }
        if (plan.Departing) TransferLeg(plan.Pad,.5f,TravelMode.Ground,now,"步行离开遮挡，准备起飞");
        else TransferLeg(plan.Pad+AirTransfer.Hover,.5f,TravelMode.Flight,now,"接近落脚点，保留原终点");
    }

    private bool TickTransfer(long now,bool flying,bool landed)
    {
        if (preview || boundGround || trip!=null || shortPvp || route==null ||
            route.Mode!=TravelMode.Flight && transfer==null) return false;
        var plan=transfer??=new(route.Goal,route.Tolerance);
        if (plan.Stage==AirTransfer.Step.WalkIn) return false;
        if (plan.Stage is AirTransfer.Step.Approach or AirTransfer.Step.Descend)
        {
            if (!flying || plan.GroundCheckAt!=null)
            {
                bool grounded=plan.LandAtFlag ? FlagOnGround : !flags[ConditionFlag.Diving] && terrain.DryFooting(position);
                if (plan.Touchdown(position,flying,grounded))
                {
                    plan.Stage=AirTransfer.Step.WalkIn;
                    wasFlying=false;
                    if(personal!=null) personal.Mode=TravelMode.Ground;
                    TransferLeg(plan.Goal,plan.Radius,TravelMode.Ground,now,"已核实着陆，步行至原终点");
                }
                else if (plan.LandAtFlag && plan.AtPad(position) &&
                    !flags[ConditionFlag.Diving] && !flags[ConditionFlag.Swimming] &&
                    now-(plan.GroundCheckAt??=now)<600)
                {
                    // Flight may clear just before the last falling frame. Wait
                    // at the pad without steering or sending another jump.
                    drive.Pause();
                    message="等待旗标落脚点的地面确认";
                }
                else Finish(Phase.Failed,"未在预定地面着陆，停止飞行导航");
                return true;
            }
            Vector3 aim;
            if (plan.Stage==AirTransfer.Step.Approach)
            {
                if (!plan.CanGlide(position,now) ||
                    route.Aim is { } heading && Vector3.Dot(heading-position,plan.Pad-position)<=0 ||
                    VerifyPad(plan.Pad) is not { } pad ||
                    !plan.BeginGlide(position,pad,terrain,spatial.Apply(risk,now),now,out aim))
                    return false;
                // Replace only the airborne leg. The ticket, dry landing
                // receipt and original ground destination stay unchanged.
                TransferLeg(plan.Pad,.3f,TravelMode.Flight,now,"下滑通道已核实，提前缓降");
            }
            else if (now-plan.Since>3500 || VerifyPad(plan.Pad) is not { } foot)
            {
                SelectPad(plan,now);
                return true;
            }
            else if (plan.Gliding)
            {
                if (!plan.GuideGlide(position,foot,terrain,risk,out aim))
                {
                    plan.AbandonGlide();
                    TransferLeg(plan.Pad+AirTransfer.Hover,.5f,TravelMode.Flight,now,"下滑通道变化，恢复原进场路线");
                    return true;
                }
            }
            else
            {
                if (!terrain.Clear(position,foot,TravelMode.Flight) || !(risk.Cost(position,foot)<=.001f))
                {
                    SelectPad(plan,now);
                    return true;
                }
                aim=foot-Vector3.UnitY*.18f;
            }
            if (!drive.Aim(position,aim,TravelMode.Flight))
                Finish(drive.Manual?Phase.Cancelled:Phase.Failed,drive.Status);
            return true;
        }
        if (landed || plan.Stage!=AirTransfer.Step.Direct ||
            !plan.LandAtFlag && Vector3.Distance(position,plan.Goal)<=plan.Radius)
            return false;
        if (plan.LandAtFlag && !flying && drive.JumpSent &&
            Vector3.Distance(position,route.Goal)<=route.Tolerance)
        {
            // A short first jump can briefly enter the approach sphere.
            // Let TakeOff finish its bounded jump sequence before testing arrival.
            if (!drive.Aim(position,route.Goal,TravelMode.Flight))
                Finish(drive.Manual?Phase.Cancelled:Phase.Failed,drive.Status);
            return true;
        }
        if (padSearch is { } job)
        {
            if (!job.IsCompleted && now-plan.Since<500) return true;
            EndPadSearch();
            if (plan.Departing==flying || !job.IsCompletedSuccessfully)
            { Finish(Phase.Failed,"起降条件已变化或落脚点搜索未完成"); return true; }
            plan.Candidates(job.Result,plan.Departing,plan.Anchor,risk,settings.Preference==RoutePreference.Safest);
            SelectPad(plan,now);
            return true;
        }
        if (!flying && !plan.CheckedDeparture && !drive.JumpSent && terrain.DryFooting(position))
        {
            plan.CheckedDeparture=true;
            if (Covered(position))
            {
                if (Vector3.DistanceSquared(position,plan.Goal)<=64 &&
                    terrain.DryFooting(plan.Goal) && terrain.Clear(position,plan.Goal,TravelMode.Ground))
                {
                    plan.Stage=AirTransfer.Step.WalkIn;
                    if(personal!=null) personal.Mode=TravelMode.Ground;
                    TransferLeg(plan.Goal,plan.Radius,TravelMode.Ground,now,"终点在遮挡内，沿已确认的地面接近");
                }
                else
                {
                    plan.CheckedDeparture=false;
                    NeedPads(plan,true,now);
                }
                return true;
            }
        }
        if (flying && !plan.CheckedArrival && now>=plan.ProbeAt &&
            Vector3.DistanceSquared(position,plan.Goal)<55*55)
        {
            if (plan.LandAtFlag)
            {
                // Already flying to the hover point. Check even open terrain,
                // or find a connected alternative for a covered destination.
                if (VerifyPad(plan.Goal) is { } pad && risk.Cost(pad+AirTransfer.Hover,pad)<=.001f)
                {
                    plan.ApproachFlag(pad,now);
                    return false;
                }
                NeedPads(plan,false,now);
                return true;
            }
            plan.ProbeAt=now+400;
            if (terrain.Nearest(plan.Goal,0,.45f) is { } ground &&
                scene.Cast(ground+Vector3.UnitY*.12f,Vector3.UnitY,5,out var hit))
            {
                if (hit!=null)
                {
                    plan.ProbeAt=now;
                    NeedPads(plan,false,now);
                    return true;
                }
                plan.CheckedArrival=true;
            }
        }
        return false;
    }

    private bool ContinueTransfer(long now,bool flying)
    {
        if (transfer is not { } plan || route==null) return false;
        if (plan.LandAtFlag && route.State==Phase.Arrived &&
            plan.Stage is AirTransfer.Step.Direct or AirTransfer.Step.WalkIn)
        {
            if (plan.Stage==AirTransfer.Step.WalkIn && FlagOnGround &&
                Vector3.Distance(position,plan.Goal)<=plan.Radius)
                Finish(Phase.Arrived,"已核实到达旗标地面");
            else Finish(Phase.Failed,"未核实到达旗标地面，停止导航");
            return true;
        }
        if (plan.Stage is not (AirTransfer.Step.WalkOut or AirTransfer.Step.Approach)) return false;
        if (flying==plan.Departing || !flags[ConditionFlag.Mounted] || flags[ConditionFlag.Diving])
        { Finish(Phase.Failed,"起降状态已变化，停止接续"); return true; }
        if (route.State!=Phase.Arrived || VerifyPad(plan.Departing?position:plan.Pad)==null)
        {
            SelectPad(plan,now);
            return true;
        }
        if (plan.Departing)
        {
            plan.CheckedDeparture=true;
            plan.WaitingSince=0;
            plan.Stage=AirTransfer.Step.Direct;
            TransferLeg(plan.FlightGoal,plan.FlightRadius,TravelMode.Flight,now,"已离开遮挡，复核起飞路线");
        }
        else
        {
            plan.Stage=AirTransfer.Step.Descend;
            plan.Since=now;
            TransferLeg(plan.Pad,.3f,TravelMode.Flight,now,"核实落脚点，等待确认着陆");
        }
        return true;
    }
}
