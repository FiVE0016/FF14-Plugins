using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using static FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureHotbarModule;

namespace LocalToolkit;

// SavedHotbars is read-only. Remember exactly what we put on the working bar.
// The game may reload a bar or the user may move/delete a skill at any time.
internal sealed unsafe class RoleHotbarSlots(RoleActionCatalog catalog)
{
    private const int Bars = 18, SlotsPerBar = 16;
    private readonly record struct Replacement(int Bank, uint Source, uint Applied);
    private readonly Replacement[] changed = new Replacement[Bars * SlotsPerBar];
    private readonly (HotbarSlotType Type, uint Id)[] missing = new (HotbarSlotType, uint)[Bars * SlotsPerBar];
    private uint displayJob;
    internal int Replaced { get; private set; }
    internal int Missing { get; private set; }
    internal int Matched { get; private set; }
    internal bool DrewPlaceholder { get; private set; }

    // Tests use an isolated in-memory bar and a managed setter. Production uses
    // HotbarSlot.Set, which refreshes the whole action (including click and tooltip)
    // on the active bar without invoking SetAndSaveSlot or WriteSavedSlot.
    internal delegate void SetAction(HotbarSlot* slot, uint id);
    private static void SetLive(HotbarSlot* slot, uint id) => slot->Set(HotbarSlotType.Action, id);

    internal void Reset()
    {
        displayJob = 0;
        DrewPlaceholder = false;
        Array.Clear(changed);
        Array.Clear(missing);
        Matched = Replaced = Missing = 0;
    }

    internal bool Apply(RaptureHotbarModule* module, uint job, int level, bool enabled, SetAction? setter = null)
    {
        displayJob = 0;
        if (module == null || !module->ModuleReady || module->PvPHotbarsActive ||
            job == 0 || job != module->ActiveHotbarClassJobId || job >= module->SavedHotbars.Length ||
            enabled && level <= 0) return false;

        setter ??= SetLive;
        Matched = Replaced = Missing = 0;
        Array.Clear(missing);
        var live = module->Hotbars;
        var banks = module->SavedHotbars;
        for (var bar = 0; bar < Math.Min(live.Length, Bars); ++bar)
        {
            var bank = module->IsHotbarShared((uint)bar) ? 0 : (int)job;
            var saved = banks[bank].Hotbars[bar].Slots;
            for (var i = 0; i < (bar < 10 ? 12 : SlotsPerBar); ++i)
            {
                var index = bar * SlotsPerBar + i;
                ref var prior = ref changed[index];
                ref readonly var source = ref saved[i];
                var slot = live[bar].GetHotbarSlot((uint)i);
                if (source.CommandType is not (HotbarSlotType.Action or HotbarSlotType.CraftAction) ||
                    slot->CommandType != source.CommandType || slot->UsesGeneralDragDropType)
                {
                    prior = default;
                    continue;
                }

                var id = source.CommandId;
                var craft = source.CommandType == HotbarSlotType.CraftAction;
                var ours = !craft && prior.Applied != 0 && prior.Bank == bank && prior.Source == id && prior.Applied == slot->CommandId;
                if (!ours) prior = default;
                // Never take over transient commands from another plugin or from a drag in progress.
                if (!ours && (!enabled || slot->CommandId != id)) continue;
                var target = craft ? RoleActionCatalog.Unmanaged : enabled ? catalog.Resolve(id, job, level) : id;
                if (target == RoleActionCatalog.Unmanaged)
                {
                    if (catalog.IsForeignSkill(id, job, craft))
                    {
                        missing[index] = (source.CommandType, id);
                        ++Missing;
                    }
                    continue;
                }

                // An unmatched source is already impossible for this job to cast.
                // Restore it before displaying the unavailable icon. No fake action ID.
                var wanted = target == 0 ? id : target;
                if (slot->CommandId != wanted) setter(slot, wanted);
                if (slot->CommandType != HotbarSlotType.Action || slot->CommandId != wanted)
                {
                    prior = default;
                    continue;
                }
                prior = wanted != id ? new(bank, id, wanted) : default;
                if (!enabled) continue;
                if (target == 0)
                {
                    missing[index] = (source.CommandType, id);
                    ++Missing;
                }
                else
                {
                    ++Matched;
                    if (wanted != id) ++Replaced;
                }
            }
        }
        if (enabled && Missing > 0) displayJob = job;
        return true;
    }

    // Post-process only the native per-frame rendering data. The unavailable icon
    // never replaces the command, so the original button remains draggable.
    internal void Filter(RaptureHotbarModule* module, HotbarSlot* slot, HotbarUIIntermediate* output)
    {
        if (displayJob == 0 || module == null || !module->ModuleReady || module->PvPHotbarsActive ||
            module->ActiveHotbarClassJobId != displayJob || slot == null || output == null ||
            slot->CommandType is not (HotbarSlotType.Action or HotbarSlotType.CraftAction) ||
            slot->CommandId == 0 || slot->UsesGeneralDragDropType) return;
        var live = module->Hotbars;
        var delta = (byte*)slot - (byte*)live[0].GetHotbarSlot(0);
        if (delta < 0 || delta >= (long)Bars * sizeof(Hotbar)) return;
        var bar = (int)(delta / sizeof(Hotbar));
        var offset = (int)(delta % sizeof(Hotbar));
        var index = offset / sizeof(HotbarSlot);
        if (index >= SlotsPerBar || offset % sizeof(HotbarSlot) != 0 ||
            missing[bar * SlotsPerBar + index] != (slot->CommandType, slot->CommandId)) return;
        output->IconId = RoleActionCatalog.MissingIcon;
        // Full-strength artwork on the render copy only. The original action
        // and its actual eligibility are still owned by the game.
        output->ActionAvailable1 = output->ActionAvailable2 = output->ActionTargetSatisfied = true;
        output->DrawAnts = output->IsTransformationActionUsable = false;
        output->CooldownMode = output->CooldownSeconds = 0;
        output->CooldownPercent = output->LastCooldownPercent = output->ChargePercent = output->LastChargePercent = 0;
        output->CurrentChargeCount = 0;
        output->CostDisplayMode = 0;
        DrewPlaceholder = true;
    }
}
