#if JOURNAL
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// Observations are deliberately independent of active routes. A turn near a
// wall can happen after the last navigation ticket has already been released.
internal sealed class MovementTrace
{
    internal readonly record struct Sample(long Time, Vector3 Position, float Heading, int Input, int Keys,
        bool Crystal, bool Interaction, bool Casting, bool AutoRun, bool Combat,
        bool Pathfinder, bool Sparrow, int Outputs);

    private Sample anchor, last, pending, intervention, released;
    private long intervenedAt, checkAt, releaseAt;
    private Vector2 direction;
    private long followAt, nextSample, nextTurn, nextInput, nextContext;
    private uint zone, avatar;
    private bool initialized;

    internal void Reset()
    {
        initialized=false;
        releaseAt=checkAt=0;
        direction=default;
        followAt=nextSample=nextTurn=nextInput=nextContext=0;
    }

    internal void Update(IClientState client, IObjectTable objects, ITargetManager targets,
        ICondition flags, NavigationManager? navigation)
    {
        long now=Environment.TickCount64;
        if (!JourneyJournal.Enabled || !client.IsLoggedIn || flags[ConditionFlag.BetweenAreas] ||
            flags[ConditionFlag.BetweenAreas51] || flags[ConditionFlag.LoggingOut])
        { Reset();return; }
        if(now<nextSample) return;
        if(objects.LocalPlayer is not { IsDead:false } me || client.TerritoryType==0)
        { Reset();return; }
        // No name, actor ID, key text or chat content is persisted.
        var (input,keys,run)=QuickWorldVisit.ReadMovement();
        var nav=navigation?.Snapshot??default;
        var sample=new Sample(now,me.Position,me.Rotation,input,keys,
            targets.Target?.ObjectKind==ObjectKind.Aetheryte,
            flags[ConditionFlag.OccupiedInEvent] || flags[ConditionFlag.OccupiedInQuestEvent] ||
            flags[ConditionFlag.Occupied] || flags[ConditionFlag.OccupiedInCutSceneEvent],
            flags[ConditionFlag.Casting] || me.IsCasting,run,flags[ConditionFlag.InCombat] || client.IsPvP,
            nav.Pathfinder.Active,nav.Sparrow.Active,JourneyJournal.RecentOutputs(now));
        Record(sample,client.TerritoryType,me.EntityId);
        nextSample=now+(sample.Combat?100:50);
    }

    internal static float Turn(float before,float after) =>
        MathF.IEEERemainder(after-before,MathF.Tau)*180/MathF.PI;

    internal static bool Reversed(Vector2 before,Vector2 after) =>
        before.LengthSquared()>=.01f && after.LengthSquared()>=.01f &&
        Vector2.Dot(before,after)<-.65f*MathF.Sqrt(before.LengthSquared()*after.LengthSquared());

