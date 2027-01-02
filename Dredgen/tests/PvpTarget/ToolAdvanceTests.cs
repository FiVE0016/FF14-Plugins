using LocalToolkit;
using Tools = LocalToolkit.PvpToolAdvance;
using Mch = LocalToolkit.PvpMachinistPolicy;

internal static class ToolAdvanceTests
{
    internal static void Run(Action<bool, string> check)
    {
        static bool Enabled(bool enabled = true, bool auto = true, bool all = true,
            bool combat = true, uint job = 31, uint adjusted = 29406, uint status = 3151) =>
            Tools.Enabled(enabled, auto, all, combat, job, adjusted, [status]);

        check(Enabled() && !Enabled(false) && !Enabled(auto: false) && !Enabled(all: false) &&
            !Enabled(combat: false) && !Enabled(job: 33) && !Enabled(adjusted: Mch.Drill) &&
            !Enabled(status: 3152), "automatic MCH Bio requires both stage and native transformation");
        check(Tools.NearCap(2, 0, 0) && Tools.NearCap(1, 20, 17.5f) &&
            !Tools.NearCap(1, 20, 17.49f) && !Tools.NearCap(0, 20, 19) &&
            !Tools.NearCap(1, 10, 9) && !Tools.NearCap(1, 20, 20) &&
            !Tools.NearCap(1, 20, float.NaN), "two charges or one within a GCD of cap");
        check(!Tools.Remote(12, 25) && Tools.Remote(12.01f, 25) && Tools.Remote(25, 30) &&
            !Tools.Remote(25.01f, 30) && !Tools.Remote(24, 23) && !Tools.Remote(float.NaN, 25),
            "an offset may narrow but never extend Anchor range");
        check(Tools.Opportunity(true, false, false) && !Tools.Opportunity(false, false, false) &&
            !Tools.Opportunity(true, true, false) && !Tools.Opportunity(true, false, true),
            "requires a distant opportunity with no open local target or counter");
        check(Tools.RealGuard([3054]) && Tools.RealGuard([3673]) && !Tools.RealGuard([]) &&
            !Tools.RealGuard([3152]) && PvpGuardPolicy.Skip(true, Mch.Bio, 50000, 50000, 0, [3054], [], 431),
            "real Guard exception stays outside ordinary/manual Guard checks");
        foreach (uint protection in new uint[] { 1301, 1302, 3039, 3180, 3119, 895, 394, 1420, 1240, 3051, 4316 })
            check(!Tools.RealGuard([3054, protection]) && !Tools.SafeForTrade([protection]),
                $"no exchange for protected or countering enemy {protection}");
        static bool Trade(bool enabled = true, bool cap = true, bool analysis = false, bool focused = false,
            bool retreat = false, int hp = 51, bool wildfire = false, bool heat = false) =>
            Tools.CanTrade(enabled, cap, analysis, focused, retreat, hp, wildfire, heat);
        check(Trade() && !Trade(false) && !Trade(cap: false) && !Trade(analysis: true) &&
            !Trade(focused: true) && !Trade(retreat: true) && !Trade(hp: 50) &&
            !Trade(wildfire: true) && !Trade(heat: true), "do not force trades during danger or burst");
        check(Tools.SaveAnalysis(Mch.Bio, true) && !Tools.SaveAnalysis(Mch.Bio, false) &&
            !Tools.SaveAnalysis(Mch.Anchor, true) && !Tools.SaveAnalysis(Mch.Drill, true) &&
            !Tools.SaveAnalysis(Mch.Saw, true), "reserve even a second Analysis charge while cycling Bio");
        check(Tools.Ready(1, false, [3151]) && Tools.Ready(1, false, [3151, 3158]) &&
            !Tools.Ready(0, false, [3151, 3158]) && !Tools.Ready(3, false, [3151]) &&
            !Tools.Ready(1, false, [3151, 3149]) && !Tools.Ready(1, false, [3151, 2018]) &&
            Tools.Ready(2, true, [3151, 3149]), "take a brief nearby opportunity without preempting a burst");
        check(Tools.Enabled(true, true, true, true, Mch.Job, Mch.Bio, [3150, 3151]) &&
            !Tools.Enabled(true, true, true, true, Mch.Job, Mch.Anchor, [3151, 3152]),
            "overlapping statuses still require the native Bio button");
    }
}
