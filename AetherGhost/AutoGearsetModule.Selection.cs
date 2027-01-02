using Gearsets = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule;
using static LocalToolkit.AutoGearsetPlan;

namespace LocalToolkit;

internal sealed unsafe partial class AutoGearsetModule
{
    // Select from the registered sets. While a previous equip is in flight, a shared item
    // can be absent from both the chest and worn slots. Check actual wear before saving.
    internal static int ChooseSaved(Gearsets* sets, byte job, uint crystal)
    {
        int best = -1, bestLevel = -1;
        // Entries can have gaps. Iterate real IDs in ascending order, retaining the first tie.
        for (int i = 0; i < sets->Entries.Length; ++i)
        {
            if (sets->Entries[i].ClassJob != job || !sets->IsValidGearset(i)) continue;
            var entry = sets->GetGearset(i);
            if (!Suitable(entry, i, job, crystal, bestLevel)) continue;
            best = i;
            bestLevel = entry->ItemLevel;
        }
        return best;
    }

    internal static bool Suitable(Gearsets.GearsetEntry* entry, int id, byte job, uint crystal, int bestLevel)
    {
        if (entry == null || entry->Id != id || job == 0 || entry->ClassJob != job || entry->ItemLevel <= bestLevel ||
            (entry->Flags & (Gearsets.GearsetFlag.Exists | Gearsets.GearsetFlag.MainHandMissing)) != Gearsets.GearsetFlag.Exists ||
            entry->Items.Length != Count || entry->Items[0].ItemId == 0) return false;
        // Crafting jobs list an optional specialist certificate in the same
        // sheet field as a combat job's mandatory soul crystal.
        var saved = entry->Items[13].ItemId;
        if (saved != crystal && !(saved == 0 && job is >= 8 and <= 15)) return false;
        foreach (ref var item in entry->Items)
            if (item.ItemId != 0 && (item.Flags & Gearsets.GearsetItemFlag.ItemMissing) != 0) return false;
        return true;
    }
}
