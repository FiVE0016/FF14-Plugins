using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// Keep only the observed raise options. An edit is sticky even when it later agrees
// with the unified setting. Never infer an individual job from the current player.
public sealed record RaiseSetting(string Key, string Plugin, string Option, string Jobs, string Value)
{
    public string? Previous { get; init; }
}

internal static class RaisePolicy
{
    // Use the current binding, not IsInCombat, party size or the territory's potential duty.
    // These flags can disagree during zoning. Never begin a new automatic raise in transit.
    internal static bool InDuty(ICondition flags) =>
        !flags[ConditionFlag.BetweenAreas] && !flags[ConditionFlag.BetweenAreas51] &&
        (flags[ConditionFlag.BoundByDuty] || flags[ConditionFlag.BoundByDuty56] || flags[ConditionFlag.BoundByDuty95]);

    internal static bool OutsideDuty(Configuration config, ICondition flags) =>
        config.AutoRaiseDutyOnly && !InDuty(flags);

    // 1.0.10.90 had only a "reserve" switch. Migrate enabled users to "do not use".
    // An old unchecked switch must not opt a player into new hotbar replacements.
    internal static bool? Preference(Configuration config) =>
        (config.ManageRaiseSwiftcast ?? config.ReserveRaiseSwiftcast) ? !config.ReserveRaiseSwiftcast : null;

    // CN Action rows. In particular, Variant Raise II (29734) has a 1.3 s cast.
    // The adjusted time alone is insufficient when another plugin rewrites it.
    internal static bool NaturalInstant(uint spell) => spell is 41634 or 49070;

    internal static bool FreshInstant(uint status, uint job, float remaining) =>
        float.IsFinite(remaining) && remaining > 0.65f &&
        (status == 167 || status == 1249 && job == 35 || status == 1211 && job == 25);

    internal static bool MaySubmit(bool only, uint spell, bool freshStatus, int adjustedMs) =>
        !only || adjustedMs == 0 && (NaturalInstant(spell) || freshStatus);

    internal static bool EndingRecast(bool active, float seconds) => active && seconds is > 0 and <= .5f;

    internal static bool PartyJob(uint job) => job is 24 or 28 or 33 or 40 or 27 or 35;

    internal static bool PartyInstant(uint job, bool hasInstant, bool preferSwift, bool swiftReady) =>
        PartyJob(job) && (hasInstant || preferSwift && swiftReady);

    internal static bool ReserveWrath(Configuration config) =>
        config.ManageAutomaticRaise && Preference(config) == false && !(config.RaiseSettings != null &&
            config.RaiseSettings.TryGetValue("Wrath.Require", out var option) &&
            option is { Previous: not null, Value: "开启" });

    internal static bool Observe(Dictionary<string, RaiseSetting> saved, RaiseSetting[] current)
    {
        var changed = false;
        foreach (var item in current)
        {
            saved.TryGetValue(item.Key, out var old);
            var previous = old != null && old.Value != item.Value ? old.Value : old?.Previous;
            var next = item with { Previous = previous };
            if (old == next) continue;
            saved[item.Key] = next;
            changed = true;
        }
        // An unloaded plugin, another preset or an unavailable read is not a user edit.
        return changed;
    }

    internal static void Follow(Configuration config, string key)
    {
        if (config.RaiseSettings.TryGetValue(key, out var item))
            config.RaiseSettings[key] = item with { Previous = null };
    }
}
