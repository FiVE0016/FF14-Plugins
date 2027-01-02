namespace LocalToolkit;

internal static class PvpSagePolicy
{
    internal const uint Job = 40, PveKardia = 24285, PveEsuna = 7568;
    internal const uint Dosis = 29256, EukrasianDosis = 29257, Eukrasia = 29258, Phlegma = 29259,
        Pneuma = 29260, Toxikon = 29262, ToxikonII = 29263, Kardia = 29264, Psyche = 41658;
    internal const uint EukrasiaBuff = 3107, DosisDot = 3108, Barrier = 3109,
        ToxikonDebuff = 3113, Addersting = 3115, Kardion = 2872;

    internal static uint Parent(uint id) => id switch
    {
        EukrasianDosis => Dosis, ToxikonII => Toxikon, Psyche => Phlegma, _ => id
    };

    internal static bool Allowed(uint id, bool abilities, bool eukrasia, bool toxikon,
        bool phlegma, bool pneuma, bool kardia) => id switch
    {
        Eukrasia or EukrasianDosis => eukrasia,
        Toxikon or ToxikonII => abilities && toxikon,
        Phlegma or Psyche => phlegma,
        Pneuma => pneuma,
        Kardia => abilities && kardia,
        _ => true
    };

    internal const uint KardiaBuff = 2871;
    internal const int KardiaRecastMs = 1000; // CN 29264, Recast100ms = 10.
    internal enum Link { None, Mine, Other, Unknown }
    internal readonly record struct Recipient(ulong Id, int Hp, bool Self, bool Party, bool Ready,
        bool Selected, Link Mark);

    internal static Link Source(uint actor, uint source) =>
        source is 0 or 0xE0000000 or uint.MaxValue ? Link.Unknown : actor == source ? Link.Mine : Link.Other;

    // 2871 only says that a link exists. Its recipient is identified by this
    // caster's permanent 2872, not by its remaining time or another Sage's link.
    internal static Recipient SelectLink(ReadOnlySpan<Recipient> members, bool hasLink, bool fight, bool duel,
        long sinceUseMs)
    {
        if (!fight || sinceUseMs < KardiaRecastMs) return default;
        Recipient current = default, best = default;
        foreach (var x in members)
        {
            if (x.Id is 0 or 0xE0000000 || x.Hp is < 1 or > 100 || !x.Self && (!x.Party || duel)) continue;
            if (x.Mark == Link.Mine)
            {
                current = x;
                if (x.Selected && x.Ready && x.Hp < 100) return default;
                continue;
            }
            if (!x.Ready || x.Mark != Link.None || x.Hp == 100 && !duel) continue;
            if (best.Id == 0 || (x.Selected != best.Selected ? x.Selected :
                x.Hp < best.Hp || x.Hp == best.Hp && best.Self && !x.Self))
                best = x;
        }
        if (best.Id == 0) return default;
        if (current.Id == 0)
        {
            // An existing recipient may be outside the object table. Never
            // reclaim that link on a healthy self merely because it isn't seen.
            return hasLink && !best.Selected && best.Hp > 90 ? default : best;
        }
        if (best.Selected || !current.Ready) return best;
        var delta = current.Hp - best.Hp;
        // Treat near ties as stable. Rescue and large health drops can switch
        // as soon as the game's one-second recast ends.
        var urgent = best.Hp <= 35;
        if (delta < (urgent ? 3 : 8)) return default;
        return urgent || delta >= 25 || sinceUseMs >= 2200 ? best : default;
    }

    // Do not refresh our 12s DoT early just to fill a GCD. A broken shield
    // can justify another charge if the linked player is still under pressure.
    internal static bool Prepare(float ownDot, bool needsBarrier) => ownDot <= 2.5f || needsBarrier;
    internal static bool SpendToxikon(float ownDebuff, bool lethal) => lethal || ownDebuff <= 1.0f;

    // Avoid starting either hard cast on a single still sample mid-stride.
    // The first stationary check of a session does not have to wait.
    internal static bool Stable(long now, long movedAt) =>
        movedAt == 0 || now < movedAt || now - movedAt >= 120;

    internal readonly record struct Window(float Gcd, float EukrasiaLeft, float ComboLeft,
        float StingLeft, uint? Charges, bool Burst, bool Pressure);

    // Use only actual button transformations. Never fabricate a follow-up from
    // the buff alone, even when its status arrives before the hotbar update.
    internal static int Order(Span<uint> result, Window w, uint dosis, uint phlegma, uint toxikon,
        bool prepare, bool pneuma)
    {
        var n = 0;
        var gcd = w.Gcd <= 0;
        var weave = gcd || PvpAbilityPolicy.Weave(w.Gcd);
        var sting = toxikon == ToxikonII;
        var psyche = phlegma == Psyche;
        var dot = dosis == EukrasianDosis;
        // An ability animation must not cost the final usable GCD of a
        // shorter-lived follow-up. Keep the ability as a fallback this tick.
        var spellFirst = gcd && (psyche && w.ComboLeft is > 0 and <= .85f && w.ComboLeft < w.StingLeft ||
            dot && w.EukrasiaLeft is > 0 and <= .85f && w.EukrasiaLeft < w.StingLeft);
        if (sting && !spellFirst && (weave || w.StingLeft is > 0 and <= .85f)) result[n++] = ToxikonII;
        if (gcd)
        {
            var dotFirst = dot && (!psyche || w.EukrasiaLeft is > 0 and <= 2.5f &&
                (w.ComboLeft <= 0 || w.EukrasiaLeft < w.ComboLeft));
            if (dotFirst) result[n++] = EukrasianDosis;
            if (psyche) result[n++] = Psyche;
            if (dot && !dotFirst) result[n++] = EukrasianDosis;
            if (sting && spellFirst) result[n++] = ToxikonII;
        }
        // Use spare stacks or an exposed target before untransformed attacks.
        // The caller checks the selected recipient's own debuff before use.
        var normal = toxikon == Toxikon && weave && w.StingLeft <= 0;
        var early = normal && (w.Charges >= 2 || w.Burst);
        if (early) result[n++] = Toxikon;
        if (gcd)
        {
            if (pneuma && w.Pressure) result[n++] = Pneuma;
            if (phlegma == Phlegma) result[n++] = Phlegma;
            if (pneuma && !w.Pressure) result[n++] = Pneuma;
            if (dosis == Dosis && w.EukrasiaLeft <= 0)
            {
                if (prepare) result[n++] = Eukrasia;
                result[n++] = Dosis;
            }
        }
        if (normal && !early) result[n++] = Toxikon;
        return n;
    }

    internal static bool Active(bool fight, bool automatic, uint job) => fight && automatic && job == Job;
    internal static bool PveUtility(uint id) => id is PveKardia or PveEsuna;

    // Sample once per blocked spell per match. No stack, character or target
    // data is logged. A missing frame says nothing about the caller.
    internal static string InputOrigin(uint id)
    {
        try
        {
            var helper = id == PveKardia ? "UpdateKardiaTarget" : "CleanseParty";
            foreach (var frame in new System.Diagnostics.StackTrace(false).GetFrames())
            {
                var method = frame.GetMethod();
                if (method?.Name == helper &&
                    method.DeclaringType?.FullName == "WrathCombo.AutoRotation.AutoRotationController" &&
                    method.Module.Assembly.GetName().Name == "WrathCombo")
                    return $"检测到 WrathCombo 自动辅助 {helper}";
            }
        }
        catch (Exception) { /* Diagnostics must not change the input decision. */ }
        return "来源未判定";
    }
}
