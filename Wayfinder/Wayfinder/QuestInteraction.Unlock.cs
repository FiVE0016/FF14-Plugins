using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Binding = Wayfinder.DutyUnlockRun.Key;

namespace Wayfinder;

internal sealed unsafe partial class QuestInteraction
{
    private DutyUnlockCatalog? catalog;
    private readonly DutyUnlockRun duties = new();
    internal IUnlockState? Unlocks { get; init; }
    internal ITargetManager? Targets { get; init; }
    internal bool Unlocking => duties.Active;
    internal void CancelUnlocks() => duties.Reset();

    private bool? Unlocked(uint instance)
    {
        if (Unlocks == null || Data == null ||
            Data.GetExcelSheet<InstanceContent>().GetRowOrDefault(instance) is not { } row) return null;
        return Unlocks.IsInstanceContentUnlocked(row);
    }

    private uint[] Handlers(IGameObject actor)
    {
        if (Data == null) return [];
        uint[] ids;
        if (actor.ObjectKind == ObjectKind.EventNpc &&
            Data.GetExcelSheet<ENpcBase>().GetRowOrDefault(actor.BaseId) is { } npc)
            ids = npc.ENpcData.ToArray().Select(r => r.RowId).ToArray();
        else if (actor.ObjectKind == ObjectKind.EventObj &&
            Data.GetExcelSheet<EObj>().GetRowOrDefault(actor.BaseId) is { } obj)
            ids = [obj.Data.RowId];
        else return [];
        var result = new HashSet<uint>();
        foreach (var id in ids)
        {
            if (id >> 16 == 11) result.Add(id);
            if (id >> 16 != 13 || Data.GetExcelSheet<ArrayEventHandler>().GetRowOrDefault(id) is not { } group) continue;
            foreach (var entry in group.Data)
                if (entry.RowId >> 16 == 11) result.Add(entry.RowId);
        }
        return [.. result];
    }

    // An ordinary quest, another speaker or a conflicting event invalidates
    // the menu even if one of its captions happens to match a real duty.
    private bool ResolveUnlock(ulong player, uint area, out Binding binding, out DutyOption[] options)
    {
        binding = default;
        options = [];
        var fw = EventFramework.Instance();
        if (fw == null || Data == null || !InEvent || objects.LocalPlayer is not { } me) return false;
        var a = fw->EventState1;
        var b = fw->EventState2;
        var scene = fw->SceneGameObjectId.Id;
        uint first = a.EventId.Id, second = b.EventId.Id;
        if (first >> 16 == 1 || second >> 16 == 1) return false;
        var target = Targets?.Target?.GameObjectId ?? 0;
        Span<ulong> sources = [scene, a.ObjectId.Id, b.ObjectId.Id, target];
        for (var i = 0; i < sources.Length; i++)
        {
            var id = sources[i];
            if (id is 0 or 0xE0000000 or ulong.MaxValue || sources[..i].Contains(id) ||
                objects.SearchById(id) is not { } npc || npc.Address == 0 ||
                npc.ObjectKind is not (ObjectKind.EventNpc or ObjectKind.EventObj) ||
                !(Vector3.DistanceSquared(me.Position, npc.Position) <= 64) ||
                OtherActor(scene, id) || OtherActor(a.ObjectId.Id, id) || OtherActor(b.ObjectId.Id, id)) continue;
            var linked = scene == id || a.ObjectId.Id == id || b.ObjectId.Id == id;
            foreach (var evt in Handlers(npc))
            {
                if (first >> 16 == 11 && first != evt || second >> 16 == 11 && second != evt ||
                    Data.GetExcelSheet<CustomTalk>().GetRowOrDefault(evt) is not { } script) continue;
                var direct = first == evt || second == evt;
                if (!direct && !Handler(fw, evt, npc.Address, linked) &&
                    !(first == 0 && second == 0 && (linked || target == id))) continue;
                catalog ??= new DutyUnlockCatalog(Data.GetExcelSheet<OpenContent>(),
                    i => Data.GetExcelSheet<InstanceContent>().GetRowOrDefault(i));
                var set = catalog.For(script);
                if (set.Length == 0) continue;
                if (binding != default) return false;
                binding = new(player, area, npc.GameObjectId, npc.BaseId, evt);
                options = set;
            }
        }
        return binding != default;
    }

    private readonly record struct DutyMenu(string[] Labels, uint Disabled, string Heading, int Hash);

