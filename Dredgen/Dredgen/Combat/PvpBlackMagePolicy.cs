namespace LocalToolkit;

// CN PvP Black Mage. Rank the actual replacements, never advance a local
// combo on submission. Moving, a cancelled cast or a manual spell can change
// both elemental buttons between two decisions.
internal static class PvpBlackMagePolicy
{
    internal const uint Job = 25, Fire = 29649, Blizzard = 29653, Flare = 29651, Freeze = 29655,
        Burst = 29657, Xenoglossy = 29658, Manipulation = 29660, Resonance = 29662, Paradox = 29663,
        Weave = 41475, FireWreath = 41476, IceWreath = 41478, FlareStar = 41480, FrostStar = 41481,
        Lethargy = 41510;

    internal static uint Parent(uint id) => id switch
    {
        30896 or 29650 or 41473 or Flare => Fire,
        30897 or 29654 or 41474 or Freeze => Blizzard,
        FireWreath or IceWreath => Weave,
        FlareStar or FrostStar => Resonance,
        _ => id,
    };

    internal static bool PracticeRecommendation(uint id) => id is
        FireWreath or IceWreath or Burst or Xenoglossy or Paradox or Lethargy or FlareStar or FrostStar ||
        Parent(id) is Fire or Blizzard;

    internal readonly record struct Window(bool Moving, bool Close, bool Pressure, bool Focus, int Hp,
        uint? Charges, float Gcd, bool Abilities, uint PracticeRecommendation = 0,
        PvpBlackMageTactics.Plan Tactics = default);

    // A distant selected target should not disable a shield against a nearby
    // attacker. Outside pressure, keep spending GCDs on the selected enemy.
    internal static bool UseBurst(bool selected, bool selectedInCircle, bool nearby, bool pressure) =>
        selected && selectedInCircle || nearby && (!selected || pressure);

    internal static bool Heal(int hp, uint? charges) => hp is > 0 and < 50 && charges != 0;

    // Xenoglossy needs a damaging hit before it can heal. Prefer a ready
    // close-range barrier under focus; never trade away the last charge at
    // healthy HP when MP cannot cover both Purify and Recuperate.
    internal static bool SaveLastDrain(bool focused, int hp, uint mp, uint? charges) =>
        focused && hp > 65 && mp < 4000 && charges == 1;

    internal static (uint First, uint Second) RecoveryOrder(bool focused, bool limitWindow,
        bool close, bool shielded, int hp, uint mp, uint? charges)
    {
        var emergency = focused && hp is > 0 and <= 75;
        if (!emergency && !limitWindow) return default;
        var shield = close && (!emergency || !shielded) ? Burst : 0;
        var drain = Heal(hp, charges) || emergency && hp <= 65 && mp < 2000 && charges >= 2 ? Xenoglossy : 0;
        return emergency ? (shield, drain) : (drain, shield);
    }

    // At most eight real buttons. Cooldowns, targetability and actual radius
    // are rechecked by the caller. A held charge can still win an execution.
    internal static int Order(Span<uint> result, ReadOnlySpan<uint> self, Window w,
        uint fire, uint ice, uint wreath)
    {
        if (w.Hp is <= 0 or > 100 || !float.IsFinite(w.Gcd) || w.Gcd < 0) return 0;
        var n = 0;
        var hot = self.Contains(3212u) || self.Contains(3213u) || self.Contains(3381u);
        var cold = self.Contains(3214u) || self.Contains(3215u) || self.Contains(3382u);
        var element = hot != cold;
        var resonance = self.Contains(3222u);
        var practice = w.PracticeRecommendation != 0;
        if (practice && !PracticeRecommendation(w.PracticeRecommendation)) return 0;
        var canWeave = w.Gcd == 0 || PvpAbilityPolicy.Weave(w.Gcd);
        var tactics = w.Tactics;
        var heal = Heal(w.Hp, w.Charges) || tactics.Drain == PvpBlackMageTactics.Drain.Recover;
        if (w.Gcd == 0 && heal) result[n++] = Xenoglossy;
        if (w.Gcd == 0 && w.Close && w.Pressure) result[n++] = Burst;
        if (canWeave && (w.Abilities || w.PracticeRecommendation == wreath) &&
            element && !self.Contains(4315u) && !self.Contains(4316u))
        {
            if (hot && wreath == FireWreath && tactics.Reason != PvpBlackMageTactics.Choice.Pressure &&
                (!w.Moving || self.Contains(3223u)))
                result[n++] = FireWreath;
            if (cold && wreath == IceWreath && (w.Moving || w.Pressure || tactics.Ice && !tactics.Finish))
                result[n++] = IceWreath;
        }
        if (canWeave && (w.PracticeRecommendation == Lethargy ||
            w.Abilities && (w.Pressure || w.Focus || element && (w.Gcd > 0 || practice))))
            result[n++] = Lethargy;
        if (w.Gcd > 0) return n;

        // A manually started limit may supply a star to the single-target
        // preset. Never spend the bar or infer a star from the stance alone.
        if (practice && self.Contains(4317u) && element &&
            (hot && !w.Moving && w.PracticeRecommendation == FlareStar ||
             cold && w.PracticeRecommendation == FrostStar))
            result[n++] = w.PracticeRecommendation;

        // Spend the crystal before an endless sequence of elemental changes.
        if (!resonance && element && self.Contains(3223u) && !self.Contains(3381u) && !self.Contains(3382u))
            result[n++] = Paradox;
        if (w.Close && !w.Pressure) result[n++] = Burst;
        var spend = !heal && w.Charges != 0 && !tactics.Finish &&
            (tactics.Drain == PvpBlackMageTactics.Drain.Spend && (element || w.Focus) ||
             tactics.Drain == PvpBlackMageTactics.Drain.Normal && (w.Focus ||
                element && (w.Charges is null or >= 2 || self.Contains(4315u))));
        if (spend) result[n++] = Xenoglossy;

        // The game supplies both adjusted buttons. Ice is instant while
        // moving, returning to Fire when stationary must also work from Ice III.
        var iceReady = Parent(ice) == Blizzard && (ice == Freeze) == resonance;
        if (iceReady && tactics.Ice) result[n++] = ice;
        if (!w.Moving && Parent(fire) == Fire && (fire == Flare) == resonance)
            result[n++] = fire;
        if (iceReady && !tactics.Ice)
            result[n++] = ice;
        if (!heal && !spend && w.Charges != 0) result[n++] = Xenoglossy;
        return n;
    }
}
