using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using NativePlayer = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace Wayfinder;

internal enum QuestStatus
{
    Completed, Active, Confirmed, Estimated, SwitchJob, Level, Prerequisite, Locked, Pending, Unobtainable
}

internal sealed record CatalogQuest(uint Id, string Name, ushort Territory, int Level, uint Issuer,
    string IssuerName, Vector3 Position, bool Completed, bool Accepted, bool Repeatable, bool CanOffer,
    string Reason, string Category)
{
    internal uint IssuerLevel { get; init; }
    internal uint DutyEventId { get; init; }
    internal uint AvailableIcon { get; init; }
    internal uint RepeatIcon { get; init; }
    internal bool MatchesOfferIcon(uint icon) => icon != 0 && (icon == AvailableIcon || icon == RepeatIcon);
    internal bool WeaponTask { get; init; }
    // CanOffer allows listing and travel. A new interaction additionally
    // needs a matching local marker, verified again at the issuer.
    internal bool MarkerConfirmed { get; init; }
    internal bool PendingOffer { get; init; }
    internal bool OfferCandidate => CanOffer || PendingOffer;
    internal uint Expansion { get; init; }
    internal uint[] EligibleJobs { get; init; } = [];
    internal string JobDetail { get; init; } = "";
    // Reviews can withdraw an offer after evaluation. Keep the visible
    // status in sync with the same flags used to authorize an interaction.
    internal QuestStatus Status
    {
        get => Accepted ? QuestStatus.Active : Completed ? QuestStatus.Completed :
            CanOffer ? MarkerConfirmed ? QuestStatus.Confirmed : QuestStatus.Estimated :
            PendingOffer ? QuestStatus.Pending : field;
        init;
    } = QuestStatus.Locked;
}

// Static data is shared across snapshots. Journal entries, completion flags and
// map markers belong to one character and are only read on the framework thread.
internal sealed unsafe partial class QuestCatalog
{
    internal readonly record struct Profile(uint Job, int Level, uint FirstClass, uint Town,
        uint Expansion, uint Company, uint Rank, ushort Area)
    {
        internal CharacterProgress? Progress { get; init; }
    }

    internal sealed record Entry(Quest Row, CatalogQuest Item);
    private readonly Dictionary<uint, Entry> entries = [];
    private readonly List<Entry> order = [];
    private int indexed;
    private ulong owner;
    private Profile profile;
    private byte[] completion = [];
    private readonly Dictionary<uint, byte> active = [];
    private readonly HashSet<uint> done = [];
    private HashSet<uint> publishedDone = [];
    private Dictionary<uint, byte> publishedActive = [];
    private QuestSeries? series;
    internal string SeriesName(uint id) => series?.Name(id) ?? "";
    internal ReadOnlySpan<uint> ExtraPrerequisites(uint id) => series == null ? [] : series.Requirements(id);
    internal bool ExtraAlternatives(uint id) => series?.Alternatives(id) == true;
    private readonly Dictionary<uint, bool> excluded = [];
    private readonly List<CatalogQuest> staging = [];
    private Dictionary<(uint Id, uint Level), uint> markers = [];
    private readonly OfferReviews reviews = new();
    private int cursor;
    private bool scanning, markerFieldVisible, needsRefresh = true;
    private long pollAt;
    internal bool Ready { get; private set; }
    internal int Version { get; private set; }
    internal CatalogQuest[] Rows { get; private set; } = [];
    private IReadOnlySet<uint> blacklist = new HashSet<uint>();
    private CatalogQuest[]? automaticRows, nonWeaponRows;
    private bool automaticSkipWeapons;

    // A settings change invalidates decisions, not the character snapshot.
    // In particular, Version must not act as a new hand-in receipt here.
    internal void SetBlacklist(IReadOnlySet<uint> ids)
    {
        blacklist = ids;
        automaticRows = null;
        nextSteps.Clear();
        lastPlan = null;
    }

    internal static CatalogQuest[] WithoutWeapons(CatalogQuest[] rows) =>
        rows.Where(q=>!q.WeaponTask).ToArray();
    private CatalogQuest[] Candidates(bool skipWeapons) =>
        skipWeapons ? nonWeaponRows ??= WithoutWeapons(Rows) : Rows;
    internal CatalogQuest[] ForAutomation(bool skipWeapons)
    {
        if (blacklist.Count == 0) return Candidates(skipWeapons);
        if (automaticRows == null || automaticSkipWeapons != skipWeapons)
        {
            automaticRows = Candidates(skipWeapons).Where(q => !blacklist.Contains(q.Id)).ToArray();
            automaticSkipWeapons = skipWeapons;
        }
        return automaticRows;
    }
    internal void Refresh() { needsRefresh = true; pollAt = 0; }

