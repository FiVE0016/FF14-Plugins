namespace Wayfinder;

public sealed partial class Plugin
{
    private DutyVisit? dutyVisit;
    private CatalogQuest? singleDuty;
    private bool guideDuty;
    private long dutyRetry;

    private bool SeekingChanged(CatalogQuest item) => item.DutyEventId == 0 &&
        (reader.Completed(item.Id) || reader.ReadJournal().Any(q => q.Id == item.Id));

    private void StartDuty(CatalogQuest item, bool guide)
    {
        if (disposed || Executing || !catalog.Ready || catalogArea == 0 || catalogOwner == 0 ||
            catalogOwner != identity.ContentId || catalogArea != client.TerritoryType ||
            !guide && !options.AutoUnlockDuties || !catalog.TryDutyOffer(item, out _)) return;
        StartMap(service: item, guide: guide);
    }

    private bool RouteDuty(CatalogQuest item, long now)
    {
        if (now < dutyRetry) return false;
        if (item.Territory != zone && !options.CrossZones)
        {
            if (singleDuty != null) FinishMap("当前设置不允许返回解锁地点。");
            else sweep?.RecordDuty(item, 0, "当前设置不允许返回解锁地点。");
            return false;
        }
        firstEmptyScan = 0;
        ResetAcceptance();
        seeking = item;
        mapWait = now;
        mapStatus = $"前往{item.IssuerName} · {(guideDuty ? "仅带路" : "核对副本解锁")}";
        Note(mapStatus);
        return true;
    }

    private void PostponeService(CatalogQuest item, long now, string reason)
    {
        ResetInputs();
        ClearOfferTrip();
        if (singleDuty != null) dutyRetry = now + AcceptedBatch.RetryDelay(1);
        else sweep?.PostponeDuty(item, now);
        mapStatus = $"保留{item.IssuerName}的入口，稍后复核 · {reason}";
        Note(mapStatus);
    }

    private void EndService(CatalogQuest item, string reason, int count = 0)
    {
        if (sweep == null) return;
        dutyScene.Reset();
        dialog.CancelUnlocks();
        dialog.Free.Stop();
        dutyVisit = null;
        ResetAcceptance();
        if (singleDuty != null)
        {
            FinishMap(reason);
            return;
        }
        sweep.RecordDuty(item, count, reason);
        Note($"「{item.IssuerName}」 · {reason}");
        MapBatchFinished([]);
    }

    private void OpenDuty(CatalogQuest item, Objective actor, bool reachable, long now)
    {
        if (now - arrival < 450) return;
        if (!options.AutoUnlockDuties) { EndService(item, "未开启自动处理副本解锁菜单。"); return; }
        // The sweep may remember an entrance across travel. Never submit using
        // that old entry. Require this character's current marker and choices.
        var live = catalog.DutyOffers.FirstOrDefault(q => q.Id == item.Id &&
            q.DutyEventId == item.DutyEventId && q.Territory == zone && q.Issuer == item.Issuer);
        if (live == null || !catalog.TryDutyOffer(live, out var offer) ||
            !QuestCatalog.DutyAvailableHere(live, zone))
        {
            if (now - arrival >= 2500) EndService(item, "未再检测到相符的可用标记或待解锁副本。");
            return;
        }
        if (!reachable || actor.ObjectId == 0 || actor.DataId != live.Issuer ||
            !string.Equals(actor.Name.Trim(), live.IssuerName, StringComparison.Ordinal))
        {
            if (now - arrival >= 5000) PostponeService(item, now, "暂未核实标记对应的现场对象。");
            return;
        }
        var visit = new DutyVisit(offer, sweep!.Owner, actor.ObjectId, now);
        dutyVisit = visit; // An exception after submission must never cause a second click.
        if (!dialog.RequestDuty(visit, actor))
        {
            dutyVisit = null;
            if (now - arrival >= 5000) PostponeService(item, now, "等待现场解锁入口就绪。");
            return;
        }
        mapStatus = $"核对{live.IssuerName}的副本解锁菜单";
        Note(mapStatus);
    }

    private void ReleaseDutyScene()
    {
        dutyScene.Reset();
        dialog.ReleaseDutyMovie();
    }

