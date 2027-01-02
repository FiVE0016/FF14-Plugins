using System.Numerics;

namespace Sparrow;

// The requested destination never becomes a take-off or landing pad. A pad
// only changes the active leg. Navigation tickets are held by the whole trip.
internal sealed class AirTransfer(Vector3 goal, float radius)
{
    internal enum Step { Direct, WalkOut, Approach, Descend, WalkIn }
    internal readonly Vector3 Goal = goal;
    internal readonly float Radius = radius;
    internal static readonly Vector3 Hover = Vector3.UnitY * 2.2f;
    internal bool LandAtFlag { get; init; }
    // The flag ticket retains the ground destination throughout the flight.
    // Its airborne approach must not be within reach before take-off.
    internal Vector3 FlightGoal => LandAtFlag ? Goal + Hover : Goal;
    internal float FlightRadius => LandAtFlag ? .5f : Radius;
    internal Step Stage;
    internal Vector3 Pad;
    internal long Since;
    internal long? GroundCheckAt;
    internal long WaitingSince { get; set; }
    internal long ProbeAt { get; set; }
    internal bool CheckedDeparture { get; set; }
    internal bool CheckedArrival { get; set; }
    internal int Attempts;
    internal bool Departing;
    internal Vector3 Anchor;
    internal AtlasMesh.Landing[] Options = [];
    private int next;
    private Vector3 glideStart;
    private bool glideAborted;
    internal bool Gliding { get; private set; }


    internal void Candidates(AtlasMesh.Landing[] options, bool departing, Vector3 anchor, IRisk risk, bool safest)
    {
        Anchor = anchor;
        Departing = departing;
        Attempts = next = 0;
        // Keep disconnected floors out of consideration. Only rank the pads
        // already connected by the reverse mesh search.
        float Cost(AtlasMesh.Landing p)
        {
            var threat = departing ? risk.Cost(anchor, p.Point) : risk.Cost(p.Point, anchor);
            return p.Score + MathF.Max(0, threat) * (safest ? 3 : 1);
        }
        Options = options.Where(p => float.IsFinite(Cost(p))).OrderBy(Cost).ToArray();
    }

    internal bool Next(Func<Vector3,Vector3?> verify, long now)
    {
        while (next < Options.Length && Attempts < 3)
        {
            var option = Options[next++];
            if (Vector3.DistanceSquared(option.Point,Anchor) < 1 ||
                verify(option.Point) is not { } p || !(Vector3.DistanceSquared(option.Point,p) <= .6f*.6f))
                continue;
            Pad = p;
            Gliding = glideAborted = false;
            GroundCheckAt = null;
            Stage = Departing ? Step.WalkOut : Step.Approach;
            Since = now;
            Attempts++;
            return true;
        }
        return false;
    }

    internal void ApproachFlag(Vector3 foot, long now)
    {
        // Walk-out options are never valid landing alternatives.
        Options = [];
        Gliding = glideAborted = false;
        GroundCheckAt = null;
        Departing = false;
        Stage = Step.Approach;
        Pad = foot;
        Since = now;
    }

    // Intercept the final approach before flying over the target. At low
    // altitude leave less horizontal distance for the descent, so the mount
    // does not drag along the ground. A steep approach keeps the hover path.
    internal bool CanGlide(Vector3 here,long now)
    {
        if(!LandAtFlag || Stage!=Step.Approach || Departing || glideAborted ||
            GroundCheckAt!=null || now<ProbeAt) return false;
        float height=here.Y-Pad.Y;
        float run=new Vector2(here.X-Pad.X,here.Z-Pad.Z).Length();
        return run is >=2.4f and <=14f && height>=1.4f && height<=run && run<=height*2.4f+.75f;
    }

    internal bool BeginGlide(Vector3 here,Vector3 foot,Terrain terrain,IRisk risk,long now,out Vector3 aim)
    {
        aim=default;
        if(!CanGlide(here,now)) return false;
        ProbeAt=now+120;
        glideStart=here;
        if(!GlideLine(here,foot,terrain,risk,true,out aim)) return false;
        Gliding=true;
        Stage=Step.Descend;
        Since=now;
        return true;
    }

    internal bool GuideGlide(Vector3 here,Vector3 foot,Terrain terrain,IRisk risk,out Vector3 aim)
    {
        aim=default;
        return Gliding && Stage==Step.Descend && GlideLine(here,foot,terrain,risk,false,out aim);
    }

    private bool GlideLine(Vector3 here,Vector3 foot,Terrain terrain,IRisk risk,bool full,out Vector3 aim)
    {
        aim=default;
        if(!(Vector3.DistanceSquared(foot,Pad)<=.45f*.45f)) return false;
        var delta=foot-glideStart;
        var horizontal=new Vector2(delta.X,delta.Z);
        var traveled=new Vector2(here.X-glideStart.X,here.Z-glideStart.Z);
        float run=horizontal.Length();
        if(!(run is >=1.9f and <=14.5f)) return false;
        float progress=Math.Clamp(Vector2.Dot(horizontal,traveled)/(run*run),0,1);
        // Ease into the descent. Follow a moving point a little ahead on
        // the curve instead of halting at a series of intermediate points.
        Vector3 At(float t)
        {
            if(t>=1) return foot;
            var p=glideStart+delta*t;
            p.Y-=delta.Y*.45f*t*(1-t);
            return p;
        }
        if(!(Vector3.DistanceSquared(here,At(progress))<=1.2f*1.2f)) return false;
        float step=2.5f/run;
        var prev=here;
        // Sweep the entire corridor before changing legs. Thereafter recheck
        // the actual next span from the current position on every frame.
        for(float t=progress+step;;t+=step)
        {
            var next=At(t);
            if(!terrain.Clear(prev,next,TravelMode.Flight) || !(risk.Cost(prev,next)<=.001f) ||
                !(terrain.FlightTurnCost(prev,next,foot,.7f)<=.001f)) return false;
            if(prev==here) aim=next;
            if(!full || t>=1) break;
            prev=next;
        }
        // A small negative pitch is only needed for the final touchdown.
        // Keep the actual airborne aim on the checked line until then.
        if(Vector3.DistanceSquared(here,foot)<.35f*.35f) aim=foot-Vector3.UnitY*.18f;
        return true;
    }

    internal void AbandonGlide()
    {
        Gliding=false;
        glideAborted=true;
        Stage=Step.Approach;
    }

    internal bool AtPad(Vector3 here) =>
        MathF.Abs(here.Y-Pad.Y) <= .65f &&
        new Vector2(here.X-Pad.X,here.Z-Pad.Z).LengthSquared() <= 1.2f*1.2f;

    internal bool Touchdown(Vector3 here, bool flying, bool dry) =>
        Stage is Step.Approach or Step.Descend && !flying && dry && AtPad(here);
}
