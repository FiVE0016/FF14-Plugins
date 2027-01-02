namespace LocalToolkit;

// CN PvP NIN. These are resolved action IDs, never the virtual combo ID.
// The client owns the current combo, the mudra window and all six lockouts.
internal static class PvpNinjaPolicy
{
    internal const uint Job = 30;
    internal const uint Spinning = 29500, Gust = 29501, Aeolian = 29502, Assassinate = 29503,
        Katon = 29504, Shuriken = 29505, Hyosho = 29506, Mudra = 29507, Meisui = 29508,
        Raiju = 29510, Bunshin = 29511, Huton = 29512, Shukuchi = 29513, Doton = 29514,
        Fleeting = 29707, Dokumori = 41451, Zesho = 41452;
    internal const uint Hidden = 1316, ThreeMudra = 1317, KatonDot = 3184, HutonShield = 3186,
        DotonField = 3187, FleetingReady = 3211, ZeshoReady = 4305;
    internal const int EarthRadius = 5, FireRadius = 8;
    internal readonly record struct Buttons(uint Combo, uint Throw, uint Signs, uint Venom, uint Shadow, uint Ground);
    internal readonly record struct Window(int Hp, bool Focused, bool InMelee, bool InReach, bool Abilities,
        bool Dash, bool CanWeave, uint? Charges, bool Alternate = false);

    internal static uint Lockout(uint action) => action switch
    {
        Katon => 3193, Hyosho => 3194, Raiju => 3195, Huton => 3196, Doton => 3197, Meisui => 3198,
        _ => 0,
    };

    internal static bool ComboAction(uint id) => id is Spinning or Gust or Aeolian or Assassinate or
        Raiju or Fleeting or Zesho;

    internal static uint Button(uint action) => action switch
    {
        Katon or Dokumori => Dokumori,
        Hyosho or Shuriken => Shuriken,
        Huton or Bunshin => Bunshin,
        Doton => Shukuchi,
        Mudra or Meisui => Mudra,
        _ => 0,
    };

    internal static bool Available(uint action, ReadOnlySpan<uint> self)
    {
        var signs = self.Contains(ThreeMudra);
        var forbidden = Lockout(action);
        if (forbidden != 0)
            return signs && !self.Contains(forbidden) && !(action == Huton && self.Contains(HutonShield)) &&
                !(action == Doton && self.Contains(DotonField));
        return action switch
        {
            Assassinate => self.Contains(Hidden),
            Fleeting => self.Contains(FleetingReady),
            Zesho => self.Contains(ZeshoReady),
            Mudra or Spinning or Gust or Aeolian or Shuriken or Bunshin or Dokumori => !signs,
            _ => false,
        };
    }

    // Some combo changes are exposed only through the first member of the
    // chain. Check both live buttons. Never infer a replacement from a buff.
    internal static uint ResolveCombo(uint step, uint current, uint opener, ReadOnlySpan<uint> self)
    {
        if (current is Assassinate or Raiju or Fleeting or Zesho && Available(current, self)) return current;
        if (opener is Assassinate or Raiju or Fleeting or Zesho && Available(opener, self)) return opener;
        return current == step && step is Spinning or Gust or Aeolian && Available(step, self) ? step : 0;
    }

    internal static bool Shield(int hp, bool focused) => hp is > 0 and <= 55 || focused && hp is > 0 and <= 70;
    internal static bool Area(uint action, int targets, bool refreshing) =>
        action is Katon or Doton && targets >= 2 && !refreshing;

    private static void Add(Span<uint> result, ref int count, uint resolved, uint expected, ReadOnlySpan<uint> self)
    {
        if (resolved == expected && count < result.Length && Available(resolved, self) &&
            !result[..count].Contains(resolved)) result[count++] = resolved;
    }

    // GCD, range, target, Guard, movement and action status are rechecked on
    // every candidate. A failed attempt to plan one spell leaves the rest usable.
    internal static int Order(Span<uint> result, ReadOnlySpan<uint> self, Window w, Buttons b)
    {
        if (w.Hp is <= 0 or > 100) return 0;
        var count = 0;
        if (self.Contains(ThreeMudra))
        {
            // Meisui was already checked by SelectSupport, including cleanse
            // and selected-party targeting. Never submit it as an offensive action.
            if (Shield(w.Hp, w.Focused)) Add(result, ref count, b.Shadow, Huton, self);
            if (w.Focused && w.InMelee) Add(result, ref count, b.Ground, Doton, self);
            if (w.Dash) Add(result, ref count, b.Combo, Fleeting, self);
            Add(result, ref count, b.Venom, Katon, self);
            Add(result, ref count, b.Throw, Hyosho, self);
            if (w.InMelee) Add(result, ref count, b.Ground, Doton, self);
            if (w.Dash) Add(result, ref count, b.Combo, Raiju, self);
            Add(result, ref count, b.Combo, Assassinate, self);
            Add(result, ref count, b.Combo, Zesho, self);
            return count;
        }

        // Spend short transformations before starting another mudra. All
        // gap-closers still need the existing dash permission and safety gates.
        Add(result, ref count, b.Combo, Assassinate, self);
        if (w.Dash) Add(result, ref count, b.Combo, Fleeting, self);
        Add(result, ref count, b.Combo, Zesho, self);
        var transformed = count > 0 && (w.InMelee || b.Combo == Fleeting && w.InReach);
        var weave = w.Abilities && w.CanWeave && w.InReach && !self.Contains(Hidden);
        if (weave)
        {
            if (!self.Contains(2010u)) Add(result, ref count, b.Shadow, Bunshin, self);
            if (!transformed && !self.Contains(ZeshoReady)) Add(result, ref count, b.Venom, Dokumori, self);
        }
        // Preserve a live melee chain. A capped throw can start an encounter,
        // but two or fewer charges no longer displace every melee starter.
        if (w.InMelee && b.Combo is Gust or Aeolian)
            Add(result, ref count, b.Combo, b.Combo, self);
        if (w.Charges >= 3 || !w.InMelee) Add(result, ref count, b.Throw, Shuriken, self);
        if (w.InMelee) Add(result, ref count, b.Combo, Spinning, self);
        Add(result, ref count, b.Throw, Shuriken, self);
        if (weave && !transformed && (!self.Contains(3194u) || w.Alternate))
            Add(result, ref count, b.Signs, Mudra, self);
        return count;
    }
}
