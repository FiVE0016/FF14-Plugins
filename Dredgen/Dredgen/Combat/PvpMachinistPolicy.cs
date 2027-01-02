using System.Numerics;

namespace LocalToolkit;

internal static class PvpMachinistPolicy
{
    internal const uint Job = 31, Basic = 29402, Blazing = 41468, Scatter = 29404, Drill = 29405,
        Bio = 29406, Anchor = 29407, Saw = 29408, Wildfire = 29409, Turret = 29412, Analysis = 29414,
        Spite = 29415, FullMetal = 41469, Detonate = 41470;

    // No effect IDs, old Heat Blast or pet-only Aether Mortar.
    internal static bool PlayerSkill(uint id) => id is Basic or Blazing or Scatter or Drill or Bio or
        Anchor or Saw or Wildfire or Turret or Analysis or Spite or FullMetal or Detonate;

    internal static bool FullMode(bool rotation, uint job, bool enabled) => rotation && job == Job && enabled;

    // A failed repeat of a Wrath button can arrive as the original virtual
    // button or as the resolved weaponskill, depending on hook order.
    internal static bool DeferInput(uint job, uint button, bool soft, ulong visible, ulong target) =>
        job == Job && !soft && (target is 0 or 0xE0000000 || target == visible) &&
        button is PvpTargetPolicy.SingleTarget or Basic or Blazing or Drill or Bio or Anchor or Saw or FullMetal;

    // If A recommends Drill, Drill can prefer a guarded B, whose Wrath
    // recommendation is Basic and ranks A first again. Revalidate the
    // original A/Drill pair instead of transferring B's choice to A.
    internal static bool RestoreFirst(uint job, ulong first, uint action, ulong second, ulong reranked) =>
        job == Job && first is not (0 or 0xE0000000) && first == reranked && second != first &&
        action is Basic or Blazing or Drill or Bio or Anchor or Saw or FullMetal or Wildfire;

    internal static bool CanFinish(double effectiveHp) => effectiveHp is > 0 and <= 40000;

    internal static bool ShouldDetonate(float seconds) => seconds is > 0 and <= 1.4f;

    // A zero-stack mark can still acquire stacks on the last flight. Let
    // it expire naturally instead of spending an action on an empty blast.
    internal static bool UsefulDetonation(int stacks, float seconds) =>
        stacks is >= 1 and <= 3 && ShouldDetonate(seconds);

    // Horizontal edge speed includes both participants. Ignore gaps,
    // teleports and small jitter. Never use this to cancel a cast.
    internal static float RifleSpeed(float edge, float previous, long elapsed)
    {
        if (elapsed is < 200 or > 950 || !float.IsFinite(edge) || !float.IsFinite(previous))
            return 0;
        var speed = (edge - previous) * 1000 / elapsed;
        return Math.Abs(speed) is >= 1f and <= 18f ? speed : 0;
    }

    // Cancellations in #3913, #3922 and #4021 started well inside the
    // 24m band. Prefer a safer candidate for the ~0.94s server check.
    internal static bool RifleRisk(float edge, float speed) =>
        edge >= 16 && speed > 0 && edge + .94f * speed > 25.5f;

    // Wildfire has no direct hit. At the very edge wait for a safer
    // opening unless closing rapidly. Keep ordinary attacks available.
    internal static bool PoorOpening(float edge, float speed) =>
        edge >= 24.75f && speed > -4f || edge >= 20 && speed > 0 && edge + speed > 27;

    internal static bool CanBuild(uint action) =>
        action is Basic or Blazing or Drill or Bio or Anchor or Saw or FullMetal;

    internal static int RiflePriority(uint action, bool leaving, bool ownMark,
        float remaining, int stacks, int typical)
    {
        if (leaving && action == Basic) return -1;
        if (!ownMark || !CanBuild(action) || stacks is < 0 or >= 4 || !float.IsFinite(remaining)) return 0;
        var delay = typical is > 0 and <= 3500 ? typical : action switch
        {
            Basic => 1550, Blazing => 1000, Bio => 800, Saw => 1050, FullMetal => 1150,
            _ => 1300
        };
        return remaining * 1000 >= delay + 60 ? 1 : 0;
    }

    // Only demote a target near the cast boundary if the relative distance
    // is growing. The sole in-range enemy is still a valid fallback.
    internal static bool LeavingRange(float edge, float previousEdge, long elapsed) =>
        edge >= 24 && elapsed is >= 250 and <= 1200 && float.IsFinite(previousEdge) &&
        edge - previousEdge > .001f * elapsed && edge + (edge - previousEdge) * 900 / elapsed > 25;

    internal static bool TurretReach(Vector3 origin, Vector3 position) =>
        Vector3.DistanceSquared(origin, position) <= 25 * 25;

    internal static bool TurretWindow(float gcd) => gcd == 0 || PvpAbilityPolicy.Weave(gcd);

    // CN Blast Charge has NeedToFaceTarget=false. A 565 on that row
    // cannot establish whether a different, directional attack can turn.
    internal static uint AlternateProbe(uint failure, uint adjustedBasic) =>
        adjustedBasic == Blazing ? Blazing : failure == 565 && adjustedBasic == Basic ? FullMetal : 0;

    // 121 PvP requests in eight CN replays. Status 3158 appeared after
    // 759–919 ms. Never delay a ready weaponskill to fit Analysis.
    internal static bool AnalysisWindow(float gcd, uint adjusted, ReadOnlySpan<uint> statuses) =>
        gcd is >= 1f and <= 2.5f && !statuses.Contains(3158u) && ReadyTool(adjusted, statuses);

    // All four tools share two charges. The native total is time to both
    // charges. At zero charges only the first half must finish by next GCD.
    internal static bool ToolReadyByGcd(uint charges, float total, float elapsed, float gcd) =>
        charges is 1 or 2 || charges == 0 && total is >= 19f and <= 21f &&
        elapsed >= 0 && elapsed < total * .5f && total * .5f - elapsed + .05f <= gcd;

    // A positive search offset can find a distant opponent for a later
    // shot. It cannot extend the actual tool range for a buff decision.
    internal static bool AnalysisTarget(float edge, int nativeRange, uint status) =>
        status == 0 && edge >= 0 && edge <= nativeRange;

    // Do not spend a weave on a 12y tool already moving out of range.
    internal static bool BioInReach(float edge, float speed, float gcd) =>
        edge is >= 0 and <= 12 && gcd is >= 0 and <= 2.5f &&
        float.IsFinite(speed) && edge + Math.Max(0, speed) * gcd <= 12;

    internal static uint BoostedTool(ReadOnlySpan<uint> statuses, ReadOnlySpan<uint> actions)
    {
        if (!statuses.Contains(3158u)) return 0;
        // Native transformations and status removals can arrive one frame apart.
        foreach (var id in actions)
            if (ReadyTool(id, statuses)) return id;
        return 0;
    }

    internal static bool ReadyTool(uint id, ReadOnlySpan<uint> statuses) => id switch
    {
        Drill => statuses.Contains(3150u),
        Bio => statuses.Contains(3151u),
        Anchor => statuses.Contains(3152u),
        Saw => statuses.Contains(3153u),
        _ => false,
    };

    internal static uint Tool(ReadOnlySpan<uint> statuses)
    {
        if (statuses.Contains(3150u)) return Drill;
        if (statuses.Contains(3151u)) return Bio;
        if (statuses.Contains(3152u)) return Anchor;
        if (statuses.Contains(3153u)) return Saw;
        return 0;
    }
}
