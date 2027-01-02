using System.Numerics;

namespace LocalToolkit;

// Per-match travel state. A successful UseAction only means that a request was
// accepted locally. Count a ride only on a subsequent transition to mounted.
internal sealed class PvpMountWindow
{
    private long pendingUntil, retryAt, dismountedAt;
    private uint previousHp;
    private Holds enemies, resources;
    internal int EnemyHolds => enemies.Count;
    internal int ResourceHolds => resources.Count;
    internal bool HasChecks => Attempts != 0 || EnemyHolds != 0 || ResourceHolds != 0;

    // The same inclusive horizontal radius applies to players and objectives.
    internal static bool InsideRadius(Vector3 origin, Vector3 position, float radius)
    {
        var delta = position - origin;
        return delta.X * delta.X + delta.Z * delta.Z <= radius * radius;
    }

    private struct Holds
    {
        internal int Count;
        private float lastRadius;
        private bool changed;

        internal void Record(float radius)
        {
            if (Count > 0 && radius != lastRadius) changed = true;
            lastRadius = radius;
            ++Count;
        }

        internal readonly string Describe(string reason) => Count == 0 ? "" : changed
            ? $"　因附近有{reason}跳过 {Count} 次检查（最近一次 {lastRadius:0.#} 米）"
            : $"　{lastRadius:0.#} 米内有{reason}，跳过 {Count} 次检查";
    }

    internal void HoldForEnemy(float radius) => enemies.Record(radius);
    internal void HoldForResource(float radius) => resources.Record(radius);

    private bool wasMounted;
    internal int Attempts { get; private set; }
    internal int Confirmed { get; private set; }
    internal int Rejected { get; private set; }
    internal int Unconfirmed => Attempts - Confirmed - Rejected;
    internal bool Pending => pendingUntil != 0;

    internal static bool Enabled(bool rotation, bool option, bool pvp, bool mountMap, bool finished) =>
        rotation && option && pvp && mountMap && !finished;

    internal void Observe(long now, bool mounted, uint hp = 0)
    {
        // HP can still fall after the attacker has left the loaded area.
        if (hp > 0 && hp < previousHp) Attacked(now);
        previousHp = hp;
        if (Pending && now >= pendingUntil)
        {
            pendingUntil = 0;
            retryAt = now + 3000;
        }
        if (mounted && !wasMounted && Pending)
        {
            ++Confirmed;
            pendingUntil = 0;
        }
        if (wasMounted && !mounted)
        {
            dismountedAt = now;
            retryAt = now + 3000;
        }
        wasMounted = mounted;
    }

    internal bool ProtectOpening(long now) => dismountedAt != 0 && now - dismountedAt is >= 0 and < 1000;

    // A target can step briefly out of melee range between two attacks.
    internal void Attacked(long now) => retryAt = Math.Max(retryAt, now + 1500);

    internal bool CanRequest(long now, bool busy) =>
        !busy && !wasMounted && !Pending && now >= retryAt;

    internal void Submitted(long now, bool accepted)
    {
        ++Attempts;
        if (accepted) pendingUntil = now + 2500;
        else
        {
            ++Rejected;
            retryAt = now + 3000;
        }
    }

    internal string Summary => !HasChecks ? "" : Environment.NewLine +
        $"PvP 自动骑乘　尝试 {Attempts}　确认上坐骑 {Confirmed}　本地拒绝 {Rejected}　未确认 {Unconfirmed}" +
        enemies.Describe("敌人") + resources.Describe("可攻击资源");
}
