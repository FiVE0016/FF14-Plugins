using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using ClassJob = Lumina.Excel.Sheets.ClassJob;
using Gearsets = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule;
using NativePlayer = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace Wayfinder;

public sealed partial class Plugin
{
    private QuestJobPolicy? questJobs;
    private long nextGearCheck;
    private string? QuestJobInterruption => questJobs is { Returning: false } state ? state.Interruption : null;

    private bool CanChangeQuestGear(long now)
    {
        if (disposed || client.IsPvP || client.IsGPosing || gui.GameUiHidden || InMovie || dialog.InEvent ||
            now < manualUntil || now < typingUntil || nav.ManualMovement || nav.Running || nav.Stopping ||
            objects.LocalPlayer is not { IsDead: false, IsCasting: false } ||
            flags[ConditionFlag.InCombat] || flags[ConditionFlag.BoundByDuty] || flags[ConditionFlag.BoundByDuty56] ||
            flags[ConditionFlag.BoundByDuty95] || flags[ConditionFlag.InDeepDungeon] || flags[ConditionFlag.Unconscious] ||
            flags[ConditionFlag.Casting] || flags[ConditionFlag.Casting87] || flags[ConditionFlag.Mounted] ||
            flags[ConditionFlag.Mounting] || flags[ConditionFlag.Mounting71] || flags[ConditionFlag.RidingPillion] ||
            flags[ConditionFlag.UsingChocoboTaxi] || flags[ConditionFlag.RolePlaying] || flags[ConditionFlag.TradeOpen] ||
            flags[ConditionFlag.Crafting] || flags[ConditionFlag.Gathering] || flags[ConditionFlag.MeldingMateria] ||
            flags[ConditionFlag.EditingPortrait] || flags[ConditionFlag.Performing] || flags[ConditionFlag.Occupied] ||
            flags[ConditionFlag.Occupied30] || flags[ConditionFlag.Occupied33] || flags[ConditionFlag.Occupied38] ||
            flags[ConditionFlag.Occupied39] || flags[ConditionFlag.OccupiedSummoningBell] ||
            flags[ConditionFlag.OccupiedInEvent] || flags[ConditionFlag.OccupiedInQuestEvent]) return false;
        unsafe
        {
            var actions = ActionManager.Instance();
            return actions != null && actions->AnimationLock <= 0 && !actions->ActionQueued &&
                actions->AreaTargetingActionId == 0;
        }
    }

