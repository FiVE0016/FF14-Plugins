using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace Wayfinder;

internal sealed unsafe partial class QuestInteraction
{
    internal void DutyObservation(DutyVisit visit, string state)
    {
        if (visit.LastObservation == state) return;
        visit.LastObservation = state;
        if (Diagnostics?.Invoke() != true) return;
        log.Information("[WAYFINDER] 副本解锁 事件 {Event} · {State}", visit.Binding.Event, state);
#if JOURNAL
        WayJournal.Note("副本解锁", $"事件 {visit.Binding.Event} · {state}");
#endif
    }

    internal void PauseDuty(DutyVisit visit)
    {
        visit.PauseReading();
        visit.EmptySince = visit.QuietSince = 0;
        duties.Pause();
    }

    private void LoadDutyScript(DutyVisit visit)
    {
        if (Data?.GetExcelSheet<CustomTalk>().GetRowOrDefault(visit.Binding.Event) is not { } script) return;
        try
        {
            var lines = Data.GetExcelSheet<Lumina.Excel.RawRow>(name: DutyScript.Path(script));
            visit.Script = DutyScript.Read(script, lines, objects.LocalPlayer?.Name.TextValue ?? "");
        }
        catch (Exception e)
        {
            DutyObservation(visit, $"对白表不可用，保留对象及菜单核验 · {e.GetType().Name}");
        }
    }

    // Manual visits discover their actor from the active event. For a map
    // visit, revalidate the specific object we just interacted with instead.
    private bool OwnDutyWindow(DutyVisit visit, bool evidence)
    {
        var key = visit.Binding;
        var fw = EventFramework.Instance();
        if (fw == null || Data == null || objects.LocalPlayer is not { IsDead: false } me ||
            objects.SearchById(key.Actor) is not { Address: not 0 } actor ||
            actor.GameObjectId != key.Actor || actor.BaseId != key.Base ||
            actor.ObjectKind is not (ObjectKind.EventNpc or ObjectKind.EventObj) ||
            !(Vector3.DistanceSquared(me.Position, actor.Position) <= 64)) return false;
        var a = fw->EventState1;
        var b = fw->EventState2;
        var scene = fw->SceneGameObjectId.Id;
        var target = Targets?.Target?.GameObjectId ?? 0;
        var conflict = OtherActor(scene, key.Actor) || OtherActor(a.ObjectId.Id, key.Actor) ||
            OtherActor(b.ObjectId.Id, key.Actor) ||
            target != visit.InitialTarget && OtherActor(target, key.Actor);
        var linked = scene == key.Actor || a.ObjectId.Id == key.Actor || b.ObjectId.Id == key.Actor;
        uint NativeEvent(uint id)
        {
            if (id >> 16 != 13 || Data.GetExcelSheet<ArrayEventHandler>().GetRowOrDefault(id) is not { } group)
                return id;
            foreach (var row in group.Data)
                if (row.RowId == key.Event) return linked || evidence ? key.Event : id;
            return id;
        }
        return visit.Owns(NativeEvent(a.EventId.Id), NativeEvent(b.EventId.Id), conflict,
            linked || !evidence && InEvent && Handler(fw, key.Event, actor.Address, false), evidence);
    }

    // A hidden HUD can accompany a visible Talk window. A visible, stable
    // page never authorizes clicking an underlying list or skipping a movie.
    internal void DutyDialogue(DutyVisit visit, long now, bool advance, bool rapid, bool movie)
    {
        var unit = Find("Talk");
        if (Active || !ReadyDialogue(unit) || OfferListVisible || Find("CutSceneSelectString") != null ||
            AcceptanceBlocker() != null || ReadInput() != InputState.Clear)
        { visit.PauseReading(); return; }
        var box = (AddonTalk*)unit;
        var a = NodeText(box->AtkTextNode220);
        var b = NodeText(box->AtkTextNode228);
        var evidence = visit.PageEvidence(a, b);
        var hash = PageHash(box);
        if (hash == 0 || !evidence || !OwnDutyWindow(visit, evidence))
        {
            visit.PauseReading();
            DutyObservation(visit, evidence ? "对白对象或事件不符" : "等待核对说话人及对白");
            return;
        }
        visit.Entered = visit.SawTalk = true;
        if (visit.Script is { } script && (script.NoContent(a) || script.NoContent(b))) visit.NoContent = true;
        if (!AutoPage(movie, rapid, advance))
        {
            visit.PauseReading();
            DutyObservation(visit, movie ? "等待剧情播放" : "自动对话翻页已关闭");
            return;
        }
        var body = b == visit.Offer.Item.IssuerName ? box->AtkTextNode220 : box->AtkTextNode228;
        var delay = rapid ? 0 : PageDelay(hash, body);
        if (!visit.CanAdvance(hash, delay, now, rapid))
        {
            if (!visit.AlreadyAdvanced(hash))
                DutyObservation(visit, visit.NoContent ? "已核实当前无可解锁内容" :
                    rapid ? "已核实对白，准备快速翻页" : $"已核实对白，阅读 {delay} 毫秒");
            return;
        }
        if (!SameTalk(unit, hash) || !OwnDutyWindow(visit, evidence) || ReadInput() != InputState.Clear ||
            OfferListVisible || AcceptanceBlocker() != null || Find("CutSceneSelectString") != null ||
            !Advance(unit, hash)) { visit.PauseReading(); return; }
        visit.Advanced(hash, now);
        DutyObservation(visit, rapid ? "已快速翻过解锁对白" : "已推进解锁对白");
    }
}
