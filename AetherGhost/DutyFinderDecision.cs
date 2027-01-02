namespace LocalToolkit;

// ContentFinderCondition and ContentRoulette have separate, overlapping ID spaces.
internal readonly record struct FinderDuty(byte Type, uint Id)
{
    internal bool Valid => Type is 1 or 2 && Id != 0;
}

internal enum FinderStage { Initial, Clearing, Selecting }
internal enum FinderAction { Wait, Stop, Clear, Select, Join }

internal static class DutyFinderDecision
{
    // CN ContentsFinder.uld template 1026. The text runs into the status icon
    // column at x=302. The checkbox, status icons and recruitment have other actions.
    internal static bool NameClick(byte button, uint eventNode, float rowX, float rowY) =>
        button == 0 && eventNode is not (5 or 20) && rowX is >= 24 and < 302 && rowY is >= 0 and < 24;

    internal static bool Leaf(int type, uint row, uint flags) =>
        (type & 6) == 0 && row != 0 && (flags & 1) == 0;

    // Only one transition per native refresh. Never replay a toggle: it would
    // undo the first request if its UI update arrived one frame late.
    internal static FinderAction Next(FinderStage stage, FinderDuty wanted, FinderDuty detail, uint flags,
        bool boxEnabled, int count, FinderDuty selected, bool canClear, bool canJoin)
    {
        if (!wanted.Valid || detail != wanted || (flags & 1) != 0 || count is < 0 or > 5)
            return FinderAction.Stop;
        if (count == 1 && selected == wanted)
            return (flags & 7) == 4 && canJoin ? FinderAction.Join : FinderAction.Wait;
        if (count > 0)
        {
            if (stage != FinderStage.Initial) return FinderAction.Stop;
            return canClear ? FinderAction.Clear : FinderAction.Wait;
        }
        if (stage == FinderStage.Selecting) return FinderAction.Wait;
        return (flags & 0x17) == 0x10 && boxEnabled ? FinderAction.Select : FinderAction.Wait;
    }
}
