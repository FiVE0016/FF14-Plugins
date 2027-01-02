using LocalToolkit;
using D = LocalToolkit.PvpDancerPolicy;
using T = LocalToolkit.PvpJobTiming;

internal static class JobTimingTests
{
    internal static void Run(Action<bool, string> check)
    {
        check(!D.LimitReady(95, 1, 7) && !D.LimitReady(95, 2, 13) && D.LimitReady(95, 2, 10) &&
              D.LimitReady(90, 1, 4) && D.LimitReady(45, 1, 14), "行列舞近身、多人、救急与远离单人");
        check(!D.LimitReady(90, 0, 1) && !D.LimitReady(0, 3, 1) && !D.LimitReady(20, 1, 15.1f) &&
              !D.LimitReady(100, 2, float.NaN), "行列舞有效范围");
        check(D.Budget(10000, 13070, 7, 7, 1.1f) == 1030 && D.Budget(10000, 13070, 7, 7, .5f) == 500,
            "行列舞以原始诱惑与当前剩余时间较短者为准");
        check(D.Budget(10000, 13070, 7, 8, 1) == 0 && D.Budget(10000, 13070, 0, 0, 1) == 0 &&
              D.Budget(0, 3070, 7, 7, 1) == 0 && D.Budget(10000, 11499, 7, 7, 1) == 0 &&
              D.Budget(10000, 14100, 7, 7, 1) == 0 && D.Budget(10000, 13070, 7, 7, float.NaN) == 0 &&
              D.Budget(10000, 13070, 7, 7, 3) == 0, "无确认、错来源、过期与可能已延长时不追击");
        check(!D.CanLand(29418, 400, 750) && !D.CanLand(29419, 390, 953) &&
              D.CanLand(D.Blade, 400, 0) && D.CanLand(D.Saber, 700, 438) && !D.CanLand(D.Fan, 600, 625),
              "两场实战迟到样本，快速技只在时间足够时参与");
        check(!D.CanLand(D.Saber, 700, 880) && !D.CanLand(29430, 1900, 0) &&
              !D.CanLand(29558, 1900, 0) && !D.CanLand(29470, 1900, 0), "慢样本与非追击按键");
        check(D.CanFollow(90, 70, false, false) && !D.CanFollow(69, 70, false, false) &&
              !D.CanFollow(92, 70, true, false) && !D.CanFollow(90, 70, false, true), "主动撤离和急救优先");
        check(D.PartnerNeedsWaltz(1, 1, 50) && !D.PartnerNeedsWaltz(1, 2, 10) &&
              !D.PartnerNeedsWaltz(1, 1, 51) && !D.PartnerNeedsWaltz(1, 1, 0), "只支援本人存活的低血舞伴");
        var watch = new PvpGuardWatch();
        bool Can(uint[] effects, bool follow = true, bool auto = true, bool relief = true, uint job = 38) =>
            watch.CheckWindow(55, 10000, 800, D.Blade, effects, [], auto, job, 95, out _, relief, follow);
        check(Can([3024]) && !Can([]) && !Can([3024], false) && !Can([3024], auto:false) &&
              !Can([3024], relief:false) && !Can([3024], job:22), "只有舞者自身已确认追击才免等历史交防");
        foreach (uint id in new uint[] { 3054, 3673, 3180, 1301, 1302, 3039, 3119, 1420 })
            check(!Can([3024, id]), $"诱惑不覆盖当前保护 {id}");
        watch.Used(55, 9900, 123);
        check(!Can([3024]), "诱惑不绕过刚收到的防御动作");
        check(T.Shadowbringer(49, []) && !T.Shadowbringer(40, []) && !T.Shadowbringer(80, [3033]) &&
              T.Shadowbringer(25, [3033,3034]) && !T.Shadowbringer(50, [3033,3039]), "暗血不重复付血刷新，暗技免费");
        check(!T.MonkReady(29481, 90, [3170], 0) && T.MonkReady(29481, 90, [], 0) &&
              !T.MonkReady(29483, 90, [3171], 5) && T.MonkReady(29483, 65, [3171], 5) &&
              T.MonkReady(29483, 90, [3171], 1.9f), "武僧保留红莲神髓与金刚蓄伤");
        check(T.SaveDragon(9, 2.4f, 100, false, true) && !T.SaveDragon(3, 2.4f, 100, false, true) &&
              !T.SaveDragon(8, 0, 100, true, true) && !T.SaveDragon(8, 0, 60, false, true) &&
              !T.SaveDragon(8, 0, 100, false, false) && !T.SaveDragon(float.NaN, 0, 99, false, true),
              "有余裕且渡星冲真实可用才保留龙血");
        foreach (uint effect in new uint[]{ 3087,3088,3089,3090 })
        {
            var friendly = effect < 3089;
            check(T.CanSpread(friendly, 5, 5, effect, 12) && !T.CanSpread(!friendly, 5, 5, effect, 12) &&
                  !T.CanSpread(friendly, 5, 6, effect, 12) && !T.CanSpread(friendly, 5, 5, effect, 0),
                  $"展开战术来源与阵营 {effect}");
        }
        check(PvpHealerSupport.Allow(29234, 90, 70, false, 2, 1, 5, [3087], [3088], ownDeployment: true) &&
              !PvpHealerSupport.Allow(29234, 90, 70, false, 2, 1, 5, [], [3087], ownDeployment: false) &&
              !PvpHealerSupport.Allow(29234, 90, 70, false, 1, 1, 5, [], [3087], ownDeployment: true),
              "本人激励可展开，其他学者的鼓舞和无群体需求时不可展开");
        check(!T.Nightfall([3137], [], false, false, true) && T.Nightfall([3137], [], true, false, true) &&
              T.Nightfall([], [], false, false, false) && !T.Nightfall([], [3248], true, true, false) &&
              !T.Nightfall([], [1347], false, true, false), "夜曲保留诗心和打断机会，不沉默活性或已沉默目标");
        check(!T.SpendNecrotize(true,true,false,false,false) && T.SpendNecrotize(true,false,false,false,false) &&
              T.SpendNecrotize(true,true,true,false,false) && T.SpendNecrotize(true,true,false,true,false) &&
              T.SpendNecrotize(true,true,false,false,true), "坏死与毁绝交替，附体、打断、爆发和斩杀例外");
        check(T.MarkFirst(29545, 100, false, 45000, false, false, false) &&
              !T.MarkFirst(29546, 100, false, 24000, false, false, false) &&
              !T.MarkFirst(29546, 100, false, 50000, false, true, false) &&
              !T.MarkFirst(29546, 100, false, 50000, false, false, true) &&
              !T.MarkFirst(29545, 60, false, 50000, false, false, false) &&
              !T.MarkFirst(29549, 100, false, 50000, false, false, false), "钐镰只在合适的爆发前挂令，禁止递归");
        foreach (uint id in new uint[] {29530,29531})
            check(PvpExecution.Lethal(id, 7200, [], 1033) && !PvpExecution.Lethal(id, 7201, [], 1033),
                $"武士多人斩浪保守估值 {id}");
        check(PvpExecution.GuardEstimate(29700, 2000, 55000, [], 1033) == 2700 &&
            PvpGuardPolicy.Skip(true, 29700, 2000, 55000, 0, [3673], [], 1033),
            "移转按三千威力，不误判可穿弱化防御");
    }
}
