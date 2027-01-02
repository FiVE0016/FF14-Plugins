namespace LocalToolkit;

// A numbered Dosis acknowledgement starts the short propagation window.
// This never holds a cast or changes the target of an action already sent.
internal struct PvpSageLinkTiming
{
    internal enum Delay { None, Barrier, Heal, NoTrigger, RecentLink }
    private uint action;
    private long confirmed;

    internal void Confirm(uint id, long at)
    {
        if (id is not (PvpSagePolicy.Dosis or PvpSagePolicy.EukrasianDosis)) return;
        (action, confirmed) = (id, at);
    }

    internal readonly Delay Check(long now, long lastLink, bool linked, bool priority,
        bool triggerSoon, bool newBarrier)
    {
        if (!linked || priority) return Delay.None;
        var age = now - confirmed;
        if (age >= 0 && action == PvpSagePolicy.EukrasianDosis && age < 950 && !newBarrier)
            return Delay.Barrier;
        if (age >= 0 && action == PvpSagePolicy.Dosis && age < 800) return Delay.Heal;
        if (!triggerSoon) return Delay.NoTrigger;
        // Multiple large health swings used to spend the same weave several
        // times even though no new Dosis had gone out between links.
        if (lastLink > 0 && confirmed < lastLink && now - lastLink is >= 0 and < 2500)
            return Delay.RecentLink;
        return Delay.None;
    }
}
