using Signal = LocalToolkit.PvpArrivalPolicy.Signal;

namespace LocalToolkit;

// A separate, short-lived ledger on each target. Nothing here is counted as
// damage, a kill or a source of confirmed pressure by the normal rotation.
internal sealed class PvpNinjaExecution
{
    internal const uint Opener = 29515, Chain = 29516, Ready = 3192;
    internal const float ChainMargin = .22f;
    private const uint Spite = 29415;
    private readonly Signal[] pending = new Signal[8];
    private long waitUntil = long.MinValue;

    internal static bool Expiring(uint action, float seconds) =>
        action == Chain && (!float.IsFinite(seconds) || seconds <= ChainMargin);

    internal static bool InExecuteRange(uint hp, uint max) => hp > 0 && 2UL * hp < max;

    // CN replay timings, numbered confirmation to target effect. Only the
    // explicitly targeted victim of an area attack is known before impact.
    private static int Flight(uint action) => action switch
    {
        Opener or Chain or Spite => 1350,
        29405 => 1100, // Drill
        29230 => 900,  // Afflatus Purgation
        41499 => 750,
        29103 or 29248 => 480,
        _ => 0
    };

    internal static bool Tracks(uint action) => Flight(action) != 0;

    // Example: 1B / 72E78000 is the caster's combo metadata for Spite.
    // Any accompanying effect on the victim, including a miss, settles it.
    internal static bool SourceCombo(uint action, byte type, byte flags, ushort value) =>
        type == 0x1B && (flags & 0x80) != 0 && value == action;

    internal void Observe(Signal hit)
    {
        if (!Tracks(hit.Action) || hit.Source is 0 or 0xE0000000 || hit.Target is 0 or 0xE0000000 ||
            hit.Source == hit.Target) return;
        if (hit.SourceComboOnly) hit = hit with { Settled = false };
        if (!hit.Settled && hit.Sequence == 0) return;
        PvpArrivalPolicy.Remember(pending, hit);
    }

    internal readonly record struct Forecast(int Sources, bool Sniper, bool Execution, int Estimate,
        int Delay, int LastImpact, long FirstAt, bool Late, bool Strong);

    internal Forecast Assess(long now, uint target, uint hp, uint max, int shield, ReadOnlySpan<uint> effects,
        uint zone, int measured)
    {
        if (!InExecuteRange(hp, max) || shield is < 0 or > 100 || PvpMitigation.IsInvulnerable(effects) ||
            effects.Contains(3119u) || effects.Contains(1420u)) return default;
        // Our forecast starts before the request, unlike the tracked attacks.
        var delay = measured is >= 1000 and <= 1900 ? measured : 1500;
        Span<(uint Source, int Estimate, int Remaining, long At, uint Action)> unique =
            stackalloc (uint, int, int, long, uint)[8];
        var count = 0;
        foreach (var hit in pending)
        {
            if (hit.Source == 0 || hit.Target != target || now < hit.At) continue;
            var remaining = Flight(hit.Action) - (now - hit.At);
            if (remaining < -80 || remaining + 80 >= delay) continue;
            // Never borrow the local player's buffs, assume Analysis or
            // increase an estimate because a vulnerability may expire.
            var scale = Math.Min(1, PvpMitigation.DamageTaken(hit.Action, effects, []));
            var amount = (int)(PvpExecution.GuardEstimate(hit.Action, hp, max, [], zone) * scale);
            if (amount <= 0) continue;
            var i = 0;
            while (i < count && unique[i].Source != hit.Source) ++i;
            if (i == count) ++count;
            else if (unique[i].Estimate >= amount) continue;
            unique[i] = (hit.Source, amount, (int)remaining, hit.At, hit.Action);
        }
        if (count == 0) return default;
        var estimate = 0;
        var sniper = 0;
        var execution = false;
        var first = long.MaxValue;
        var last = 0;
        foreach (var hit in unique[..count])
        {
            estimate += hit.Estimate;
            if (hit.Action == Spite) sniper = Math.Max(sniper, hit.Estimate);
            if (hit.Action is Opener or Chain) execution = true;
            first = Math.Min(first, hit.At);
            last = Math.Max(last, hit.Remaining);
        }
        var health = hp + max * (shield / 100d);
        // A rival Ninja's snapshot HP is unknown. Prefer another target,
        // without treating an unconfirmed execution as a guaranteed kill.
        var strong = sniper >= health * 1.1 || count >= 3 && estimate >= health * 1.1;
        var late = strong || execution || (count >= 2 || sniper > 0) && estimate >= health * .7;
        return new(count, sniper != 0, execution, estimate, delay, last, first, late, strong);
    }

    internal bool Watching(long now, uint action) => action == Opener && now < waitUntil;

    // Only the final winner may start a wait. Retiring acknowledgements at
    // different times must not restart it. Leave ordinary attacks available.
    internal bool Hold(long now, uint action, bool selected, bool elixir, Forecast risk)
    {
        if (action != Opener || selected || elixir) return false;
        if (Watching(now, action)) return true;
        if (!risk.Strong || risk.FirstAt <= waitUntil) return false;
        waitUntil = now + Math.Clamp(risk.LastImpact + 120, 120, 980);
        return true;
    }
}
