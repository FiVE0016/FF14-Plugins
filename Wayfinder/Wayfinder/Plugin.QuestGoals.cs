namespace Wayfinder;

public sealed partial class Plugin
{
    private sealed record QuestGoal(uint Id, string Name, uint GuideId, bool ChangeJob)
    {
        internal bool Guide => GuideId != 0;
    }
    private QuestGoal? questTarget;
    private CatalogQuest? changingFor;
    private uint switchedFor;
    private long changeStarted;
    private bool afterGoalHandIn;
    private CatalogQuest? PendingGoalOffer()
    {
        if (!afterGoalHandIn || questTarget is not { Guide: false } target || sweep == null) return null;
        var next = catalog.PlanNext(target.Id, options.SkipWeaponQuests, options.QuestJobSwitch);
        if (next == null || !sweep.Eligible(next) || next.Territory != zone) return null;
        return next.Accepted || next.MarkerConfirmed && QuestCatalog.AvailableHere(next, zone) ? next : null;
    }
    private bool GuideToIssuer => guideDuty || questTarget?.Guide == true;
    private sealed record MapResult(ulong Owner, string Title, (uint Id, string Text)[] Remaining)
    {
        internal string[] Services { get; init; } = [];
    }
    private MapResult? mapResult;

    private void StartGoal(CatalogQuest target, bool guide, bool changeJob = false)
    {
        if (Executing || disposed || !catalog.Ready || catalogArea == 0 || catalogOwner == 0 ||
            catalogOwner != identity.ContentId || catalogArea != client.TerritoryType ||
            target.Completed || IsBlacklisted(target.Id) || catalog.Find(target.Id) != target) return;
        // A guide click is for the displayed destination only. It must not
        // silently start travelling to a different branch if the journal changes.
        var destination = guide ? catalog.Plan(target.Id, false, true).Next?.Id ?? 0 : 0;
        if (guide && destination == 0) return;
        var goal = new QuestGoal(target.Id, target.Name, destination, changeJob);
        StartMap(goal);
    }

    // A guide may lead to the next objective of an already accepted quest.
    // It must never turn into an acceptance session or launch a batch.
    private void LeadAccepted(QuestEntry accepted)
    {
        StopMap();
        EndQuestJob(false);
        ResetAcceptance();
        filter = "";
        Select(accepted.Id);
        StartChecked(RouteMode.Lead);
    }

    private bool ChangeForQuest(CatalogQuest item, long now)
    {
        if (questJobs is not { Submitted: true } && !item.EligibleJobs.Contains(identity.ClassJob.RowId))
        {
            var current = catalog.Find(item.Id);
            if (!options.QuestJobSwitch ||
                questTarget is { } target && catalog.PlanNext(target.Id, !target.Guide && options.SkipWeaponQuests, true)?.Id != item.Id ||
                reader.Completed(item.Id) || journal.Any(q => q.Id == item.Id) ||
                current?.Status != QuestStatus.SwitchJob || !item.EligibleJobs.SequenceEqual(current.EligibleJobs))
            {
                questJobs?.CancelPending();
                changingFor = null;
                waitVersion = catalog.Version;
                mapWait = now;
                catalog.Refresh();
                return false;
            }
        }
        if (ride.Flying)
        {
            changeStarted = now;
            mapStatus = "等待落地后切换职业。";
            return false;
        }
        if (now - changeStarted > 30000 && questJobs is not { Submitted: true })
        {
            questJobs?.CancelPending();
            changingFor = null;
            var reason = $"「{item.Name}」的套装或换装条件尚未就绪。";
            if (questTarget != null)
            {
                mapStatus = reason + "稍后重新核对。";
                mapTick = now + 3000;
            }
            else sweep!.Skip(item.Id, reason);
            return false;
        }
        if (ride.Mounted || ride.Pending)
        {
            if (ride.Dismount(now) == TravelState.Blocked) mapStatus = ride.Status;
            return false;
        }
        var result = EnsureQuestJob(item.EligibleJobs, now, out var status);
        mapStatus = $"「{item.Name}」 · {status}";
        if (result == QuestJobResult.Waiting || QuestJobInterruption != null) return false;
        changingFor = null;
        if (result == QuestJobResult.Blocked)
        {
            sweep!.Skip(item.Id, status);
            if (questTarget != null) FinishMap(mapStatus);
            else Note(mapStatus);
            return false;
        }
        // The old character snapshot cannot authorize an offer after a switch.
        switchedFor = item.Id;
        waitVersion = catalog.Version;
        mapWait = now;
        catalog.Refresh();
        mapStatus = $"已切换职业，重新核对「{item.Name}」的接取条件。";
        return false;
    }

