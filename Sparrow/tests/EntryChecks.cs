using System.Numerics;
using System.Reflection;
using System.Runtime.Loader;
using Result=JumpEvidence.Result;

namespace Sparrow;

internal static class EntryChecks
{
    private sealed class Pool(float height,bool ceiling=false,bool decorative=false): IProbe
    {
        public bool Support(Vector3 p,float depth,out Vector3? hit,out bool water)
        {
            // A brief steep section separates the walkable lip from open water.
            water=p.X is >=.68f and <17;
            float y=p.X<.32f ? height : p.X<.68f ? height-1.25f :
                p.X>=17 ? 1.26f : p.Y>=.60f ? .60f : decorative ? -99 : 0;
            hit=p.Y>=y && p.Y-depth<=y?p with {Y=y}:null;
            return true;
        }
        public bool Cast(Vector3 p,Vector3 dir,float length,out Vector3? hit)
        {
            hit=ceiling && dir.Y>.9f && p.Y<2 && p.Y+dir.Y*length>2?p:null;
            return true;
        }
    }

    // Two water sheets still exist above and below a sloping submerged bank.
    // Reproduce the two residual foot heights from the observed shallow approach.
    private sealed class Shallows(float deepAt,bool bottomVisible=true): IProbe
    {
        public bool Rail,Missing;
        public bool Support(Vector3 p,float depth,out Vector3? hit,out bool water)
        {
            water=p.X>=.68f;
            float ground=p.X<.32f?.74f:-.6f;
            float bed=p.X<2.25f?.37f:.16f;
            float y=!water?ground:p.Y>=.6f?.60f:0;
            if(water && bottomVisible && p.X<deepAt && p.Y<.6f && p.Y>=bed)
            { water=false; y=bed; }
            hit=p.Y>=y && p.Y-depth<=y ? p with {Y=y} : null;
            return !Missing;
        }
        public bool Cast(Vector3 p,Vector3 dir,float length,out Vector3? hit)
        {
            hit=Rail && p.X<2.2f && p.X+dir.X*length>=2.2f?p:null;
            return !Missing;
        }
    }
    private sealed class NearThreat(float edge): IRisk
    {
        public float Cost(Vector3 from,Vector3 to)=>to.X>edge?1:0;
    }

    private static void CheckShallows(Action<bool,string> check)
    {
        var waterline=new Vector3(0,.74f,0);
        var direction=Vector3.UnitX;
        var probe=new Shallows(3);
        var dry=new Terrain(probe);
        check(dry.EntryLane(waterline,direction,direction,new(),out var target) &&
            target.X>3 && target.X<3.73f,"paired sheets over a shallow bank require a deeper receiving point");
        probe.Rail=true;
        check(!dry.EntryLane(waterline,direction,direction,new(),out _) &&
            !new Terrain(new Shallows(9)).EntryLane(waterline,direction,direction,new(),out _),
            "a rail in the extended lane or an unbounded shallow bank prevents entry");

        var free=ThreatMap.Empty;
        var goal=direction*12;
        RouteSession Approach(Shallows source,out long now)
        {
            var leg=new RouteSession(new Terrain(source),waterline,goal,.5f,TravelMode.Ground,free,0)
                {AllowWaterEntry=true};
            now=300;
            for(int i=0;i<180 && leg.State==Phase.Active && !leg.EnteringWater;i++)
                leg.Tick(waterline,free,now+=16);
            return leg;
        }

        var scene=new Shallows(3,false);
        var route=Approach(scene,out long at);
        check(route.Aim is {Y:0,X:>1 and <2} && route.EnteringWater,"a prechecked swim leg reaches its first guide");
        var first=route.Aim!.Value;
        route.Tick(first with {Y=.37f},free,at+400);
        check(route.Aim is {} a && a.X>first.X+.65f && route.Replans==0 && route.EnteringWater,
            "first shallow guide advances along the checked water route while still standing");
        var second=route.Aim!.Value;
        route.Tick(second with {Y=.16f},free,at+700);
        check(route.Aim is {} b && b.X>second.X+.65f && route.EnteringWater,
            "another partially submerged stride does not claim swimming or arrival");
        var actual=route.Aim!.Value;
        route.Refresh(actual,free,at+760,new WaterSurface(new Terrain(scene),0));
        for(int i=0;i<80 && route.Aim==null;i++) route.Tick(actual,free,at+800+i*16);
        check(!route.EnteringWater && route.Aim is {} ahead && ahead.X>actual.X && route.Goal==goal,
            "observed swimming resumes toward the goal rather than returning to the first shallow guide");
        var bounded=Approach(scene,out long initial);
        var origin=bounded.Aim!.Value;
        for(int i=1;i<=4 && bounded.EnteringWater;i++)
        {
            var current=bounded.Aim!.Value;
            bounded.Tick(current with {Y=.16f},free,initial+i*300);
            if(bounded.Aim is {} moved) check(moved.X-origin.X<=2.161f,"shallow guidance stays within its short budget");
        }
        check(!bounded.EnteringWater && bounded.Aim==null && bounded.Replans==1,
            "continued grounding cannot extend the water approach indefinitely");
        foreach(string cause in new[]{"wall","missing","risk","timeout","forbidden"})
        {
            var hazard=new Shallows(3,false);
            var trial=Approach(hazard,out long time);
            var pad=trial.Aim!.Value;
            hazard.Rail=cause=="wall";
            hazard.Missing=cause=="missing";
            trial.AllowWaterEntry=cause!="forbidden";
            trial.Tick(pad with {Y=.37f},cause=="risk"?new NearThreat(pad.X+.1f):free,time+(cause=="timeout"?4200:400));
            check(!trial.EnteringWater && trial.Aim==null && trial.Replans==1,"stop shallow extension on "+cause);
        }
    }