    internal void SetOwner(ulong id)
    {
        if (owner == id) return;
        owner = id;
        Ready = scanning = false;
        Rows = [];
        automaticRows = nonWeaponRows = null;
        publishedDone.Clear();
        publishedActive.Clear();
        active.Clear();
        done.Clear();
        excluded.Clear();
        staging.Clear();
        markers.Clear();
        reviews.Clear();
        completion = [];
        profile = default;
        Version++;
        ResetPlanCache();
        Refresh();
    }

    internal void Update(IDataManager data, IPlayerState player, ulong ownerContentId, ushort area,
        long now, bool visible, bool fieldVisible = true, IUnlockState? unlocks = null)
    {
        SetOwner(ownerContentId);
        if (owner == 0 || !visible || area == 0 || now < pollAt || !player.IsLoaded ||
            player.ContentId != owner) return;
        var manager = QuestManager.Instance();
        var state = NativePlayer.Instance();
        if (manager == null || state == null || QuestManager.MemberFunctionPointers.IsQuestComplete == null ||
            manager->CompletedQuests.IsEmpty || player.Level <= 0 || player.ClassJob.RowId == 0) return;
        var sheet = data.GetExcelSheet<Quest>();
        if (indexed < sheet.Count)
        {
            var npcs = data.GetExcelSheet<ENpcResident>();
            var objects = data.GetExcelSheet<EObjName>();
            var end = Math.Min(indexed + 160, sheet.Count);
            for (; indexed < end; indexed++)
            {
                if (Describe(sheet.GetRowAt(indexed), npcs, objects) is not { } e) continue;
                entries.Add(e.Item.Id, e);
                order.Add(e);
            }
            return;
        }

        series ??= new QuestSeries(data.GetExcelSheet<QuestRedo>(), data.GetExcelSheet<QuestRedoChapterUI>(),
            data.GetExcelSheet<QuestAcceptAdditionCondition>(), sheet);
        var company = player.GrandCompany;
        var current = new Profile(player.ClassJob.RowId, player.Level, player.FirstClass.RowId,
            player.StartTown.RowId, state->MaxExpansion, company.RowId, company.RowId != 0 &&
            company.ValueNullable is { } gc ? player.GetGrandCompanyRank(gc) : 0u, area)
            { Progress = profile.Progress };
        var changed = current != profile || !manager->CompletedQuests.SequenceEqual(completion) || Changed(manager);
        if (changed || needsRefresh || !scanning && now >= progressAt)
        {
            current = current with { Progress = ReadProgress(data, player, unlocks, state, current) };
            progressAt = now + 2500;
        }
        if (changed || current.Progress != profile.Progress)
        {
            // Travelling to another objective in this batch must not reopen
            // an issuer that has already rejected the character.
            if (current != (profile with { Area = area, Progress = current.Progress })) reviews.Clear();
            profile = current;
            completion = manager->CompletedQuests.ToArray();
            active.Clear();
            foreach (ref readonly var work in manager->NormalQuests)
                if (work.QuestId != 0 && work.Sequence != 0) active[0x10000u | work.QuestId] = work.Sequence;
            needsRefresh = true;
        }
        if (fieldVisible != markerFieldVisible) needsRefresh = true;
        if (!scanning || needsRefresh)
        {
            var local = ReadMarkers(area);
            markerFieldVisible = fieldVisible;
            if (!needsRefresh && local.Count == markers.Count &&
                local.All(pair => markers.TryGetValue(pair.Key, out var icon) && pair.Value == icon))
            {
                pollAt = now + 750;
                return;
            }
            markers = local;
            done.Clear();
            staging.Clear();
            excluded.Clear();
            cursor = 0;
            scanning = true;
            needsRefresh = false;
        }
        // Read all completion flags before resolving prerequisite chains. No
        // half-built character snapshot is exposed to the UI or batch runner.
        if (cursor < sheet.Count)
        {
            var end = Math.Min(cursor + 768, sheet.Count);
            for (; cursor < end; cursor++)
            {
                var id = sheet.GetRowAt(cursor).RowId;
                if (id is > 0x10000 and <= 0x1FFFF && QuestManager.IsQuestComplete((ushort)id)) done.Add(id);
            }
            return;
        }
        var stop = Math.Min(cursor + 320, sheet.Count + order.Count);
        for (; cursor < stop; cursor++)
        {
            var e = order[cursor - sheet.Count];
            var icon = e.Item.Territory == area ? markers.GetValueOrDefault((e.Item.Id, e.Item.IssuerLevel)) : 0;
            var item = Evaluate(e, profile, entries, done, active, excluded, icon, series);
            staging.Add(reviews.Apply(item, icon, item.Territory == area && markerFieldVisible));
        }
        if (cursor < sheet.Count + order.Count) return;
        publishedDone = [.. done];
        publishedActive = new(active);
        Rows = staging.ToArray();
        automaticRows = nonWeaponRows = null;
        Version++;
        ResetPlanCache();
        Ready = true;
        scanning = false;
        pollAt = now + 750;
    }