    private unsafe bool ReadQuestGear(Span<uint> worn, out Gearsets* sets, out NativePlayer* player)
    {
        sets = null;
        player = null;
        if (disposed || !client.IsLoggedIn || flags[ConditionFlag.LoggingOut] || flags[ConditionFlag.BetweenAreas] ||
            flags[ConditionFlag.BetweenAreas51] || flags[ConditionFlag.RolePlaying] || InMovie ||
            !identity.IsLoaded || identity.ContentId == 0 ||
            objects.LocalPlayer is not { } actor || Gearsets.MemberFunctionPointers.GetGearset == null ||
            Gearsets.MemberFunctionPointers.IsValidGearset == null || Gearsets.MemberFunctionPointers.EquipGearset == null ||
            InventoryManager.MemberFunctionPointers.GetInventoryContainer == null) return false;
        player = NativePlayer.Instance();
        sets = Gearsets.Instance();
        var inv = InventoryManager.Instance();
        if (player == null || !player->IsLoaded || player->ContentId != identity.ContentId || sets == null ||
            sets->CharacterContentId != player->ContentId || inv == null || inv->TradeIsSyncPending ||
            player->CurrentClassJobId == 0 || player->CurrentClassJobId != actor.ClassJob.RowId ||
            actor.ClassJob.RowId != identity.ClassJob.RowId) return false;
        foreach (ref var op in inv->PendingOperations)
            if (!op.IsEmpty && (op.SourceInventoryType == InventoryType.EquippedItems ||
                op.DestinationInventoryType == InventoryType.EquippedItems)) return false;
        var equipped = inv->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped == null || !equipped->IsLoaded || equipped->Size < worn.Length ||
            equipped->VirtualTable == null || equipped->VirtualTable->GetInventorySlot == null) return false;
        for (var i = 0; i < worn.Length; i++)
        {
            var item = equipped->GetInventorySlot(i);
            if (item == null || item->IsSymbolic) return false;
            worn[i] = item->ItemId == 0 || item->Quantity == 0 ? 0 : item->ItemId +
                ((item->Flags & InventoryItem.ItemFlags.HighQuality) != 0 ? 1_000_000u : 0u);
        }
        return worn[0] != 0;
    }

    private static unsafe Gearsets.GearsetEntry* QuestSet(Gearsets* sets, int index) =>
        (uint)index < (uint)sets->Entries.Length && sets->IsValidGearset(index) ? sets->GetGearset(index) : null;

    private unsafe QuestGear? FindQuestGear(Gearsets* sets, NativePlayer* player, uint[] jobs, QuestGear original)
    {
        var sheet = data.GetExcelSheet<ClassJob>();
        // EligibleJobs is ordered by preference. Gearset IDs may have gaps.
        foreach (var id in jobs)
        {
            if (id is 0 or > byte.MaxValue || sheet.GetRowOrDefault(id) is not { } job ||
                (uint)job.ExpArrayIndex >= (uint)player->ClassJobLevels.Length ||
                player->ClassJobLevels[job.ExpArrayIndex] <= 0) continue;
            if (id == original.Job)
            {
                if (original.Registered(QuestSet(sets, original.Index))) return original;
                continue;
            }
            Gearsets.GearsetEntry* best = null;
            for (int i = 0; i < sets->Entries.Length; i++)
            {
                if (sets->Entries[i].ClassJob != id) continue;
                var entry = QuestSet(sets, i);
                if (QuestGear.Suitable(entry, i, id, job.ItemSoulCrystal.RowId) &&
                    (best == null || entry->ItemLevel > best->ItemLevel)) best = entry;
            }
            if (best != null) return QuestGear.Capture(best);
        }
        return null;
    }

    private unsafe string? PlanQuestGear(uint[] jobs, Gearsets* sets, NativePlayer* player,
        ReadOnlySpan<uint> worn, out QuestGear? original, out QuestGear? target)
    {
        original = questJobs?.Original;
        target = null;
        if (jobs.Contains((uint)player->CurrentClassJobId)) return null;
        if (original == null)
        {
            var index = sets->CurrentGearsetIndex;
            var entry = QuestSet(sets, index);
            var job = data.GetExcelSheet<ClassJob>().GetRowOrDefault(player->CurrentClassJobId);
            if (job == null || !QuestGear.Suitable(entry, index, player->CurrentClassJobId, job.Value.ItemSoulCrystal.RowId))
                return "当前职业没有可恢复的完整套装。";
            original = QuestGear.Capture(entry);
            if (!original.Worn(worn)) return "当前穿戴与原套装不一致，未切换职业。";
        }
        else if (!original.Registered(QuestSet(sets, original.Index))) return "原套装已变化，未切换职业。";
        target = FindQuestGear(sets, player, jobs, original);
        return target == null ? "没有符合任务职业要求的完整套装，请检查装备与职业水晶。" : null;
    }

    private unsafe string? QuestGearIssue(uint[] jobs)
    {
        if (QuestJobInterruption is { } reason) return reason;
        if (questJobs is { Returning: true }) return "正在恢复原套装。";
        Span<uint> worn = stackalloc uint[QuestGear.Slots];
        if (!ReadQuestGear(worn, out var sets, out var player)) return "角色或套装数据尚未就绪。";
        if (questJobs != null && questJobs.Owner != player->ContentId) return "执行角色已变化。";
        return PlanQuestGear(jobs, sets, player, worn, out _, out _);
    }

    private QuestJobResult EnsureQuestJob(uint[] jobs, long now, out string status) =>
        DriveQuestJob(jobs, now, out status);

    private void EndQuestJob(bool restore)
    {
        if (questJobs?.End(restore, Environment.TickCount64) != true) questJobs = null;
        nextGearCheck = 0;
    }

    private void TickQuestJob(long now)
    {
        if (questJobs is not { } state) return;
        if (state.Returning && (Executing || acceptance.Active || registeredStart.Quest != 0))
        {
            EndQuestJob(false);
            return;
        }
        if (now < nextGearCheck || state.Interruption != null) return;
        nextGearCheck = now + (state.Pending == null ? 250 : 80);
        var result = DriveQuestJob(null, now, out var status);
        if (result != QuestJobResult.Blocked) return;
        log.Warning("[WAYFINDER] {Status}", status);
        if (state.Returning)
        {
            questJobs = null;
            hint = status;
            hintUntil = now + 8_000;
        }
    }

    // Only an explicit scheduler request can create a lease. Passive ticks
    // observe submitted changes and may submit only the requested restoration.
    private unsafe QuestJobResult DriveQuestJob(uint[]? jobs, long now, out string status)
    {
        status = "等待角色和套装数据就绪。";
        var state = questJobs;
        if (state?.Interruption is { } stopped) { status = stopped; return QuestJobResult.Blocked; }
        if (jobs != null && state is { Returning: true })
        {
            status = "等待恢复原套装。";
            return QuestJobResult.Waiting;
        }
        var id = identity.ContentId;
        if (flags[ConditionFlag.LoggingOut] || !client.IsLoggedIn ||
            id != 0 && (state != null && state.Owner != id || Executing && ExecutionOwner != id))
        {
            status = "角色已变化，已停止自动换装。";
            state?.Interrupt(status);
            return QuestJobResult.Blocked;
        }
        Span<uint> worn = stackalloc uint[QuestGear.Slots];
        if (!ReadQuestGear(worn, out var sets, out var player))
        {
            if (state?.Wait(now) != QuestJobStep.Blocked) return QuestJobResult.Waiting;
            status = state.Interruption!;
            return QuestJobResult.Blocked;
        }
        if (state is { Submitted: false } && (!state.Current.Registered(QuestSet(sets, state.Current.Index)) ||
            state.Pending is { } requested && !requested.Registered(QuestSet(sets, requested.Index))))
        {
            if (state.Mismatch(now) == QuestJobStep.Wait) return QuestJobResult.Waiting;
            status = state.Interruption!;
            return QuestJobResult.Blocked;
        }
        if (jobs != null && state is { Submitted: false, Pending: { } queued } && !jobs.Contains(queued.Job))
        {
            status = "目标职业已不符合任务要求，未切换套装。";
            return QuestJobResult.Blocked;
        }
        if (jobs != null && state?.Pending == null)
        {
            var issue = PlanQuestGear(jobs, sets, player, worn, out var original, out var target);
            if (issue != null) { status = issue; return QuestJobResult.Blocked; }
            if (target != null)
            {
                state = questJobs ??= new(id, original!);
                state.Select(target, now);
            }
        }
        if (state == null) { status = ""; return QuestJobResult.Ready; }
        if (state.Submitted && state.Pending is { } submitted && !submitted.Registered(QuestSet(sets, submitted.Index)))
        {
            if (state.Wait(now) == QuestJobStep.Wait) return QuestJobResult.Waiting;
            status = state.Interruption!;
            return QuestJobResult.Blocked;
        }
        var canEquip = state.Pending != null && !state.Submitted && (jobs != null || state.Returning) &&
            CanChangeQuestGear(now);
        var pending = state.Pending;
        var step = state.Observe(player->ContentId, sets->CurrentGearsetIndex, player->CurrentClassJobId, worn, canEquip, now);
        if (pending != null && state.Current == pending)
        {
            catalog.Refresh();
            if (options.Diagnostics) log.Information("[WAYFINDER] 已确认职业 {Job}，套装 {Set}。", pending.Job, pending.Index + 1);
        }
        if (step == QuestJobStep.Blocked)
        {
            status = state.Interruption!;
            return QuestJobResult.Blocked;
        }
        if (step == QuestJobStep.Done)
        {
            questJobs = null;
            hint = "已恢复原职业和套装。";
            hintUntil = now + 4_000;
        }
        if (step is QuestJobStep.Ready or QuestJobStep.Done)
        {
            status = "";
            return jobs == null || jobs.Contains(state.Current.Job) ? QuestJobResult.Ready : QuestJobResult.Waiting;
        }
        if (step == QuestJobStep.Equip)
        {
            int result;
            using (PluginActionScope.Enter(PluginActionScope.QuestGearset, (uint)pending!.Index))
                result = sets->EquipGearset(pending.Index, 0);
            if (result != 0)
            {
                status = $"游戏未允许切换套装 {pending.Index + 1}（返回 {result}）。";
                state.Interrupt(status);
                return QuestJobResult.Blocked;
            }
        }
        status = state.Submitted ? "等待确认职业、套装及穿戴。" : "等待角色可操作后切换套装。";
        return QuestJobResult.Waiting;
    }
}