    private bool ChooseQuest(MapSweep plan, long now)
    {
        afterGoalHandIn = false;
        if (singleDuty != null) return RouteDuty(singleDuty, now);
        if (changingFor != null) return ChangeForQuest(changingFor, now);
        var rows = catalog.ForAutomation(options.SkipWeaponQuests);
        var switched = switchedFor;
        switchedFor = 0;
        if (switched != 0 && catalog.Find(switched) is { Accepted: false, CanOffer: false, Completed: false } failed)
        {
            if (now - mapWait < 2500)
            {
                switchedFor = switched;
                waitVersion = catalog.Version;
                catalog.Refresh();
                mapTick = now + 450;
                return false;
            }
            var reason = $"切换职业后未确认可接「{failed.Name}」 · {failed.Reason}";
            plan.Skip(switched, reason);
            if (questTarget != null) { FinishMap(reason); return false; }
        }

        CatalogQuest? nextQuest;
        if (questTarget is { } target)
        {
            if (reader.Completed(target.Id) || catalog.Find(target.Id)?.Completed == true)
            {
                FinishMap($"已完成「{target.Name}」。");
                return false;
            }
            var path = catalog.Plan(target.Id, !target.Guide && options.SkipWeaponQuests, target.Guide || options.QuestJobSwitch);
            if (target.Guide && path.Next is { } destination && destination.Id != target.GuideId)
            {
                FinishMap("任务进度已变化，本次带路结束。");
                return false;
            }
            nextQuest = path.Next;
            if (nextQuest == null)
            {
                if (path.BlockedByBlacklist) { FinishMap(path.Reason); return false; }
                if (WaitForUpdates(plan, rows, now)) return false;
                if (path.Rows.Any(row => !row.Satisfied && catalog.Find(row.Id)?.Status == QuestStatus.Pending))
                {
                    mapStatus = $"保留目标 · {path.Reason}";
                    mapTick = now + 1500;
                    return false;
                }
                FinishMap(path.Reason);
                return false;
            }
            if (plan.Shelved(nextQuest.Id))
            {
                FinishMap($"「{nextQuest.Name}」需手动完成当前阶段，已保留进度。");
                return false;
            }
            if (!plan.Eligible(nextQuest))
            {
                if (WaitForUpdates(plan, rows, now)) return false;
                FinishMap(plan.Skipped(nextQuest.Id) ?? $"「{nextQuest.Name}」暂时无法继续，等待新的任务记录或现场标记。");
                return false;
            }
        }
        else
        {
            if (zone == plan.Area)
            {
                plan.Remember(rows);
                plan.RememberDuties(catalog.DutyOffers);
            }
            var acquired = plan.Accepted(rows, journal);
            if (acquired.Length > 0)
            {
                firstEmptyScan = 0;
                StartRound([acquired[0]]);
                return false;
            }
            nextQuest = plan.Next(rows, journal, position, zone);
            nextQuest = plan.PrioritizeDuty(nextQuest, position, zone, options.AutoUnlockDuties,
                nextQuest == null || QuestInteraction.JournalHasRoom(), now);
            if (nextQuest is { DutyEventId: > 0 }) return RouteDuty(nextQuest, now);
            if (nextQuest == null)
            {
                nextQuest = plan.Additional(rows, options.QuestJobSwitch, options.MapPrerequisites && options.CrossZones,
                    id => catalog.PlanNext(id, options.SkipWeaponQuests, options.QuestJobSwitch)).FirstOrDefault();
            }
            if (nextQuest == null)
            {
                if (WaitForUpdates(plan, rows, now)) return false;
                FinishMap("当前没有其他可自动推进的任务。");
                return false;
            }
        }
        firstEmptyScan = 0;
        var accepted = journal.FirstOrDefault(q => q.Id == nextQuest.Id);
        if (accepted != null)
        {
            if (GuideToIssuer) LeadAccepted(accepted);
            else StartRound([accepted]);
            return false;
        }
        if (nextQuest.Accepted || reader.Completed(nextQuest.Id))
        {
            mapStatus = "任务状态已变化，重新核对进度。";
            waitVersion = catalog.Version;
            mapWait = now;
            catalog.Refresh();
            return false;
        }
        if (nextQuest.Territory != zone && !options.CrossZones)
        {
            var reason = $"「{nextQuest.Name}」需要前往{Region(nextQuest.Territory)}，当前未允许自动换区。";
            if (questTarget != null) FinishMap(reason);
            else plan.Skip(nextQuest.Id, reason);
            return false;
        }
        if (!GuideToIssuer && !QuestInteraction.JournalHasRoom())
        {
            mapStatus = "等待任务日志有空位，保留现有任务。";
            mapTick = now + 1500;
            return false;
        }
        if (nextQuest.Status == QuestStatus.SwitchJob && questTarget is not { Guide: true, ChangeJob: false })
        {
            if (!options.QuestJobSwitch || nextQuest.EligibleJobs.Length == 0)
            {
                if (questTarget != null) FinishMap("需切换职业，请核对设置与可用套装。");
                else plan.Skip(nextQuest.Id, "需切换职业");
                return false;
            }
            changeStarted = now;
            changingFor = nextQuest;
            return ChangeForQuest(nextQuest, now);
        }
        if (!plan.TryOffer(nextQuest.Id)) { mapTick = now + 1000; return false; }
        seeking = nextQuest;
#if JOURNAL
        WayJournal.Note("选择地图任务", $"任务 {nextQuest.Id} 目标 {questTarget?.Id ?? 0} 仅带路 {GuideToIssuer}");
#endif
        ResetAcceptance();
        mapWait = now;
        mapStatus = $"{(GuideToIssuer ? "仅带路" : "寻找发放人")} · {seeking.Name}";
        Note(mapStatus);
        return true;
    }

