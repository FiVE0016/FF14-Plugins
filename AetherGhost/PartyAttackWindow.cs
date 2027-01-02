namespace LocalToolkit;

// Only this small value mailbox is accessed by the action-effect receiver.
// Party membership and all game objects are resolved on the framework thread.
internal sealed class PartyAttackWindow
{
    private readonly object sync = new();
    private readonly uint[] roster = new uint[7];
    private int count;
    private uint owner, zone;
    private Hit hit;
    internal readonly record struct Hit(uint Member, ulong Enemy, long At);

    internal void Set(uint local, uint territory, ReadOnlySpan<uint> members)
    {
        lock (sync)
        {
            if (owner != local || zone != territory) hit = default;
            owner = local;
            zone = territory;
            count = 0;
            foreach (var id in members)
                if (id is > 0 and < 0xe0000000 && id != local && count < roster.Length) roster[count++] = id;
            if (!Has(hit.Member)) hit = default;
        }
    }

    private bool Has(uint id) => id != 0 && roster.AsSpan(0, count).Contains(id);
    internal bool Watching(uint id)
    {
        if (Volatile.Read(ref count) == 0) return false;
        lock (sync) return Has(id);
    }

    internal void Receive(uint sender, ulong enemy, long now)
    {
        if (enemy is 0 or 0xe0000000 || enemy == sender) return;
        lock (sync)
            if (Has(sender) && enemy != owner && now > hit.At) hit = new(sender, enemy, now);
    }

    internal Hit Recent(uint local, uint territory, long now)
    {
        lock (sync)
            return local == owner && territory == zone && now - hit.At is >= 0 and <= 5000 && Has(hit.Member)
                ? hit : default;
    }
}