    private bool Changed(QuestManager* manager)
    {
        var count = 0;
        foreach (ref readonly var work in manager->NormalQuests)
        {
            if (work.QuestId == 0 || work.Sequence == 0) continue;
            if (active.GetValueOrDefault(0x10000u | work.QuestId) != work.Sequence) return true;
            count++;
        }
        return count != active.Count;
    }

    internal void ReviewOffer(CatalogQuest entry, string reason, bool markerAbsent)
    {
        reviews.Record(entry.Id, reason, markerAbsent);
        // Invalidate the in-flight scan as well. A rejected offer must not
        // return via an older staged row or the filtered automation cache.
        Refresh();
    }

    internal static Entry? Describe(Quest q, ExcelSheet<ENpcResident> npcs, ExcelSheet<EObjName> objects)
    {
        // Three retired quests still have populated CN location and name rows.
        if (q.RowId is <= 0x10000 or > 0x1FFFF || (ushort)q.RowId is 487 or 1428 or 1429 ||
            q.Name.IsEmpty || q.IssuerStart.RowId == 0 || q.IssuerLocation.RowId == 0 ||
            q.IssuerLocation.ValueNullable is not { } location || location.Territory.RowId is 0 or > ushort.MaxValue)
            return null;
        var name = QuestInteraction.DisplayTitle(q.Name.ToString());
        if (name.Length == 0) return null;
        var issuer = q.IssuerStart.RowId;
        var actor = location.Type switch
        {
            8 => npcs.GetRowOrDefault(issuer)?.Singular.ToString(),
            45 => objects.GetRowOrDefault(issuer)?.Singular.ToString(),
            _ => null,
        };
        var category = q.JournalGenre.ValueNullable?.JournalCategory.ValueNullable?.Name.ToString();
        var icons = OfferIcons(q);
        var item = new CatalogQuest(q.RowId, name, (ushort)location.Territory.RowId, q.ClassJobLevel[0],
            issuer, actor?.Trim() ?? "", new(location.X, location.Y, location.Z), false, false,
            q.IsRepeatable, false, "", string.IsNullOrWhiteSpace(category) ? "其他任务" : category.Trim())
        {
            IssuerLevel = location.RowId, AvailableIcon = icons.Available, RepeatIcon = icons.Repeat,
            WeaponTask = WeaponQuests.Includes(q), Expansion = q.Expansion.RowId
        };
        return new(q, item);
    }

    // The early storyline uses separate variants for the three starting
    // cities and eight starting classes. Exclude only impossible branches.
    private static bool DifferentStart(Quest row, Profile p)
    {
        if (row.Expansion.RowId > p.Expansion) return true;
        var id = (ushort)row.RowId;
        var town = id switch { 107 => 1, 39 => 2, 594 => 3, _ => 0 };
        if (town != 0 && p.Town != 0 && p.Town != town) return true;
        if (p.FirstClass == 0) return false;
        var initial = id switch
        {
            568 or 253 => 1, 569 or 533 => 2, 108 or 311 => 3, 85 or 23 => 4,
            123 or 21 => 5, 124 or 22 => 6, 570 or 345 => 7, 109 or 453 => 26, _ => 0,
        };
        if (initial != 0) return p.FirstClass != initial;
        return id is >= 177 and <= 183 && p.FirstClass == id - 176 || id == 451 && p.FirstClass == 26;
    }

