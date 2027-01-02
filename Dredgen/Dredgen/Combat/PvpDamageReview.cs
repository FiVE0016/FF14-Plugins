using System.Numerics;

namespace LocalToolkit;

// Per match, framework thread only. Never infer an illegal cast from a single
// impact position, a missing object, or a remote player's local request counter.
internal sealed partial class PvpDamageReview
{
    internal readonly record struct Actor(uint Job, Vector3 Position, float Radius, bool Alive = true,
        uint Owner = 0, bool Covered = false)
    {
        internal bool Player => PvpTargetPolicy.BasicAttack(Job) != 0 && Owner == 0;
        internal bool Usable => Player && Alive && !Covered && Radius is > 0 and <= 3 && float.IsFinite(Position.LengthSquared());
    }
    internal readonly record struct Skill(string Name, uint Job, int Range, string Method, bool Direct, int CastMs = 0, bool Timed = true);
    internal readonly record struct Hit(long At, uint Source, uint Target, uint Action, uint Global,
        int Damage, uint Main, int Targets = 1, int Slots = 1, int Effect = 3, int Index = 0);
    internal static int Damage(int type, int value, int param3, int param4) =>
        type is 3 or 5 or 6 && (param4 & 0x80) == 0
            ? value + ((param4 & 0x40) == 0 ? 0 : param3 << 16) : 0;

    private const int History = 48, MaxGap = 240, Margin = 8, MaxEvidence = 8;
    private readonly (long At, Dictionary<uint, Actor> Actors)[] frames = new (long, Dictionary<uint, Actor>)[History];
    private int head = -1, length;
    private readonly Dictionary<(uint Id, uint Job), Participant> people = [];
    private readonly Dictionary<string, int> excluded = [];
    private readonly HashSet<(uint, uint, int)> seen = [];
    private readonly Queue<(uint, uint, int)> recent = [];
    private int hits, eligible, unidentified, nonPlayers;
    internal int Marked { get; private set; }
    internal int Clues { get; private set; }
    internal int Duplicates { get; private set; }

    internal Dictionary<uint, Actor> Frame(long at)
    {
        head = (head + 1) % History;
        length = Math.Min(length + 1, History);
        ref var frame = ref frames[head];
        frame.At = at;
        frame.Actors ??= new(96);
        frame.Actors.Clear();
        return frame.Actors;
    }

    // Look backwards from the receipt, never using newer positions in a queued hit.
    private int Latest(long at)
    {
        for (int i = 0; i < length; ++i)
        {
            var age = at - frames[(head + History - i) % History].At;
            if (age >= 0) return age <= MaxGap ? i : -1;
        }
        return -1;
    }

    private readonly record struct Distance(float Edge, float Minimum, int Age, int Span, int Samples);
    private bool Window(Hit h, Skill skill, int start, Actor source, Actor target, out Distance distance)
    {
        distance = default;
        var next = h.At;
        var minimum = float.MaxValue;
        var previousSource = source;
        var previousTarget = target;
        for (int i = start; i < length; ++i)
        {
            var (at, actors) = frames[(head + History - i) % History];
            if (next - at is < 0 or > MaxGap ||
                !actors.TryGetValue(h.Source, out var a) || !actors.TryGetValue(h.Target, out var b) ||
                a.Job != source.Job || b.Job != target.Job || !a.Usable || !b.Usable ||
                Vector3.DistanceSquared(a.Position, previousSource.Position) > 36 ||
                Vector3.DistanceSquared(b.Position, previousTarget.Position) > 36) return false;
            var range = PvpAttackRange.Measure(b.Position - a.Position, a.Radius + b.Radius);
            if (!range.Valid) return false;
            minimum = Math.Min(minimum, range.FlatEdge);
            if (i == start) distance = new(range.FlatEdge, minimum, (int)(h.At - at), 0, 1);
            if (h.At - at >= 1500 + skill.CastMs)
            {
                distance = distance with { Minimum = minimum, Span = (int)(h.At - at), Samples = i - start + 1 };
                return true;
            }
            previousSource = a;
            previousTarget = b;
            next = at;
        }
        return false;
    }

    private Participant Person(uint id, uint job)
    {
        if (!people.TryGetValue((id, job), out var person))
            people[(id, job)] = person = new(people.Count + 1, job);
        return person;
    }