    internal void Record(Sample current,uint territory,uint self)
    {
        var now=current.Time;
        if (!float.IsFinite(current.Position.LengthSquared()) || !float.IsFinite(current.Heading))
        { Reset();return; }
        if (!initialized || zone!=territory || avatar!=self || now-last.Time is <=0 or >450 ||
            Vector3.DistanceSquared(current.Position,last.Position)>144)
        {
            Reset();
            initialized=true;zone=territory;avatar=self;
            anchor=last=current;
            return;
        }
        Vector2 step=new(current.Position.X-last.Position.X,current.Position.Z-last.Position.Z);
        bool reverse=Reversed(direction,step);
        bool turn=MathF.Abs(Turn(anchor.Heading,current.Heading))>=65;
        // Entering chat or changing window focus is not a movement input.
        // Keep a real key-up even when an intermediate strafe was just logged.
        bool keyUp=last.Keys!=0 && current.Keys==0 && current.Input==0;
        bool inputs=(last.Keys!=current.Keys || last.Input!=current.Input || last.AutoRun!=current.AutoRun) &&
            (last.Input>0 || current.Input>0 || last.AutoRun || current.AutoRun);
        bool context=last.Interaction!=current.Interaction || last.Casting!=current.Casting ||
            last.Crystal!=current.Crystal || last.Pathfinder!=current.Pathfinder || last.Sparrow!=current.Sparrow;
        var interventionStamp=JourneyJournal.LastIntervention;
        if(interventionStamp!=intervenedAt && now-interventionStamp is >=0 and <=200 && interventionStamp>0)
        {
            intervenedAt=interventionStamp;
            intervention=last;
            checkAt=now+350;
        }
        if(checkAt!=0 && now>=checkAt)
        {
            Write("拦截后复核",intervention,current);
            checkAt=0;
        }
        if(releaseAt!=0 && (current.Input!=0 || current.AutoRun)) releaseAt=0;
        if(releaseAt!=0 && now>=releaseAt)
        {
            float after=Vector3.DistanceSquared(current.Position,released.Position);
            if(after>=.25f || MathF.Abs(Turn(released.Heading,current.Heading))>=35)
                Write("松键后仍有移动或转向",released,current);
            releaseAt=0;
        }
        if(keyUp && !current.AutoRun && !current.Combat)
        {
            released=current;
            releaseAt=now+350;
        }
        if(followAt!=0 && now>=followAt)
        {
            Write("转向后复核",pending,current);
            followAt=0;
        }
        if ((reverse || turn) && now>=nextTurn)
        {
            Write(reverse?"反向位移":"朝向变化",reverse?last:anchor,current);
            pending=current;
            followAt=now+350;
            nextTurn=now+(current.Combat?2000:750);
        }
        else if(context && now>=nextContext)
        {
            Write("交互或导航变化",last,current);
            nextContext=now+(current.Combat?3000:250);
        }
        else if(inputs && (now>=nextInput || keyUp && !current.Combat))
        {
            Write(keyUp?"松开方向键":"输入变化",last,current);
            nextInput=now+(current.Combat?2000:160);
        }
        if(step.LengthSquared()>=.01f) direction=step;
        if(turn || now-anchor.Time>=220)
        {
            if(Vector3.DistanceSquared(anchor.Position,current.Position)<.01f) direction=default;
            anchor=current;
        }
        last=current;
    }

    private static string Input(Sample v)
    {
        if(v.Input<0) return "未核实";
        if(v.Keys!=0) return "设备与游戏一致·"+Directions(v.Keys);
        return v.Input==0?"无方向信号":"游戏信号·"+Directions(v.Input);
    }

    private static string Directions(int bits) =>
        ((bits&1)!=0?"前":"")+((bits&2)!=0?"后":"")+((bits&4)!=0?"左":"")+((bits&8)!=0?"右":"")+
        ((bits&16)!=0?"左移":"")+((bits&32)!=0?"右移":"")+((bits&64)!=0?"双键":"")+((bits&128)!=0?"摇杆":"");

    private static string Context(Sample v)
    {
        var text=(v.Crystal?"选中水晶 ":"")+(v.Interaction?"交互 ":"")+(v.Casting?"读条 ":"")+
            (v.AutoRun?"自动跑步 ":"")+(v.Combat?"战斗区域或战斗中 ":"")+
            (v.Pathfinder?"探路者有行程 ":"")+(v.Sparrow?"SPARROW 有行程 ":"");
        return text.Length==0?"常规":text.TrimEnd();
    }

    private void Write(string action,Sample a,Sample b)
    {
        var delta=b.Position-a.Position;
        var first=Context(a);var second=Context(b);
        string state=first==second?second:first+" → "+second;
        var evidence=(b.Outputs&8)!=0?" · 近 180 毫秒 SPARROW 写过轴":"";
        string detail=$"{b.Time-a.Time} 毫秒 · 朝向 {a.Heading*180/MathF.PI:F0}°→{b.Heading*180/MathF.PI:F0}°，转 {Turn(a.Heading,b.Heading):+0;-0;0}° · "+
            $"平移 {new Vector2(delta.X,delta.Z).Length():F2} 米，升降 {delta.Y:+0.00;-0.00;0} 米 · "+
            $"X/Z {a.Position.X:F1}/{a.Position.Z:F1}→{b.Position.X:F1}/{b.Position.Z:F1} · "+
            $"{Input(a)} → {Input(b)} · {state}{evidence}";
        // Only label the input event. Observing an axis or a nearby route
        // does not establish the source of a subsequent change in position.
        string source=action=="松开方向键" || action=="输入变化" && b.Keys!=0?"玩家输入":"来源未明";
        JourneyJournal.Motion(action,detail,source:source,zone:zone,here:b.Position);
    }
}
#endif
