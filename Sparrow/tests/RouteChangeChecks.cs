using System.Numerics;
using Sparrow;

internal static class RouteChangeChecks
{
    private sealed class Hazard : IRisk
    {
        public float Cost(Vector3 from, Vector3 to) => from.X==2 || to.X==2 ? 3f : 0;
    }
    private sealed class LevelPad : IProbe
    {
        public bool Cast(Vector3 origin,Vector3 direction,float distance,out Vector3? hit)
        {
            // The clearance probe weights the distance of the actual
            // intersection to the landing site, including an oblique ray.
            float t=direction.Y<0 ? -origin.Y/direction.Y : float.PositiveInfinity;
            hit=t>=0 && t<=distance ? origin+direction*t : null;
            return true;
        }
    }

    private sealed class Fence : IRisk
    {
        public float Cost(Vector3 from,Vector3 to) => from.X>2 && to.X<=2 ? 1 : 0;
    }

    internal static void Run(Action<bool,string> check)
    {
        var open=new Terrain(new World());
        var here=Vector3.Zero;
        var old=Vector3.UnitX*8;
        var target=Vector3.UnitZ*11;
        var safe=ThreatMap.Empty;
        RouteSession Make(bool preview=false,Vector3[]? fixedPath=null) =>
            new(open,here,old,.6f,TravelMode.Ground,safe,1,preview,fixedPath);
        var route=Make();
        route.Tick(here,safe,5);
        check(route.MoveGoal(here,target,safe,23) && route.Replans==0 && route.Goal==target &&
            route.Aim==null && route.Path.Count==0,"same session forgets prior motion on a moving target");
        check(!route.MoveGoal(here,old,safe,64) && route.MoveGoal(here,target,safe,64) &&
            route.Goal==target,"retarget rate control accepts unchanged requests");
        var moving=Make();
        check(moving.MoveGoal(here,target,safe,40) && moving.MoveGoal(target,old,safe,65) &&
            moving.State==Phase.Active && moving.Goal==old,"obsolete arrival overrides tracking cooldown");
        check(!route.MoveGoal(here,new(float.NaN),safe,500) && !route.MoveGoal(here,new(20000),safe,510)
            && route.Goal==target,"bad coordinates cannot replace a target");
        route.Tick(old,safe,600);
        check(route.State==Phase.Active,"passing the old endpoint must not complete a changed route");
        route.Tick(target,safe,700);
        check(route.State==Phase.Arrived && !route.MoveGoal(target,old,safe,800),
            "only the new endpoint completes the route and ended routes stay closed");
        check(!Make(true).MoveGoal(here,target,safe,20) &&
            !Make(false,[old]).MoveGoal(here,target,safe,20),"immutable previews and caller-provided paths");
        var mesh=AtlasMesh.Bake([
            new(new(-12,0,-12),new(-12,0,12),new(12,0,12)),
            new(new(-12,0,-12),new(12,0,12),new(12,0,-12))],1);
        var asyncRoute=Make();
        asyncRoute.Offer(mesh,here,safe,10);
        check(asyncRoute.MoveGoal(here,target,safe,15) && asyncRoute.CompletePath.Count==0,
            "an old atlas job cannot publish over a changed destination");
        for(int i=0;i<30 && asyncRoute.Aim==null;i++) asyncRoute.Tick(here,safe,20+i*16);
        check(asyncRoute.Aim is { Z:>0 } steer && Math.Abs(steer.X)<.01f,
            "motion proceeds towards the replacement point");
        var t=new AirTransfer(target,.65f);
        AtlasMesh.Landing Option(int x) => new(new(x,0,0),x,x);
        AtlasMesh.Landing[] list=[Option(0),Option(2),Option(3),Option(6),Option(7),Option(8)];
        t.Candidates(list,false,here,new Hazard(),true);
        check(t.Next(p=>p,200) && t.Pad.X==3 && t.Stage==AirTransfer.Step.Approach &&
            t.Goal==target && t.Radius==.65f,"avoid hazardous pads without replacing the final goal");
        check(!t.Touchdown(t.Pad,true,true) && !t.Touchdown(t.Pad,false,false) &&
            !t.Touchdown(t.Pad+Vector3.UnitY*2,false,true) &&
            !t.Touchdown(t.Pad+Vector3.UnitZ*2,false,true) && t.Touchdown(t.Pad,false,true),
            "only the expected dry landing on the right floor may start walking");
        check(t.Next(p=>p,205) && t.Next(p=>p,210) && !t.Next(p=>p,215),
            "bound retries on blocked pads");
        t.Candidates(list,true,here,safe,false);
        check(t.Next(p=>p.X==2 ? null : p.X==3 ? p+Vector3.UnitY : p,500) &&
            t.Pad.X==6 && t.Stage==AirTransfer.Step.WalkOut && !t.Touchdown(t.Pad,false,true),
            "takeoff skips blocked and wrong-floor pads without triggering a landing");
        var flag=new AirTransfer(target,1.5f) { LandAtFlag=true };
        flag.ApproachFlag(target,600);
        var falling=target+Vector3.UnitY*.4f;
        check(flag.GroundCheckAt==null && flag.AtPad(falling) && !flag.Touchdown(falling,false,false),
            "clearing flight near the flag does not confirm footing on a falling frame");
        flag.GroundCheckAt=740;
        check(!flag.Touchdown(flag.FlightGoal,false,true) && !flag.Touchdown(target,true,true) &&
            flag.Touchdown(target,false,true) && flag.Since==600 && flag.GroundCheckAt==740 && t.GroundCheckAt==null,
            "a pending ground check keeps its own start time and needs a dry landing on this flag's pad");
        var air=new Terrain(new LevelPad());
        var approach=new Vector3(10,5,0);
        var flagPad=new AirTransfer(here,1.5f) {LandAtFlag=true};
        flagPad.ApproachFlag(here,300);
        check(!flagPad.CanGlide(Vector3.UnitY*3,301) && !flagPad.CanGlide(new(4,9,0),301) &&
            !flagPad.CanGlide(new(11,1,0),301) && !flagPad.CanGlide(new(12,0,0),301) &&
            !flagPad.CanGlide(new(float.NaN),301),"vertical, steep, low or unknown approach retains verified hover");
        var obstacle=new Terrain(new World(wall:true));
        check(!flagPad.BeginGlide(approach,here,air,new Fence(),320,out _) &&
            flagPad.Stage==AirTransfer.Step.Approach,"late threat blocks descent before the first steering input");
        check(!flagPad.BeginGlide(approach,here,new Terrain(new World(broken:true)),safe,500,out _) &&
            !flagPad.BeginGlide(approach,here-Vector3.UnitY*2,open,safe,660,out _),
            "no glide through unloaded terrain or toward a different floor");
        check(flagPad.BeginGlide(approach,here,air,safe,820,out var aim) &&
            flagPad.Stage==AirTransfer.Step.Descend && flagPad.Gliding && aim.X is >0 and <10 &&
            aim.Y is >3.75f and <5 && flagPad.Goal==here && flagPad.Radius==1.5f,
            "clear full approach starts a shallow descent and preserves the ticket destination");
        var near=approach;
        bool continuous=true;
        for(int i=0;i<90 && !flagPad.AtPad(near);i++)
        {
            if(!flagPad.GuideGlide(near,here,air,safe,out var next) || !(next.Y<near.Y && next.X<near.X))
            { continuous=false;break; }
            near+=Vector3.Normalize(next-near)*.22f;
        }
        check(continuous && flagPad.AtPad(near) && !flagPad.Touchdown(near,true,true) &&
            !flagPad.Touchdown(near,false,false) && flagPad.Touchdown(near,false,true),
            "moving glide aim converges on the pad but still requires dry touchdown");
        check(!flagPad.GuideGlide(new(3,1.8f,0),here,air,new Fence(),out _) &&
            !flagPad.GuideGlide(new(7,4,3),here,open,safe,out _),
            "live hazard and lateral drift invalidate an accepted glide");
        flagPad.AbandonGlide();
        check(!flagPad.CanGlide(approach,2000) && !flagPad.Gliding && flagPad.Stage==AirTransfer.Step.Approach,
            "replan the hover approach at most once on this pad");
        var other=new AirTransfer(new(10,0,0),1.5f) {LandAtFlag=true};
        other.ApproachFlag(other.Goal,0);
        check(!other.BeginGlide(new(0,5,0),other.Pad,obstacle,safe,200,out _) && !other.Gliding,
            "blocked body sweep rejects a low slanted approach");
        var normal=new AirTransfer(here,1.5f);
        normal.Candidates([Option(3)],false,here,safe,false);
        check(normal.Next(p=>p,2000) && !normal.CanGlide(approach,2001),
            "ordinary unflagged flight never inherits flag descent");
        var experience=new SpatialExperience();
        experience.Bind(1,2,3,TravelMode.Flight);
        var start=Vector3.UnitY*6;
        var end=start+old;
        var flight=new RouteSession(open,start,end,.7f,TravelMode.Flight,safe,1,experience:experience)
            { Airborne=true };
        for(int i=0;i<20 && flight.Aim==null;i++) flight.Tick(start,safe,50+i*16);
        check(flight.Aim.HasValue,"flight arms before testing motion evidence");
        flight.Tick(start,safe,4000);
        check(experience.Apply(safe,4010).Cost(start,end)>0,
            "real airborne stall feeds the next route's directional experience");
    }
}