    private bool ReadDutyMenu(AtkUnitBase* window, AtkUnitBase* scene, out DutyMenu menu)
    {
        menu = default;
        if (!ReadyDialogue(window)) return false;
        if (scene != null)
        {
            if (ReadMenu(null, null, scene, out var labels, out var question, out var stamp, out var disabled) < 1)
                return false;
            menu = new(labels, disabled, question, HashCode.Combine(stamp, (nint)scene));
            return true;
        }
        // The visible list can be longer than PopupMenu.EntryNames. Preserve
        // its real indices even for a long, partially scrolled menu.
        var icon = window->NameString == "SelectIconString";
        var heading = icon ? "" : NodeText(window->GetTextNodeById(2));
        if (QuestAnswers.Sensitive(heading) || QuestAnswers.Operation(heading) ||
            ReadOfferList(window, icon, out _) is not { } visible || visible.Labels.Any(string.IsNullOrWhiteSpace))
            return false;
        menu = new(visible.Labels, visible.Disabled, heading, HashCode.Combine(visible.Hash, heading, (nint)window));
        return true;
    }

    private bool SameDutyMenu(AtkUnitBase* window, AtkUnitBase* scene, DutyMenu before, Binding binding,
        DutyVisit? visit, bool evidence)
    {
        if (ReadInput() != InputState.Clear || AcceptanceBlocker() != null || gui.GameUiHidden ||
            Find("CutSceneSelectString") != scene ||
            Find("SelectString") != (scene == null && window->NameString == "SelectString" ? window : null) ||
            Find("SelectIconString") != (scene == null && window->NameString == "SelectIconString" ? window : null) ||
            !ReadDutyMenu(window, scene, out var fresh) || fresh.Hash != before.Hash ||
            !fresh.Labels.AsSpan().SequenceEqual(before.Labels) || fresh.Disabled != before.Disabled) return false;
        return visit != null ? visit.Matches(binding) && OwnDutyWindow(visit, evidence) :
            ResolveUnlock(binding.Player, binding.Area, out var owner, out _) && owner == binding;
    }

    private bool ConfirmUnlock(long now, Binding binding)
    {
        var duty = duties.Pending;
        if (duty == default || duties.Confirmed || binding != duties.Owner || !StoryWindow) return false;
        var window = Find("SelectYesno");
        if (window == null) return false;
        var question = NodeText(((AddonSelectYesno*)window)->PromptText);
        if (question != $"要开放{duty.Duty}吗？" && question != $"要解锁{duty.Duty}吗？") return false;
        if (!duties.Stable(binding, duty.Instance, HashCode.Combine((nint)window, question), now)) return true;
        if (ReadInput() != InputState.Clear || !StoryWindow || Find("SelectYesno") != window ||
            Unlocked(duty.Instance) != false || question != NodeText(((AddonSelectYesno*)window)->PromptText))
            return true;
        duties.Confirmed = PressButton(window, ((AddonSelectYesno*)window)->YesButton);
        if (!duties.Confirmed) duties.Pause();
        return true;
    }

    internal bool AwaitingDuty => duties.Pending != default;
    internal bool MoreDuties => duties.More;
    internal void ReleaseDutyMovie() => duties.EndStory();

    internal void ObserveDutyReceipt(DutyVisit? visit)
    {
        if (visit != null && !visit.Matches(duties.Owner)) return;
        if (duties.Pending is not { Instance: > 0 } pending ||
            !duties.Observe(pending.Instance, Unlocked(pending.Instance), Environment.TickCount64)) return;
        visit?.Confirm(pending.Instance);
        if (Diagnostics?.Invoke() == true)
            log.Information("[WAYFINDER] 游戏已确认副本解锁，副本 {Duty}，实例 {Instance}。", pending.Finder, pending.Instance);
    }

    internal DutyUnlockRun.Movie DutyMovie(DutyVisit visit)
    {
        var story = duties.Story;
        return visit.StoryActive && visit.Matches(story.Owner) && story.Owner == duties.Owner &&
            visit.Offer.Choices.Any(item => item.Instance == story.Instance) && InEvent &&
            OwnDutyWindow(visit, true) ? story : default;
    }