    private bool WaitForUpdates(MapSweep plan, CatalogQuest[] rows, long now)
    {
        if (firstEmptyScan == 0) firstEmptyScan = now;
        if (plan.CanRetry)
        {
            var retry = plan.Revisit(rows, journal, reader.Completed, now, zone, questTarget != null || options.MapPrerequisites);
            mapStatus = retry ? "复核可继续的任务。" : "保留未完成项，稍后自动复核。";
            mapTick = now + (retry ? 200 : 1500);
            return true;
        }
        if (options.AutoUnlockDuties && questTarget == null && plan.WaitingDuty)
        {
            mapStatus = "保留未完成的副本解锁入口，稍后核对现场。";
            mapTick = now + 1500;
            return true;
        }
        if (now - firstEmptyScan >= 2500) return false;
        mapStatus = "复核任务进度和接取条件。";
        waitVersion = catalog.Version;
        mapWait = now;
        catalog.Refresh();
        mapTick = now + 1000;
        return true;
    }

    private string MapSummary(MapSweep plan, string reason)
    {
        if (singleDuty != null) return $"「{singleDuty.IssuerName}」 · {reason}";
        if (questTarget is { } target)
            return $"「{target.Name}」 · {reason}";
        var left = catalog.Rows.Where(q => q.Territory == plan.Area && !q.Completed &&
            q.Status != QuestStatus.Unobtainable).OrderBy(q => q.Status).ThenBy(q => q.Id).ToArray();
        string Explain(CatalogQuest q) => IsBlacklisted(q.Id) ? "已加入任务黑名单" : plan.Skipped(q.Id) ??
            (plan.Shelved(q.Id) ? "当前阶段需进入副本或对战区域" :
            q.WeaponTask && options.SkipWeaponQuests ? WeaponHint :
            q.Status == QuestStatus.SwitchJob && !options.QuestJobSwitch ? "未开启自动切换职业" :
            q.Reason);
        var title = $"{Region(plan.Area)} · 完成 {plan.Completed} 项 · 本地图剩余 {left.Length} 项";
        if (plan.DutyResults.Count > 0) title += $" · 解锁副本 {plan.Opened} 个";
        mapResult = new(plan.Owner, title, left.Select(q => (q.Id, $"「{q.Name}」 · {QuestScope.Label(q.Status)} · {Explain(q)}")).ToArray())
        { Services = plan.DutyResults.Select(x => x.Text).ToArray() };
        return $"{title}。{reason}";
    }
}