    internal static void Run(Action<bool,string> check,string[] files)
    {
        CheckShallows(check);
        foreach(float height in new[]{3.07f,4.45f})
        {
            var lip=Vector3.UnitY*height;
            var route=new RouteSession(new Terrain(new Pool(height)),lip,new(20,1.26f,0),1,
                TravelMode.Ground,ThreatMap.Empty,0){AllowWaterEntry=true};
            for(int i=0;i<180 && route.State==Phase.Active && !route.EnteringWater;i++)
                route.Tick(lip,ThreatMap.Empty,330+i*16);
            check(route.EnteringWater && route.Aim is {Y:0,X:>1},$"paired water and exit below {height:F2} m lip");
        }
        var roof=new Terrain(new Pool(3.8f,ceiling:true));
        check(!roof.EntryLane(new(0,3.8f,0),Vector3.UnitX,Vector3.UnitX,new(),out _) &&
              !new Terrain(new Pool(4,decorative:true)).Inlet(new(1,4,0),out _,out bool lone) && lone,
            "overhead obstruction and lone sheet cannot authorize an entry");
        var e=new JumpEvidence();
        check(e.Read(100,false,0,1)==Result.None && e.Read(130,true,1,1)==Result.Confirmed &&
              e.Read(200,true,1,1)==Result.None,"device first, binding next frame, no repeats while held");
        e.Read(225,false,0,0);
        check(e.Read(255,true,4,0)==Result.None && e.Read(294,false,0,4)==Result.Confirmed,
            "game before device matches same gamepad slot after release");
        e.Read(310,false,0,0);
        check(e.Read(360,true,1,2)==Result.None && e.Read(490,false,0,0)==Result.GameOnly,
            "different slots cannot establish a manual jump");
        e.Block();
        check(e.Read(520,true,1,1)==Result.None && e.Read(536,false,0,0)==Result.None &&
            e.Read(560,true,0,0)==Result.None && e.Flush()==Result.GameOnly,
            "focus protection and game-only jump at ticket release");
        // Read only the managed origin matcher from isolated release assemblies.
        // No plugin instance, action manager or game callback is created.
        var contexts=new List<AssemblyLoadContext>();
        try
        {
            foreach(var file in files)
            {
                var context=new AssemblyLoadContext(null,true);
                contexts.Add(context);
                var lib=context.LoadFromAssemblyPath(Path.GetFullPath(file));
                var type=lib.GetType("PluginActionScope",true)!;
                const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
                var match=type.GetMethod("Match",flags)!.CreateDelegate<Func<uint,uint,string?>>();
                var owner=(string)type.GetField("Owner",flags)!.GetValue(null)!;
                using(new PluginActionScope.Submission("Sparrow",5,2))
                {
                    check(match(5,2)=="Sparrow" && match(1,2)==null && match(5,3)==null,
                        owner+" reads only the matching action and type");
                    using(new PluginActionScope.Submission(owner,1,5))
                        check(match(1,5)==owner && match(5,2)==null,owner+" nested send has its own origin");
                    check(match(5,2)=="Sparrow" && Task.Run(()=>match(5,2)).Result==null,
                        owner+" restores outer origin without flowing to a worker");
                }
                check(match(5,2)==null,owner+" immediate next input remains independent");
            }
        }
        finally { foreach(var context in contexts) context.Unload(); }
    }
}
