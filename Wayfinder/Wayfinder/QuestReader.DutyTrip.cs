using System.Numerics;

namespace Wayfinder;

// These markers are events, not journal entries. They never consume a
// journal slot, acquire a completion bit or count towards quest progress.
internal sealed partial class MapSweep
{
    private readonly Dictionary<uint, CatalogQuest> services = [];
    private readonly Dictionary<uint, (long Until, int Count)> postponed = [];
    private readonly HashSet<uint> visited = [];
    private readonly List<(uint Id, string Text)> outcomes = [];
    internal IReadOnlyList<(uint Id, string Text)> DutyResults => outcomes;
    internal int Opened { get; private set; }

    internal void RememberDuties(CatalogQuest[] current)
    {
        services.Clear();
        foreach (var item in current)
            if (item.Territory == Area && item.DutyEventId != 0 && item.MarkerConfirmed)
                services[item.Id] = item;
    }

    internal CatalogQuest? PrioritizeDuty(CatalogQuest? normal, Vector3 position, ushort zone, bool enabled,
        bool room, long now)
    {
        if (!enabled || normal?.Accepted == true) return normal;
        var here = zone == Area;
        var service = services.Values.Where(q => !visited.Contains(q.DutyEventId) &&
            postponed.GetValueOrDefault(q.Id).Until <= now && q.Issuer != 0 &&
            q.Position != default && Expedition.Valid(q.Position))
            .MinBy(q => here ? Vector3.DistanceSquared(position, q.Position) : q.Id);
        if (service == null) return normal;
        if (room && normal is { MarkerConfirmed: true } && here &&
            Vector3.DistanceSquared(position, normal.Position) <= Vector3.DistanceSquared(position, service.Position))
            return normal;
        return service;
    }

    internal void PostponeDuty(CatalogQuest item, long now)
    {
        var count = postponed.GetValueOrDefault(item.Id).Count + 1;
        postponed[item.Id] = (now + AcceptedBatch.RetryDelay(count), count);
    }

    internal bool WaitingDuty => services.Values.Any(q => !visited.Contains(q.DutyEventId) &&
        postponed.ContainsKey(q.Id));

    internal void RecordDuty(CatalogQuest item, int count, string reason)
    {
        if (!visited.Add(item.DutyEventId)) return;
        postponed.Remove(item.Id);
        Opened += count;
        outcomes.Add((item.Id, $"「{item.IssuerName}」 · {reason}"));
    }
}

// A visit binds callbacks to the exact actor and CustomTalk selected at the
// marker. Only confirmed instance unlocks are counted, never a submitted click.
internal sealed class DutyVisit(DutyOffer offer, ulong owner, ulong actor, long now)
{
    internal readonly DutyOffer Offer = offer;
    internal readonly DutyUnlockRun.Key Binding =
        new(owner, offer.Item.Territory, actor, offer.Item.Issuer, offer.EventId);
    internal long Started = now;
    internal long QuietSince;
    internal long EmptySince;
    internal bool Entered;
    internal bool SubmenuSent;
    internal bool ExitSent;
    internal bool Uncertain;
    internal DutyScript? Script;
    internal bool SawMenu, SawCandidates, SawTalk, NoContent;
    internal string LastObservation = "";
    internal bool StoryActive;
    internal ulong InitialTarget;
    internal readonly HashSet<int> Replies = [];
    private int reading, advanced;
    private long readingSince, advancedAt;

    internal void StartConversation(long now)
    {
        Started = now;
        QuietSince = EmptySince = 0;
        Entered = SubmenuSent = ExitSent = StoryActive = false;
        reading = advanced = 0;
        advancedAt = 0;
        Replies.Clear();
        LastObservation = "";
    }

    internal void PauseReading() => reading = 0;
    internal bool CanAdvance(int page, int delay, long now, bool rapid = false)
    {
        if (reading != page) { reading = page; readingSince = now; }
        if (page == 0 || page == advanced) return false;
        return rapid ? QuestInteraction.Stable(true, now - readingSince, now - advancedAt) :
            now - readingSince >= delay;
    }

    internal void Advanced(int page, long now)
    {
        advanced = page;
        advancedAt = now;
    }
    internal bool AlreadyAdvanced(int page) => advanced == page;

    // CustomTalk can clear both EventState slots while its own Talk is still
    // on screen. A visit was entered through a verified live marker and actor.
    // Never infer an owner from proximity or an old selection alone.
    internal bool Owns(uint first, uint second, bool conflict, bool linked, bool evidence)
    {
        if (conflict || !Matches(Binding) || first != 0 && first != Binding.Event ||
            second != 0 && second != Binding.Event) return false;
        return linked || first == Binding.Event || second == Binding.Event || evidence;
    }

    internal bool PageEvidence(string a, string b)
    {
        var name = Offer.Item.IssuerName;
        return name.Length != 0 && (a == name && b.Length != 0 || b == name && a.Length != 0) ||
            Script != null && (Script.Contains(a) || Script.Contains(b));
    }

    internal string Result => Count > 0 ? $"游戏已确认解锁 {Count} 个副本。" :
        NoContent ? "对方表示当前没有可解锁的内容。" :
        SawCandidates ? "菜单内没有已确认可用且尚未解锁的副本。" :
        SawMenu ? "对话菜单中未核实到对应的副本选项。" :
        SawTalk ? "本次对话结束，未出现可核实的解锁菜单。" :
        "未核实到解锁对话或菜单。";
    private readonly HashSet<uint> opened = [];
    internal int Count => opened.Count;
    internal bool Matches(DutyUnlockRun.Key key) => key == Binding && key.Actor != 0 &&
        key.Event == Offer.Item.DutyEventId && key.Event != 0;
    internal bool Allows(uint instance) => !opened.Contains(instance) && instance != 0 &&
        Offer.Choices.Any(o => o.Instance == instance);
    internal void Confirm(uint instance)
    {
        if (Allows(instance)) opened.Add(instance);
    }

    internal static int Submenu(string[] labels, uint disabled, string title)
    {
        if (labels.Length is 0 or > 32 || string.IsNullOrWhiteSpace(title) ||
            title is "取消" or "离开" or "对话" or "返回") return -1;
        var row = Array.IndexOf(labels, title);
        return row >= 0 && row == Array.LastIndexOf(labels, title) && (disabled & (1u << row)) == 0 ? row : -1;
    }
}
