using System.Numerics;

namespace LocalToolkit;

// CN Guardian (29066) describes a 10 m link even though Action.Range is 20.
// Both statuses have the paladin as their source, not each other's entity ID.
internal readonly record struct PvpGuardianLink(bool Required, uint Recipient, Vector3 Position)
{
    internal const uint Protecting = 1300, Protected = 1301;
    internal const float MaxDistance = 10f;
    internal readonly record struct Partner(uint Id, uint Source, bool Alive, Vector3 Position);
    internal readonly record struct Request(uint Owner, uint Zone, long At)
    {
        // A real outgoing request precedes the status pair. It does not prove
        // success. Hold only through that short gap, not the whole buff duration.
        internal bool Pending(uint owner, uint zone, long now) =>
            Owner != 0 && Owner == owner && Zone == zone && now >= At && now - At < 1500;
    }

    internal static bool Applies(uint job, uint action, bool automatic) =>
        automatic && job == PvpPaladinPolicy.Job && PvpDisplacementCatalog.Get(action).Kind == PvpDisplacementKind.Enemy;

    // A selected enemy is not an explicit rescue target. A pinned ally always wins.
    // Focus is a preference among eligible party members, never a required target.
    internal static (ulong Pinned, ulong Focus) RescueTargets(ulong pinned, bool hostile, ulong focus) =>
        !hostile && PvpDisplacementPolicy.HasTarget(pinned) ? (pinned, 0) :
        (0, PvpDisplacementPolicy.HasTarget(focus) ? focus : 0);

    internal static PvpGuardianLink Resolve(uint owner, bool pending, bool protecting, uint source,
        ReadOnlySpan<Partner> partners)
    {
        var unknown = new PvpGuardianLink(true, 0, default);
        if (!protecting && !pending)
        {
            // The client can refresh party and local statuses on different frames.
            foreach (var partner in partners)
                if (partner.Source == owner) return unknown;
            return default;
        }
        if (!protecting || owner is 0 or 0xE0000000 || source != owner) return unknown;
        var link = unknown;
        foreach (var partner in partners)
        {
            if (partner.Source != owner) continue;
            if (partner.Id is 0 or 0xE0000000 || partner.Id == owner || !partner.Alive ||
                link.Recipient != 0) return unknown;
            link = new(true, partner.Id, partner.Position);
        }
        return link;
    }

    internal bool Allows(Vector3 origin, Vector3 target, float contactRadius)
    {
        if (!Required) return true;
        if (Recipient == 0 || !float.IsFinite(contactRadius) || contactRadius < 0 ||
            !(Vector3.DistanceSquared(target, Position) <= MaxDistance * MaxDistance)) return false;
        // Intervene can stop at contact. Check both ends of the possible
        // landing segment, including height differences and zero-length dashes.
        var back = origin - target;
        var distance = back.Length();
        if (!float.IsFinite(distance)) return false;
        var contact = distance <= contactRadius ? origin : target + back * (contactRadius / distance);
        return Vector3.DistanceSquared(contact, Position) <= MaxDistance * MaxDistance;
    }
}
