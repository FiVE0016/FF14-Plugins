using System.Collections;
using System.Reflection;
using Dalamud.Plugin;

namespace LocalToolkit;

// Read only the live manager. In particular, do not call Push/Pop, modify
// ActionTweaks or assume an entry labelled Manual came from a human player.
internal sealed class PvpMountQueue
{
    internal readonly record struct Snapshot(bool Bound, bool ManualEnabled, bool AutoDismount,
        int ManualCount, uint SelectedRaw, int PveKardia, int PveEsuna)
    {
        internal uint Selected => SelectedRaw & 0xFFFFFF;
        internal bool Busy => ManualCount > 0 || SelectedRaw != 0;

        // AutoQueue and the manual list are different observations. A bad
        // candidate alone never proves that the player's queue can be skipped.
        internal bool MustWait(bool mounting, bool automaticSage) =>
            mounting ? Busy : ManualCount > 0 && !(Bound && ManualEnabled && automaticSage &&
                PveKardia + PveEsuna == ManualCount &&
                (SelectedRaw == 0 || SagePveSpell(SelectedRaw) != 0));

        private string Detail => PveKardia + PveEsuna == 0 ? "" :
            $"（PvE 心关 {PveKardia}、康复 {PveEsuna}）";
        public override string ToString() => Bound
            ? $"BMR 手动队列 {ManualCount}{Detail}，候选 {Selected}，自动下骑 {AutoDismount}"
            : "BMR 队列未接入";
    }

    private sealed record Access(FieldInfo Instance, FieldInfo Config, FieldInfo Manual, FieldInfo Entries,
        FieldInfo Selected, FieldInfo Action, FieldInfo Raw, PropertyInfo EntryAction,
        FieldInfo Enabled, FieldInfo Dismount);

    // Reborn 7.5.8.39 and .40 pack ActionType.Spell (1) in the upper byte.
    // Items and general actions can share the same low 24 bits.
    private static uint SagePveSpell(uint raw) => raw >> 24 == 1 &&
        PvpSagePolicy.PveUtility(raw & 0xFFFFFF) ? raw & 0xFFFFFF : 0;

    private Access? access;
    private long nextProbe;

    internal void Reset()
    {
        access = null;
        nextProbe = 0;
    }

    private static Access? Bind(Assembly a)
    {
        if (!BossProvider.IsReborn39Or40(a)) return null;
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var manager = a.GetType("BossMod.ActionManagerEx");
        if (manager?.GetField("Instance", BindingFlags.NonPublic | BindingFlags.Static) is not { } instance ||
            instance.FieldType != manager || manager.GetField("Config") is not { IsStatic: true, IsInitOnly: true } cfg ||
            cfg.FieldType != a.GetType("BossMod.ActionTweaksConfig") ||
            cfg.FieldType.GetField("UseManualQueue2") is not { IsStatic: false, FieldType: var mt } enabled || mt != typeof(bool) ||
            cfg.FieldType.GetField("AutoDismount") is not { IsStatic: false, FieldType: var dt } dismount || dt != typeof(bool) ||
            manager.GetField("_manualQueue", hidden) is not { IsInitOnly: true } manual ||
            manual.FieldType != a.GetType("BossMod.ManualActionQueueTweak") ||
            manual.FieldType.GetField("_queue", hidden) is not { IsInitOnly: true } entries ||
            !entries.FieldType.IsGenericType || entries.FieldType.GetGenericTypeDefinition() != typeof(List<>) ||
            manager.GetField("AutoQueue") is not { IsStatic: false } selected ||
            selected.FieldType != a.GetType("BossMod.ActionQueue+Entry") ||
            selected.FieldType.GetField("Action") is not { IsStatic: false, IsInitOnly: true } action ||
            action.FieldType != a.GetType("BossMod.ActionID") ||
            action.FieldType.GetField("Raw") is not { IsStatic: false, IsInitOnly: true, FieldType: var it } raw || it != typeof(uint) ||
            entries.FieldType.GenericTypeArguments is not [var entry] ||
            entry != a.GetType("BossMod.ManualActionQueueTweak+Entry") ||
            entry.GetProperty("Action") is not { GetMethod.IsStatic: false } entryAction ||
            entryAction.PropertyType != action.FieldType) return null;
        return new(instance, cfg, manual, entries, selected, action, raw, entryAction, enabled, dismount);
    }

    private static Snapshot Read(Access fields, object manual, object selectedEntry, object config)
    {
        if (fields.Entries.GetValue(manual) is not ICollection entries ||
            fields.Raw.GetValue(fields.Action.GetValue(selectedEntry)) is not uint selected ||
            fields.Enabled.GetValue(config) is not bool enabled || fields.Dismount.GetValue(config) is not bool dismount)
            return default;
        var count = entries.Count;
        int kardia = 0, esuna = 0;
        if (count == 0) return new(true, enabled, dismount, 0, selected, 0, 0);
        try
        {
            foreach (var entry in entries)
            {
                if (entry == null || fields.Raw.GetValue(fields.EntryAction.GetValue(entry)) is not uint raw)
                    continue;
                switch (SagePveSpell(raw))
                {
                    case PvpSagePolicy.PveKardia: ++kardia; break;
                    case PvpSagePolicy.PveEsuna: ++esuna; break;
                }
            }
        }
        catch (Exception)
        {
            // Never downgrade a known busy queue if a detail read fails.
            return new(true, enabled, dismount, count, selected, 0, 0);
        }
        return new(true, enabled, dismount, count, selected, kardia, esuna);
    }

    internal Snapshot Inspect(IDalamudPluginInterface pi, long now)
    {
        try
        {
            if (access != null && !BossProvider.IsLoaded(pi, access.Instance.Module.Assembly)) Reset();
            if (access == null && now >= nextProbe)
            {
                nextProbe = now + 5000;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                    if (a.GetName().Name == BossProvider.Reborn && BossProvider.IsLoaded(pi, a))
                    {
                        access = Bind(a);
                        break;
                    }
            }
            if (access is { } fields && fields.Instance.GetValue(null) is { } manager &&
                fields.Config.GetValue(null) is { } config && fields.Manual.GetValue(manager) is { } manual &&
                fields.Selected.GetValue(manager) is { } selected) return Read(fields, manual, selected, config);
        }
        catch (Exception)
        {
            access = null;
            nextProbe = now + 5000;
        }
        return default;
    }
}