    private sealed class Participant(int number, uint job)
    {
        internal readonly int Number = number;
        internal readonly uint Job = job;
        internal bool Marked;
        internal int Valid;
        internal Hit? Previous;
        internal readonly Dictionary<string, Series> Reasons = [];
    }
    private sealed class Series
    {
        internal int Count;
        internal readonly List<Proof> Examples = [];
        internal long Last;
    }
    private readonly record struct Proof(Hit Hit, Skill Skill, int Victim, uint VictimJob, Distance Range, Hit? Prior);

    private void Flag(Participant player, string why, Proof proof, bool score = true)
    {
        if (!player.Reasons.TryGetValue(why, out var group)) player.Reasons[why] = group = new();
        if (group.Count != 0 && proof.Hit.At - group.Last < 3000) return; // one burst, one observation
        group.Last = proof.Hit.At;
        ++Clues;
        ++group.Count;
        if (group.Examples.Count < MaxEvidence) group.Examples.Add(proof);
        if (score && group.Count >= 3 && !player.Marked) { player.Marked = true; ++Marked; }
    }

    private void Exclude(string why) => excluded[why] = excluded.GetValueOrDefault(why) + 1;

    internal void Observe(Hit h, Skill skill)
    {
        if (h.Damage <= 0 || h.Source == h.Target || h.Source is 0 or 0xE0000000 || h.Target is 0 or 0xE0000000) return;
        if (h.Global != 0)
        {
            // Distinct slots may legitimately hit the same actor (multi-hit or cover).
            var key = (h.Source, h.Global, h.Index);
            if (!seen.Add(key)) { ++Duplicates; return; }
            recent.Enqueue(key);
            if (recent.Count > 8192) seen.Remove(recent.Dequeue());
        }
        ++hits;
        var start = Latest(h.At);
        if (start < 0) { Exclude("位置采样过期"); return; }
        var current = frames[(head + History - start) % History].Actors;
        if (!current.TryGetValue(h.Target, out var target) || !target.Player) { ++nonPlayers; return; }
        if (!current.TryGetValue(h.Source, out var source)) { ++unidentified; Example("来源不可见", h, skill, null); return; }
        if (!source.Player)
        {
            var kind = source.Owner is 0 or 0xE0000000 ? "场景或非玩家" : "召唤物或部署物";
            Exclude(kind);
            Example(kind, h, skill, null);
            return;
        }
        var edge = PvpAttackRange.Measure(target.Position - source.Position, target.Radius + source.Radius);
        var skip = !skill.Direct ? skill.Method :
            h.Global == 0 ? "无全局序号" :
            h.Main != h.Target || h.Targets != 1 || h.Slots != 1 ? "副目标、多目标或多段" :
            source.Covered || target.Covered ? "保护或伤害转移" : null;
        if (skip != null)
        {
            Exclude(skip);
            Example(skip, h, skill, edge.Valid ? edge.FlatEdge : null);
            return;
        }
        if (!Window(h, skill, start, source, target, out var range))
        {
            Exclude("观察不足、转移、位移跳变或换职");
            return;
        }

        ++eligible;
        var actor = Person(h.Source, source.Job);
        var victim = Person(h.Target, target.Job);
        ++actor.Valid;
        var proof = new Proof(h, skill, victim.Number, target.Job, range, null);
        if (source.Job != skill.Job)
        {
            Flag(actor, "来源职业与专属技能不符", proof);
            actor.Previous = null;
            return; // no reliable range or timing model for a different job
        }
        if (range.Minimum > skill.Range + Margin) Flag(actor, "连续采样超距", proof);
        // Receipt spacing is not actual server recast time. Never combine a
        // cast, a secondary action, a duplicate packet or overlapping pairs.
        if (skill.Timed && skill.CastMs == 0 && actor.Previous is { } last && h.Global != last.Global &&
            h.At - last.At is > 0 and < 450)
        {
            Flag(actor, "瞬发公共冷却技能回执过密", proof with { Prior = last });
            actor.Previous = null;
        }
        else if (skill.Timed) actor.Previous = skill.CastMs == 0 ? h : null;
        // Informational only. Buffs, mitigation and other modifiers are not reconstructed.
        if (h.Damage >= 30000) Flag(actor, "单体直伤单段达到三万（仅留样）", proof, false);
    }
}