    private static bool Excluded(Entry e, Profile p, Dictionary<uint, Entry> entries, HashSet<uint> done,
        Dictionary<uint, byte> active, Dictionary<uint, bool> cache, QuestSeries series)
    {
        var q = e.Row;
        if (cache.TryGetValue(q.RowId, out var known)) return known;
        if (done.Contains(q.RowId) || active.ContainsKey(q.RowId)) return false;
        if (DifferentStart(q, p)) return cache[q.RowId] = true;
        int locks = 0, taken = 0;
        foreach (var prerequisite in q.QuestLock)
        {
            if (prerequisite.RowId == 0) continue;
            locks++;
            if (active.ContainsKey(prerequisite.RowId) || done.Contains(prerequisite.RowId)) taken++;
        }
        if (locks > 0 && (q.QuestLockJoin == 2 ? taken > 0 : taken == locks))
            return cache[q.RowId] = true;

        cache[q.RowId] = false; // A cycle cannot prove permanent exclusion.
        int count = 0, impossible = 0;
        foreach (var prev in q.PreviousQuest)
        {
            if (prev.RowId == 0) continue;
            count++;
            if (entries.TryGetValue(prev.RowId, out var parent) && Excluded(parent, p, entries, done, active, cache, series))
                impossible++;
        }
        if (count > 0 && (q.PreviousQuestJoin == 2 ? impossible == count : impossible > 0))
            return cache[q.RowId] = true;
        var extra = series.Requirements(q.RowId);
        impossible = 0;
        foreach (var id in extra)
            if (entries.TryGetValue(id, out var parent) && Excluded(parent, p, entries, done, active, cache, series))
                impossible++;
        return cache[q.RowId] = extra.Length > 0 && (series.Alternatives(q.RowId) ? impossible == extra.Length : impossible > 0);
    }

    internal static bool Prerequisites(Quest q, HashSet<uint> done, Dictionary<uint, byte> active)
    {
        int count = 0, matched = 0;
        for (int i = 0; i < q.PreviousQuest.Count; i++)
        {
            var id = q.PreviousQuest[i].RowId;
            if (id == 0) continue;
            count++;
            if (done.Contains(id) || i == 0 && q.Unknown7 != 0 && active.GetValueOrDefault(id) >= q.Unknown7)
                matched++;
        }
        return count == 0 || (q.PreviousQuestJoin == 2 ? matched > 0 : count == matched);
    }

