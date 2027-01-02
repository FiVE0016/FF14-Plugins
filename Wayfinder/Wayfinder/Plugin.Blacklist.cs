namespace Wayfinder;

public sealed partial class Plugin
{
    private const string BlacklistHint = "已加入任务黑名单。移出后可带路或执行。";
    private IReadOnlyCollection<uint> BlacklistedIds => options.QuestBlacklist;
    private bool IsBlacklisted(uint id) => id != 0 && options.QuestBlacklist.Contains(id);
    private bool SkipAutomation(uint id) => IsBlacklisted(id) || SkipWeapon(id);
    private bool BlacklistedEvent() => options.QuestBlacklist.Count != 0 &&
        QuestInteraction.BlacklistedEvent(options.QuestBlacklist);

    // The selected preview can be unrelated to the active route. Only revoke
    // a journey, offer, or job change that actually belongs to a blocked quest.
    private bool HasBlacklistedTarget =>
        (run.Active || run.Requested) && IsBlacklisted(run.QuestId) ||
        batch is { Launched: true, Done: false } queue && IsBlacklisted(queue.Current.Id) ||
        IsBlacklisted(questTarget?.Id ?? 0) || IsBlacklisted(questTarget?.GuideId ?? 0) ||
        IsBlacklisted(changingFor?.Id ?? 0) || IsBlacklisted(switchedFor) ||
        IsBlacklisted(seeking?.Id ?? 0) || IsBlacklisted(offerSession?.Quest.Id ?? 0) ||
        IsBlacklisted(following?.Source ?? 0);

    private bool StopBlacklistedRun()
    {
        if (!HasBlacklistedTarget) return false;
        Stop("任务已加入黑名单，已停止本次执行，保留游戏进度。");
        return true;
    }

    private void SetBlacklisted(uint id, bool value)
    {
        if (disposed || !Settings.ValidQuestId(id) || IsBlacklisted(id) == value) return;
        // Like the appearance editor, this control is usable during execution.
        // Publish a new snapshot only after saving it successfully.
        var updated = options.Copy();
        if (value) updated.QuestBlacklist.Add(id);
        else updated.QuestBlacklist.Remove(id);
        if (!Persist(updated)) return;
        catalog.SetBlacklist(updated.QuestBlacklist);
        if (!value && hint == BlacklistHint) hintUntil = 0;
        if (value)
        {
            if (StopBlacklistedRun()) return;
            sweep?.Exclude(id);
            if (registeredStart.Quest == id || acceptance.Quest == id || acceptance.PendingStart == id)
            {
                ResetAcceptance();
                dialog.Free.Stop();
            }
            if (offerEvent == id || options.FreeEnabled && dialog.Free.Quest == id)
            {
                ForgetOffer();
                dialog.Free.Stop();
                dialog.CancelUnlocks();
            }
        }
        Note($"任务 #{id} 已{(value ? "加入" : "移出")}黑名单。", id);
    }
}
