using System.Numerics;
using Whm = LocalToolkit.PvpWhiteMagePolicy;

namespace LocalToolkit;

// Correlate only a local automated request and its own numbered acknowledgement.
// This is a short MP reservation. The HP forecast never credits a predicted heal.
internal sealed class PvpHealingTiming
{
    private uint sequence, action;
    private long sent, confirmed, effect;
    internal ulong Center { get; private set; }
    internal long ConfirmedAt => confirmed;
    internal uint Sequence => sequence;

    internal void Reset()
    {
        sequence = action = 0;
        sent = confirmed = effect = 0;
        Center = 0;
    }

    internal void Submit(long at, uint id, uint seq, ulong center, uint owner)
    {
        if (id is not (Whm.Cure or Whm.CureArea)) return;
        Reset();
        if (seq == 0 || owner == 0 || center is 0 or 0xE0000000 ||
            id == Whm.Cure && (uint)center != owner) return;
        (sent, action, sequence, Center) = (at, id, seq, center);
    }

    internal void Reply(long at, uint id, uint seq, uint error, bool healedSelf)
    {
        if (sequence == 0 || at < sent) return;
        if (at - sent > 3100) { Reset(); return; }
        if (seq != 0)
        {
            if (seq != sequence) return;
            if (error != 0 || action != id) { Reset(); return; }
            if (confirmed == 0) confirmed = at;
            if (!healedSelf) return;
        }
        if (id != action || confirmed == 0 || at < confirmed || effect != 0) return;
        // A separate effect packet already missing us is conclusive. A heal
        // packet may precede the HP update, so allow only a brief sync window.
        if (healedSelf) effect = at;
        else Reset();
    }

    internal bool Reserve(long now, in PvpFocusDefense.Sample s, bool danger)
    {
        // CN numbered-to-effect observations: Cure II ~970ms, Cure III ~630ms.
        var until = action == Whm.Cure ? 1100 : 780;
        if (confirmed == 0 || now < confirmed || now - confirmed > until ||
            effect != 0 && now - effect is < 0 or > 130) return false;
        // Cover the conservative reduced-potency case. Do not postpone
        // survival for a projected heal if the recipient is under focus.
        return !danger && s.Fresh && s.Mp is >= 2000 and < 4000 &&
            s.Hp < s.Max && s.Hp * 100UL >= s.Max * 80UL &&
            s.Max - s.Hp <= (action == Whm.CureArea ? 12000u : 9000u) &&
            !s.Marked && s.Pending == 0 && s.Loss < 8000 && s.Attackers < 2 && s.Aimed < 3;
    }

    internal bool InRange(Vector3 origin, Vector3 patient, float radius) =>
        action == Whm.CureArea && float.IsFinite(radius) && radius > 1 &&
        Vector3.DistanceSquared(origin, patient) <= (radius - 1) * (radius - 1);

    // CN self-targetable instant barriers only. A barrier does not prevent
    // the HP-based Ninja execute. Leave ~1 second for application and sync.
    internal static uint Barrier(uint job, uint warning, long elapsed, int shield, ReadOnlySpan<uint> self)
    {
        if (warning != PvpExecutionDefense.Spite || elapsed is < 0 or > 340 || shield != 0 ||
            self.Contains(Whm.Mech)) return 0;
        return job switch
        {
            19 when !self.Contains(3026u) => 29067,
            Whm.Job when !self.Contains(3086u) => Whm.Aquaveil,
            27 when !self.Contains(3224u) => 29670,
            32 when !self.Contains(1308u) => 29093,
            35 when !self.Contains(4320u) => 41496,
            39 when !self.Contains(2861u) => 29552,
            42 when !self.Contains(4114u) && !self.Contains(4115u) => 39211,
            _ => 0
        };
    }
}
