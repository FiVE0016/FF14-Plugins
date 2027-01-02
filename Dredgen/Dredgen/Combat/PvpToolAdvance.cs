namespace LocalToolkit;

// Policy for the transformed 29406 only. Do not treat the follow-up as
// available until the client actually supplies its own 3152 and button.
internal static class PvpToolAdvance
{
    internal const float GcdWindow = 2.5f;
    internal static bool NearCap(uint charges, float total, float elapsed) =>
        charges == 2 || charges == 1 && total is >= 19 and <= 21 &&
        elapsed >= total / 2 && elapsed < total && total - elapsed <= GcdWindow;

    internal static bool Enabled(bool option, bool automatic, bool allTools, bool combat, uint job,
        uint adjusted, ReadOnlySpan<uint> self) =>
        option && automatic && allTools && combat && job == PvpMachinistPolicy.Job &&
        adjusted == PvpMachinistPolicy.Bio && PvpMachinistPolicy.ReadyTool(adjusted, self);

    internal static bool Ready(uint charges, bool nearCap, ReadOnlySpan<uint> self) =>
        charges is 1 or 2 && (nearCap || self.Contains(3158u) || !self.Contains(2018u) && !self.Contains(3149u));

    // Native targeting, range, LoS and usability are separate requirements.
    internal static bool Remote(float edge, float search) =>
        float.IsFinite(edge) && edge > 12 && edge <= Math.Min(25, search);

    internal static bool SafeForTrade(ReadOnlySpan<uint> target) =>
        !PvpMitigation.IsInvulnerable(target) && !target.Contains(3180u) &&
        !target.Contains(3119u) && !target.Contains(895u) && !target.Contains(394u) &&
        !target.Contains(1420u) && !Reflects(target);

    internal static bool Reflects(ReadOnlySpan<uint> target) =>
        target.Contains(1240u) || target.Contains(3051u) || target.Contains(4316u);

    internal static bool CanTrade(bool enabled, bool nearCap,
        bool analysis, bool focused, bool retreating, int hp, bool wildfire, bool overheated) =>
        enabled && nearCap && !analysis && !focused && !retreating &&
        hp > 50 && !wildfire && !overheated;

    internal static bool Opportunity(bool hasRemote, bool hasClear, bool reflect) =>
        hasRemote && !hasClear && !reflect;

    internal static bool RealGuard(ReadOnlySpan<uint> statuses) =>
        PvpGuardPolicy.Guarded(statuses) && SafeForTrade(statuses);

    internal static bool SaveAnalysis(uint tool, bool fast) =>
        fast && tool == PvpMachinistPolicy.Bio;
}
