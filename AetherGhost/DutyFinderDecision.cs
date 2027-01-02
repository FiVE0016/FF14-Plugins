using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace LocalToolkit;

// ContentFinderCondition and ContentRoulette have separate, overlapping ID spaces.
internal readonly record struct FinderDuty(byte Type, uint Id)
{
    internal bool Valid => Type is 1 or 2 && Id != 0;
}

internal enum FinderStage { Initial, Clearing, Selecting }
internal enum FinderAction { Wait, Stop, Clear, Select, Join }
internal enum FinderReceipt { Submitted, MatchedQueue, Returned, Checking, End }

internal static class DutyFinderDecision
{
    // CN ContentsFinder.uld 1026. The 298-unit label fits exactly between
    // the old checkbox's left edge and the status column at x=302.
    internal const float NameLeft = 24, CompactLeft = 4;

    internal static bool NameClick(byte button, uint eventNode, float rowX, float rowY, bool compact) =>
        button == 0 && eventNode is not (5 or 20) && rowX >= (compact ? CompactLeft : NameLeft) &&
        rowX < 302 && rowY is >= 0 and < 24;

    // Bit 0 is an actual restriction. Bit 1 only forbids combining entries,
    // which never applies to our single-duty replacement flow.
    internal static bool Leaf(int type, uint row, uint flags) =>
        (type & 6) == 0 && row != 0 && (flags & 1) == 0;

    internal static FinderDuty QueueDuty(ref ContentsFinderQueueInfo queue)
    {
        // A roulette leaves old regular entries in the other slots.
        if (queue.QueuedContentRouletteId != 0) return new(1, queue.QueuedContentRouletteId);
        FinderDuty result = default;
        foreach (var entry in queue.QueuedEntries)
        {
            if (entry.Id == 0 || (byte)entry.ContentType == 0) continue;
            if (result.Valid || (byte)entry.ContentType != 2) return default;
            result = new(2, entry.Id);
        }
        return result;
    }

    internal static FinderReceipt Observe(FinderReceipt phase, ContentsFinderQueueState state,
        bool inQueue, FinderDuty wanted, FinderDuty actual) => state switch
    {
        ContentsFinderQueueState.Pending when phase == FinderReceipt.Submitted => phase,
        ContentsFinderQueueState.Queued or ContentsFinderQueueState.Ready
            when (phase is FinderReceipt.Submitted or FinderReceipt.MatchedQueue) && wanted.Valid && actual == wanted
            => FinderReceipt.MatchedQueue,
        ContentsFinderQueueState.None when inQueue => phase,
        ContentsFinderQueueState.None when phase == FinderReceipt.MatchedQueue => FinderReceipt.Returned,
        ContentsFinderQueueState.None => phase,
        _ => FinderReceipt.End,
    };

    internal static bool Leftover(FinderDuty wanted, int count, FinderDuty selected) =>
        count == 1 && wanted.Valid && selected == wanted;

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