    internal static CatalogQuest Evaluate(Entry e, Profile p, Dictionary<uint, Entry> entries,
        HashSet<uint> done, Dictionary<uint, byte> active, Dictionary<uint, bool> excluded, uint icon, QuestSeries series)
    {
        var q = e.Row;
        var item = e.Item;
        var completed = done.Contains(item.Id);
        var accepted = active.ContainsKey(item.Id);
        var jobs = CheckJobs(q, p);
        if (completed || accepted) return item with
        {
            Completed = completed, Accepted = accepted, Reason = accepted ? "已接取" : "已完成",
            EligibleJobs = jobs.Eligible, JobDetail = jobs.Detail
        };
        if (Excluded(e, p, entries, done, active, excluded, series))
            return item with { Status = QuestStatus.Unobtainable, Reason = item.Expansion > p.Expansion ?
                "超出角色资料片范围" : DifferentStart(q, p) ? "角色的起始城市或初始职业不符" :
                q.QuestLock.Any(x => x.RowId != 0 && (done.Contains(x.RowId) || active.ContainsKey(x.RowId))) ?
                "互斥任务已接取或已完成" : "角色无法取得此前置分支" };
        item = item with { EligibleJobs = jobs.Eligible, JobDetail = jobs.Detail };

        if (item.IssuerName.Length == 0 || item.Position == default || !float.IsFinite(item.Position.LengthSquared()) ||
            q.IssuerLocation.ValueNullable is not { Type: 8 or 45 } level || level.Object.RowId != item.Issuer)
            return item with { PendingOffer = true, Reason = "待确认发放人" };

        // A local icon belongs to a specific quest and issuer location. Missing
        // evidence is different from a marker explicitly showing it is locked.
        var localIcon = item.Territory == p.Area ? icon : 0;
        if (item.MatchesOfferIcon(localIcon) && jobs.Eligible.Length > 0 && jobs.Eligible[0] == p.Job)
            return item with { CanOffer = true, MarkerConfirmed = true, Reason = "已核实接取地点与可接标记" };

        var ordinary = Prerequisites(q, done, active);
        if (!series.Ready(q.RowId, done))
        {
            var missing = new List<string>();
            foreach (var id in series.Requirements(q.RowId))
                if (!done.Contains(id)) missing.Add($"「{entries.GetValueOrDefault(id)?.Item.Name ?? $"任务 #{id}"}」");
            var need = series.Alternatives(q.RowId) ? "需完成任一额外前置" : "需完成额外前置";
            var reason = need + string.Join("、", missing);
            // Preserve a real job or level limit even when an additional
            // storyline is missing. The tree still displays both requirements.
            if (ordinary && jobs.Eligible.Length == 0)
                return item with { Status = jobs.UnderLevel ? QuestStatus.Level : QuestStatus.Locked,
                    Reason = (jobs.UnderLevel ? $"需达到 {item.Level} 级" : "职业不符") + "，另" + reason };
            return item with { Status = QuestStatus.Prerequisite,
                Reason = ordinary ? reason : $"前置任务未满足，另{reason}" };
        }
        if (!ordinary) return item with { Status = QuestStatus.Prerequisite, Reason = "前置任务未满足" };
        if (q.GrandCompany.RowId != 0 && q.GrandCompany.RowId != p.Company)
            return item with { Reason = $"需加入{q.GrandCompany.ValueNullable?.Name.ToString() ?? "指定大国防联军"}" };
        if (q.GrandCompanyRank.RowId > p.Rank)
            return item with { Reason = $"军衔需达到第 {q.GrandCompanyRank.RowId} 级，当前第 {p.Rank} 级" };

        if (jobs.Eligible.Length == 0)
            return item with { Status = jobs.UnderLevel ? QuestStatus.Level : QuestStatus.Locked,
                Reason = jobs.UnderLevel ? "等级不符" : "职业不符" };
        if (series.CheckLinks(q.RowId, p.Progress?.Links) is { } unlock)
            return item with { PendingOffer = unlock.Pending, Reason = unlock.Reason };
        if (ExtraRequirements(q, p.Progress) is { } gate)
            return item with { PendingOffer = gate.Pending, Reason = gate.Reason };
        var needsJob = jobs.Eligible[0] != p.Job;
        var red = localIcon != 0 && localIcon == OfferIcons(q).Locked;
        if (localIcon != 0 && (!needsJob || !red)) return item with { Reason = "地图标记不可接" };
        var pending = UnresolvedCondition(e, needsJob && red);
        if (needsJob)
            return pending != null ? item with { PendingOffer = true, Reason = pending } :
                item with { Status = QuestStatus.SwitchJob, Reason = "切换符合条件的职业后复核" };
        return pending != null ? item with { PendingOffer = true, Reason = pending } :
            item with { CanOffer = true, Reason = "角色条件已满足，接取前还会核对现场标记和发放人" };
    }

    private static string? UnresolvedCondition(Entry entry, bool switchAtLock)
    {
        var q = entry.Row;
        if (q.Festival.RowId != 0 || q.FestivalBegin != 0 || q.FestivalEnd != 0) return "待确认活动开放";
        if (q.DailyQuestPool != 0 || q.RepeatIntervalType != 0) return "待确认本期接取资格";
        if (q.IsHouseRequired) return "待确认住宅条件";
        if (q.BellStart != 0 || q.BellEnd != 0) return "待确认任务开放时段";
        if (q.SatisfactionNpc.RowId != 0) return q.SatisfactionLevel > 0 ?
            $"待确认老主顾满意度是否达到 {q.SatisfactionLevel} 级" : "待确认老主顾解锁条件";
        if (entry.Item.AvailableIcon == 0) return "缺少对应的可接图标，待核实接取方式";
        // The four CN deep dungeon journals include floor-dependent steps.
        // Unclassified unlocks may also use an entrance NPC as a service.
        if (q.JournalGenre.RowId is >= 103 and <= 106) return "待核实深层迷宫进度与接取标记";
        // A local red unlock for crafting/gathering (e.g. 70539) can
        // suggest a job change, but never authorize a service interaction.
        if (q.JournalGenre.RowId == 0 && q.EventIconType.RowId is 8 or 10 &&
            !(switchAtLock && q.ClassJobCategory0.RowId == 35))
            return "待核实特殊解锁任务的接取标记";
        return null;
    }

    private static bool Includes(ClassJobCategory c, uint job) => job switch
    {
        1 => c.GLA, 2 => c.PGL, 3 => c.MRD, 4 => c.LNC, 5 => c.ARC, 6 => c.CNJ, 7 => c.THM,
        8 => c.CRP, 9 => c.BSM, 10 => c.ARM, 11 => c.GSM, 12 => c.LTW, 13 => c.WVR, 14 => c.ALC,
        15 => c.CUL, 16 => c.MIN, 17 => c.BTN, 18 => c.FSH, 19 => c.PLD, 20 => c.MNK, 21 => c.WAR,
        22 => c.DRG, 23 => c.BRD, 24 => c.WHM, 25 => c.BLM, 26 => c.ACN, 27 => c.SMN, 28 => c.SCH,
        29 => c.ROG, 30 => c.NIN, 31 => c.MCH, 32 => c.DRK, 33 => c.AST, 34 => c.SAM, 35 => c.RDM,
        36 => c.BLU, 37 => c.GNB, 38 => c.DNC, 39 => c.RPR, 40 => c.SGE, 41 => c.VPR, 42 => c.PCT,
        43 => c.Unknown0, // CN ClassJobCategory 203 (驯兽师)
        _ => false,
    };
}
