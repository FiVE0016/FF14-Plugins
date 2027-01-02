using LocalToolkit;
using static LocalToolkit.PvpSelfHeal;
using static LocalToolkit.PvpSelfHeal.Decision;

internal static class SelfHealTests
{
    internal static void Run(Action<bool, string> check)
    {
        // Replay HP samples with explicit synthetic MP. The historical ZIP had no MP or motion.
        Decision Read(uint hp, bool fight = true, bool moving = true, uint mp = 2000, int limit = 65,
            bool enabled = true, bool early = false) => Decide(enabled, hp, 58500, mp, limit, fight, moving, early);
        check(Read(37400) == Regular && Read(25168) == Urgent, "retreat without a target");
        check(Read(35880, false) == Regular && Read(27810, false) == Urgent, "moving after combat flag drops");
        check(Read(32751, false, false) == Rest && Read(9467, false, false) == Urgent, "rest vs emergency");
        check(Read(26620) == Urgent && Read(20860, true, false) == Urgent, "low HP before manual intervention");
        check(Read(20860, limit: 30) == Healthy && Read(18080, enabled: false) == Disabled,
            "respect the chosen HP threshold and switch");
        check(Read(58500, early:true)==Healthy && Read(0)==Healthy && Read(50000, early:true)==Early,
            "dead, full HP and confirmed advance defense");
        check(Read(38025) == Regular && Read(38026) == Healthy && Read(29250)==Urgent && Read(29251)==Regular,
            "exact thresholds");
        check(Read(1, mp:1999) == Mana && Read(1, mp:2000)==Urgent, "no speculative MP");
        check(Blocked(true,false,false,false,false,true)==null &&
            Blocked(false,false,false,false,false,true)=="收刀暂停" &&
            Blocked(true,true,false,false,false,true)=="咏唱中" &&
            Blocked(true,false,true,false,false,true)=="输入保护" &&
            Blocked(true,false,false,true,false,true)=="技能队列" &&
            Blocked(true,false,false,false,true,true)=="动作锁" &&
            Blocked(true,false,false,false,false,false)=="等待回执", "self-only poll observes action ownership");
        check(Reserve(true,250,0) && Reserve(true,0,.25f) && !Reserve(false,100,.1f) &&
            !Reserve(true,251,0) && !Reserve(true,0,.251f) && !Reserve(true,0,0) &&
            !Reserve(true,1,-1) && !Reserve(true,1,float.NaN), "reserve only a short measured interval");
        check(Effect(4,16000,0,0,true)==16000 && Effect(4,16000,0,0,false)==0 &&
            Effect(4,2,1,0x40,true)==65538 && Effect(4,10,0,0x80,false)==10 && Effect(3,16000,0,0,true)==0,
            "direct and source healing, ignore damage and other targets");
        var ledger=new PvpMatchStats();
        ledger.Submit(1000,PvpAbilityPolicy.Recuperate,8,true);
        check(!ledger.CanProbeHeal(1500) && !ledger.CanProbeHeal(2200), "probe cannot discard a pending cast");
        check(ledger.Receive(new(1200,PvpAbilityPolicy.Recuperate,8, SourceHeal:16000)) &&
            ledger.CanProbeHeal(1300) && ledger.CanRecheckHeal(1800), "only matched confirmation permits retry");
        check(PvpRadarRange.Jobs.Length == 21 && PvpRadarRange.Jobs.ToArray().All(job =>
            PvpTargetPolicy.BasicAttack(job) != 0), "all playable PvP jobs included in the common rotation");
    }
}