    internal bool RequestDuty(DutyVisit visit, Objective issuer)
    {
        var entry = visit.Offer.Item;
        if (Active || InEvent || OpenDialogue || UnsafeScene() || Blocker() != null ||
            ReadInput() != InputState.Clear || issuer.ObjectId != visit.Binding.Actor ||
            issuer.DataId != entry.Issuer || issuer.Territory != entry.Territory ||
            objects.SearchById(issuer.ObjectId) is not { } actor || actor.BaseId != entry.Issuer ||
            !Handlers(actor).Contains(entry.DutyEventId) || !visit.Offer.Choices.Any(c => Unlocked(c.Instance) == false) ||
            !QuestCatalog.DutyAvailableHere(entry, entry.Territory) ||
            !ResolveTarget(issuer, out var native, out _)) return false;
        var target = TargetSystem.Instance();
        if (target == null || TargetSystem.MemberFunctionPointers.InteractWithObject == null) return false;
        duties.Reset();
        Free.Reset();
        LoadDutyScript(visit);
        visit.InitialTarget = Targets?.Target?.GameObjectId ?? 0;
        target->InteractWithObject(native, false);
        return true;
    }

    // A manual conversation may discover its owner from the live event.
    // A sweep must keep the exact event and actor selected at its marker.
    internal bool PollUnlock(ulong player, uint area, long now, bool allowRepeat, DutyVisit? visit = null,
        bool choose = false, int preference = 0)
    {
        if (duties.Active && (duties.Owner.Player != player || duties.Owner.Area != area ||
            visit != null && !visit.Matches(duties.Owner)))
        {
            if (visit != null) visit.Uncertain = true;
            duties.Reset();
            return false;
        }
        ObserveDutyReceipt(visit);
        // A long cutscene may have straddled the deadline. Read the actual
        // unlock first. Do not discard a confirmed receipt during its dialogue.
        var occupied = InEvent || visit != null && RecoveryWindow;
        if (duties.Expired(now, occupied))
        {
            if (visit != null) visit.Uncertain = duties.Pending != default;
            duties.Reset();
            return false;
        }
        if (!occupied)
        {
            if (now - duties.Story.At > 3500) duties.EndStory();
            duties.Pause();
            if (!duties.Active) return false;
            var owner = duties.Owner;
            if (visit != null && duties.Pending != default) return true;
            if (!allowRepeat || gui.GameUiHidden || RecoveryWindow || Targets?.Target is { } target &&
                target.GameObjectId != owner.Actor && target.GameObjectId != visit?.InitialTarget ||
                ReadInput() != InputState.Clear)
            { duties.Reset(); return false; }
            if (duties.Reopen(false, now))
            {
                if (visit != null && !QuestCatalog.DutyAvailableHere(visit.Offer.Item, (ushort)area))
                { duties.Reset(); return false; }
                var npc = objects.SearchById(owner.Actor);
                var system = TargetSystem.Instance();
                var kind = npc?.ObjectKind == ObjectKind.EventObj ? GoalKind.Interact : GoalKind.Talk;
                if (npc == null || npc.BaseId != owner.Base || !Handlers(npc).Contains(owner.Event) ||
                    !ResolveTarget(new(owner.Base, owner.Actor, "", (ushort)area, npc.Position, kind, 100, "解锁续项"),
                        out var live, out _) || system == null || TargetSystem.MemberFunctionPointers.InteractWithObject == null)
                { duties.Reset(); return false; }
                if (visit != null)
                {
                    Free.Reset();
                    visit.InitialTarget = Targets?.Target?.GameObjectId ?? 0;
                    visit.StartConversation(now);
                }
                system->InteractWithObject(live, false);
                if (Diagnostics?.Invoke() == true)
                    log.Information("[WAYFINDER] 本次菜单还有可解锁项目，重新与原对象交互，事件 {Event}。", owner.Event);
                return true;
            }
            return false;
        }
        duties.Reopen(true, now);
        var icon = Find("SelectIconString");
        var text = Find("SelectString");
        var scene = Find("CutSceneSelectString");
        var window = scene != null ? scene : icon != null ? icon : text;
        var blocker = AcceptanceBlocker();
        if (scene != null && (visit == null || icon != null || text != null) || icon != null && text != null ||
            blocker != null && (blocker != "SelectYesno" || duties.Pending == default) ||
            window == null && blocker == null || gui.GameUiHidden || ReadInput() != InputState.Clear)
        { duties.Pause(); return false; }
        Binding binding;
        DutyOption[] options;
        if (visit != null)
        {
            binding = visit.Binding;
            options = visit.Offer.Choices;
            if (binding.Area != area || binding.Player != player) return false;
        }
        else if (!ResolveUnlock(player, area, out binding, out options))
        { duties.Pause(); return false; }
        if (duties.Active && binding != duties.Owner) duties.Reset();
        if (blocker == "SelectYesno")
            return (visit == null || OwnDutyWindow(visit, duties.Owner == binding)) && ConfirmUnlock(now, binding);

        if (!ReadDutyMenu(window, scene, out var current))
        {
            if (visit != null) DutyObservation(visit, "等待菜单文字和可用状态");
            duties.Pause();
            return false;
        }
        var (labels, disabled, heading, hash) = current;
        var candidates = options.Count(o => labels.Contains(o.Label));
        var title = visit != null && Data?.GetExcelSheet<CustomTalk>().GetRowOrDefault(binding.Event) is { } source
            ? Normalize(source.SubOption.ToString()) : "";
        var submenu = scene == null ? DutyVisit.Submenu(labels, disabled, title) : -1;
        var scripted = visit?.Script?.Heading(heading) == true;
        var evidence = candidates > 0 || submenu >= 0 || scripted && visit!.StoryActive;
        if (visit != null)
        {
            visit.SawMenu = true;
            visit.PauseReading();
            if (!OwnDutyWindow(visit, evidence) || scene != null && !scripted)
            {
                DutyObservation(visit, "菜单未能绑定本次解锁对象或剧本");
                duties.Pause();
                return false;
            }
            visit.Entered = true;
            visit.SawCandidates |= candidates > 0;
        }

        if (candidates == 0)
        {
            if (visit == null) { duties.Pause(); return false; }
            // Only an already selected unlock may lead to a story question.
            // Unrelated lists, even a single option, never use FreeChoice.
            var reply = visit.StoryActive && choose && scripted ?
                visit.Script!.Reply(heading, labels, disabled, preference) : -1;
            var sub = !visit.SubmenuSent && duties.Pending == default && submenu >= 0;
            var rowIndex = reply >= 0 ? reply : sub ? submenu : -1;
            if (rowIndex < 0 || visit.Replies.Contains(hash))
            {
                if (!visit.Replies.Contains(hash))
                    DutyObservation(visit, $"菜单 {labels.Length} 项，无匹配的可选副本或剧情答复，保留手动选择");
                duties.Pause();
                return false;
            }
            if (!duties.Stable(binding, 0, hash, now)) return true;
            if (!SameDutyMenu(window, scene, current, binding, visit, evidence)) { duties.Pause(); return true; }
            duties.Pause();
            if (SubmitMenu(window, scene, rowIndex))
            {
                visit.Replies.Add(hash);
                if (reply < 0) visit.SubmenuSent = true;
                DutyObservation(visit, reply < 0 ? "已进入副本解锁子菜单" : $"已核实剧情问题并选择第 {rowIndex + 1} 项");
            }
            return true;
        }
        if (duties.Pending != default) return true;
        bool? State(uint id) => duties.Sent(id) || visit != null && !visit.Allows(id) ? true : Unlocked(id);
        var row = DutyUnlockCatalog.Pick(options, labels, disabled, State, out var choice);
        if (row < 0)
        {
            duties.Pause();
            if (visit != null && !visit.ExitSent)
            {
                DutyObservation(visit, $"菜单 {labels.Length} 项，匹配 {candidates} 项，暂无可用项，禁用位 {disabled:X}");
                if (visit.EmptySince == 0) visit.EmptySince = now;
                if (scene == null && now - visit.EmptySince >= 1500 &&
                    SameDutyMenu(window, scene, current, binding, visit, evidence))
                    visit.ExitSent = BackOfferList();
            }
            return true;
        }
        if (visit != null)
        {
            visit.EmptySince = 0;
            DutyObservation(visit, $"菜单 {labels.Length} 项，匹配 {candidates} 项，待选副本 {choice.Finder}");
        }
        if (!duties.Stable(binding, choice.Instance, hash, now)) return true;
        var more = DutyUnlockCatalog.Pick(options, labels, disabled | (1u << row), State, out _) >= 0;
        if (!SameDutyMenu(window, scene, current, binding, visit, evidence) ||
            DutyUnlockCatalog.Pick(options, labels, disabled, State, out var next) != row || next != choice ||
            !duties.Begin(binding, choice, more, now))
        { duties.Pause(); return true; }
        Free.Pause();
        if (!SubmitMenu(window, scene, row)) { duties.Reset(); return true; }
        if (visit != null)
        {
            duties.Submitted();
            visit.StoryActive = true;
        }
        if (Diagnostics?.Invoke() == true)
            log.Information("[WAYFINDER] 已请求解锁副本 {Duty}，事件 {Event}，菜单第 {Index} 项，等待游戏确认。",
                choice.Finder, binding.Event, row + 1);
        return true;
    }
}
