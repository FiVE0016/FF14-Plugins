using System.Numerics;

namespace LocalToolkit;

internal static class PvpOffensePolicy
{
    // Never reserve a basic, an expiring combo, an area attack or a rescue
    // because just one enemy may die. All jobs share the softer execute check.
    internal static bool Reserve(uint id) => id is 43251 or 43257 or 29405 or 29415 or 29515
        or 41464 or 41465 or 41466 or 41964;

    internal static int Delay(uint id, int measured, int cast) => measured > 0 ? measured : id switch
    {
        43251 => 750,
        29405 => 1200,
        29415 => PvpFinisherPolicy.ImpactMs,
        _ => PvpGuardImpact.EstimateMs(id, cast)
    };

    // A local sight/range failure is not a request or a server rejection.
    // Do not suppress a different skill or a different enemy.
    internal sealed class Retry
    {
        private readonly Dictionary<(ulong, uint), (long At, Vector3 From, Vector3 To, uint Code)> failed = [];
        internal void Clear() => failed.Clear();
        internal void Block(long now, ulong target, uint action, Vector3 from, Vector3 to, uint code)
        {
            if (code is not (562 or 563 or 566) || target == 0 || action == 0) return;
            if (failed.Count >= 64) failed.Clear();
            failed[(target, action)] = (now, from, to, code);
        }
        internal bool Hold(long now, ulong target, uint action, Vector3 from, Vector3 to, long guardEnded = 0)
        {
            if (failed.Count == 0 || !failed.TryGetValue((target, action), out var last)) return false;
            if (!(last.Code == 563 && guardEnded > last.At) && now - last.At is >= 0 and < 240 &&
                Vector3.DistanceSquared(from, last.From) < .09f && Vector3.DistanceSquared(to, last.To) < .09f)
                return true;
            failed.Remove((target, action));
            return false;
        }
    }
}
