using Gearsets = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule;

namespace Wayfinder;

internal enum QuestJobResult { Ready, Waiting, Blocked }
internal enum QuestJobStep { Wait, Equip, Ready, Done, Blocked }

// An ID alone can be reused while a task runs. Keep a copy of the registered
// items, including HQ offsets, without retaining any native pointers.
internal sealed class QuestGear(int index, uint job, byte plate, uint[] items)
{
    internal const int Slots = 14;
    internal int Index => index;
    internal uint Job => job;

    internal static unsafe bool Suitable(Gearsets.GearsetEntry* entry, int id, uint job, uint crystal)
    {
        if (entry == null || entry->Id != id || job == 0 || entry->ClassJob != job ||
            (entry->Flags & (Gearsets.GearsetFlag.Exists | Gearsets.GearsetFlag.MainHandMissing)) !=
                Gearsets.GearsetFlag.Exists || entry->Items.Length != Slots || entry->Items[0].ItemId == 0)
            return false;
        // A crafting specialist certificate is optional.
        var soul = entry->Items[13].ItemId;
        if (soul != crystal && !(soul == 0 && job is >= 8 and <= 15)) return false;
        foreach (ref var item in entry->Items)
            if (item.ItemId != 0 && (item.Flags & Gearsets.GearsetItemFlag.ItemMissing) != 0) return false;
        return true;
    }

    internal static unsafe QuestGear Capture(Gearsets.GearsetEntry* entry)
    {
        var ids = new uint[Slots];
        for (int i = 0; i < ids.Length; i++) ids[i] = entry->Items[i].ItemId;
        return new(entry->Id, entry->ClassJob, entry->GlamourSetLink, ids);
    }

    internal unsafe bool Registered(Gearsets.GearsetEntry* entry)
    {
        if (!Suitable(entry, index, job, items[13]) || entry->GlamourSetLink != plate) return false;
        for (int i = 0; i < Slots; i++)
            if (entry->Items[i].ItemId != items[i]) return false;
        return true;
    }

    internal bool Worn(ReadOnlySpan<uint> actual)
    {
        if (actual.Length != Slots) return false;
        for (int i = 0; i < Slots; i++)
            if (items[i] != actual[i] &&
                !(i is 11 or 12 && items[11] == actual[12] && items[12] == actual[11])) return false;
        return true;
    }
}

// One user-started run can visit several jobs. Only a fully acknowledged
// switch transfers ownership, and only the first original set is restored.
internal sealed class QuestJobPolicy(ulong owner, QuestGear original)
{
    internal ulong Owner => owner;
    internal QuestGear Original { get; } = original;
    internal QuestGear Current { get; private set; } = original;
    internal QuestGear? Pending { get; private set; }
    internal bool Returning { get; private set; }
    internal bool Submitted { get; private set; }
    internal string? Interruption { get; private set; }
    private long deadline, sampled = -1, mismatchSince = -1;

    internal void Select(QuestGear target, long now)
    {
        Pending = target;
        deadline = now + (Returning ? 90_000 : 30_000);
        sampled = -1;
    }

    internal void CancelPending()
    {
        if (!Submitted && !Returning) Pending = null;
    }

    internal bool End(bool restore, long now)
    {
        if (!restore || Interruption != null) return false;
        if (Returning) return true;
        Returning = true;
        // Stopping immediately after submission still requires a read-back.
        if (Submitted) return true;
        if (Current == Original) return false;
        Select(Original, now);
        return true;
    }

    internal QuestJobStep Interrupt(string reason)
    {
        Interruption ??= reason;
        return QuestJobStep.Blocked;
    }

    internal QuestJobStep Wait(long now)
    {
        if (Interruption != null) return QuestJobStep.Blocked;
        sampled = -1;
        mismatchSince = -1;
        return Pending != null && now >= deadline
            ? Interrupt(Submitted ? "未确认套装切换结果，已停止自动换装。" : "等待可切换套装超时，已停止自动换装。")
            : QuestJobStep.Wait;
    }

    // During loading or inventory refresh, an item or the selected index
    // can disappear for one sample. Never equip while the observation differs.
    internal QuestJobStep Mismatch(long now)
    {
        sampled = -1;
        if (mismatchSince < 0) mismatchSince = now;
        return now - mismatchSince < 400 ? QuestJobStep.Wait :
            Interrupt("检测到手动切职、换装或套装变更，已让出换装控制。");
    }

    internal QuestJobStep Observe(ulong character, int index, uint job, ReadOnlySpan<uint> worn, bool canEquip, long now)
    {
        if (Interruption != null) return QuestJobStep.Blocked;
        if (character == 0 || character != Owner) return Interrupt("角色已变化，已停止自动换装。");
        if (Submitted && Pending is { } target)
        {
            // Job, selected index and equipment can update on different frames.
            if (index is < 0 or >= 100 || job == 0) return Wait(now);
            if (index != Current.Index && index != target.Index || job != Current.Job && job != target.Job)
                return Interrupt("检测到其他职业或套装，已让出换装控制。");
            if (index != target.Index || job != target.Job || !target.Worn(worn)) return Wait(now);
            if (sampled < 0) sampled = now;
            if (now <= sampled) return QuestJobStep.Wait;
            Current = target;
            Pending = null;
            Submitted = false;
            if (!Returning) return QuestJobStep.Ready;
            if (Current == Original) return QuestJobStep.Done;
            Select(Original, now);
            return QuestJobStep.Wait;
        }
        if (index != Current.Index || job != Current.Job || !Current.Worn(worn))
            return Mismatch(now);
        mismatchSince = -1;
        if (Pending == null) return QuestJobStep.Ready;
        if (!canEquip || now >= deadline) return Wait(now);
        Submitted = true;
        deadline = now + 6_000;
        return QuestJobStep.Equip;
    }
}
