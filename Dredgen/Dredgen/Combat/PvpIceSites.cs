using System.Numerics;
using Site = LocalToolkit.PvpWorqorSites.Site;

namespace LocalToolkit;

// Territory 554. Current r2p1/level/planmap.lgb has 4 large and 15 small
// installations. The older Level rows for 4+18 NPCs do not match that layout.
// Associate a name with an X/Z position only after seeing it in this duty.
internal sealed class PvpIceSites
{
    private enum State : byte { Inactive, Announced, Targetable, Destroyed }

    private const int Capacity = 22;
    private readonly State[] states = new State[Capacity];
    private readonly Vector2?[] positions = new Vector2?[Capacity];
    private readonly Site?[] sites = new Site?[Capacity];
    private Site[]? snapshot = [];

    // BNpcName 4838/4839 are unrelated. Slots are ordered A1..4 then B1..18.
    private static int Slot(uint nameId) => nameId switch
    {
        >= 4822 and <= 4837 => (int)nameId - 4822,
        >= 4840 and <= 4845 => (int)nameId - 4824,
        _ => -1
    };

    internal bool Message(uint id, uint p1, uint p2, uint p3)
    {
        var slot = Slot(p1);
        if (slot < 0 || id is not (2652 or 2653) || p2 != 0 || p3 != 0) return false;
        lock (sites)
        {
            if (id == 2653) states[slot] = State.Destroyed;
            else if (states[slot] != State.Targetable) states[slot] = State.Announced;
            return Publish(slot);
        }
    }

    // Only called for unowned ice NPCs in the local object table. Loading a
    // dormant actor can supply a location, but must never open a resource by itself.
    internal bool Observe(uint baseId, uint nameId, Vector2 position, bool targetable, bool dead, uint hp, uint maximum)
    {
        var slot = Slot(nameId);
        if (slot < 0 || baseId != (slot < 4 ? 5607u : 5608u)) return false;
        lock (sites)
        {
            if (dead)
            {
                states[slot] = State.Inactive;
                return Publish(slot);
            }
            if (!(MathF.Abs(position.X) <= 1024 && MathF.Abs(position.Y) <= 1024)) return false;
            // A destruction log can precede the last visible frame. Do not restore
            // the old target until a new activation or a fresh targetability edge.
            if (targetable && states[slot] == State.Destroyed) return false;
            positions[slot] = position;
            if (targetable) states[slot] = State.Targetable;
            else if (states[slot] != State.Announced) states[slot] = State.Inactive;
            return Publish(slot, targetable ? Site.Remaining(hp, maximum) : null);
        }
    }

    private bool Publish(int slot, float? health = null)
    {
        Site? next = states[slot] is State.Announced or State.Targetable && positions[slot] is { } position
            ? new Site(slot + 1, position, -1, false, slot < 4 ? 'A' : 'B') : null;
        // An announcement or missing sample must not refill a damaged stone.
        // Destruction and a fresh activation clear the previous instance's HP.
        if (next is { } active && states[slot] == State.Targetable)
            next = active with { ResourceHealth = health ?? sites[slot]?.ResourceHealth };
        if (sites[slot] == next) return false;
        sites[slot] = next;
        snapshot = null;
        return true;
    }

    internal Site[] Snapshot()
    {
        lock (sites)
            return snapshot ??= sites.OfType<Site>().ToArray();
    }

    internal void Clear()
    {
        lock (sites)
        {
            Array.Clear(states);
            Array.Clear(positions);
            Array.Clear(sites);
            snapshot = [];
        }
    }
}