    // Map services do not own a journal quest. Bind the native skip gate to
    // this particular submitted instance, independently of the quest runner.
    private bool HandleDutyScene(DutyVisit visit, long now)
    {
        if (!InMovie)
        {
            if (dutyScene.Active)
            {
                dutyScene.Reset();
                if (!dialog.InEvent) dialog.ReleaseDutyMovie();
                dialog.DutyObservation(visit, "已退出解锁过场，继续核对副本和菜单");
            }
            return false;
        }
        if (!visit.StoryActive) return false;
        visit.QuietSince = 0;
        visit.PauseReading();
        dialog.ObserveDutyReceipt(visit);
        var story = dialog.DutyMovie(visit);
        if (!story.Valid || !options.AutoHandleScenes || !options.SkipCutscenes)
        {
            ReleaseDutyScene();
            return false;
        }

        var state = dutyScene.PollDuty(story, now, options.Diagnostics, true);
        if (state == CutsceneResult.Blocked)
        {
            dialog.DutyObservation(visit, dutyScene.Status);
            ReleaseDutyScene();
            return true;
        }
        // Verified story choices belong to the service script. They never
        // grant permission to use a generic dialogue or confirm a payment.
        if (state == CutsceneResult.Dialog) return false;
        mapStatus = $"「{visit.Offer.Item.IssuerName}」 · {dutyScene.Status}";
        return state == CutsceneResult.Waiting;
    }

    private void FollowDuty(DutyVisit visit, long now)
    {
        var item = visit.Offer.Item;
        if (!options.AutoUnlockDuties || zone != visit.Binding.Area || identity.ContentId != visit.Binding.Player)
        {
            EndService(item, "设置或区域已变化，已退出副本解锁。", visit.Count);
            return;
        }
        if (dialog.ReadInput() != QuestInteraction.InputState.Clear)
        {
            dialog.PauseDuty(visit);
            if (InMovie && visit.StoryActive) ReleaseDutyScene();
            return;
        }
        if (HandleDutyScene(visit, now)) return;
        if (gui.GameUiHidden)
        {
            visit.QuietSince = visit.EmptySince = 0;
            if (options.AutoHandleScenes && !InMovie)
                dialog.DutyDialogue(visit, now, options.FreeAdvance, options.SkipDialogue, false);
            else dialog.PauseDuty(visit);
            return;
        }
        if (dialog.InEvent) { visit.Entered = true; visit.QuietSince = 0; }
        var busy = dialog.PollUnlock(visit.Binding.Player, zone, now,
            !nav.Running && !nav.Stopping && !nav.ManualMovement && !ride.Transition && !ride.Mounted, visit,
            options.FreeChoices, options.AnswerStyle);
        if (visit.Uncertain)
        {
            EndService(item, "解锁回执未能核实，未重复提交。", visit.Count);
            return;
        }
        if (!busy && (dialog.InEvent || dialog.RecoveryWindow))
            dialog.DutyDialogue(visit, now, options.FreeAdvance, options.SkipDialogue, InMovie);
        else visit.PauseReading();
        mapStatus = $"「{item.IssuerName}」 · 已解锁 {visit.Count} 项 · " +
            (dialog.AwaitingDuty ? "等待游戏确认" : dialog.InEvent ? "核对解锁对话" : "核对现场入口");
        if (!busy && dialog.InEvent)
        {
            if (dialog.OpenDialogue && !options.FreeAdvance && !options.SkipDialogue)
                mapStatus = $"「{item.IssuerName}」 · 自动对话翻页已关闭，手动推进对白后继续核对解锁菜单。";
            else if (dialog.OfferListVisible)
                mapStatus = "未确认本次解锁选项，保留对话，关闭菜单后继续。";
        }
        if (dialog.InEvent || InMovie || dialog.RecoveryWindow || dialog.AwaitingDuty || busy ||
            dialog.MoreDuties || crystals.ConfirmPending)
        {
            visit.QuietSince = 0;
            return;
        }
        if (!visit.Entered)
        {
            if (now - visit.Started < 6000) return;
            if (visit.Count == 0 && QuestCatalog.DutyAvailableHere(item, zone))
            {
                PostponeService(item, now, "尚未收到对话响应。");
                return;
            }
        }
        if (visit.QuietSince == 0) visit.QuietSince = now;
        if (now - visit.QuietSince < 1200) return;
        EndService(item, visit.Result, visit.Count);
    }
}
