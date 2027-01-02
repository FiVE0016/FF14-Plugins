using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skill = Lumina.Excel.Sheets.Action;
using Sge = LocalToolkit.PvpSagePolicy;
using Mesotes = LocalToolkit.PvpSageField;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private long sageMovedAt, sageLinkedAt;
    private uint sageLinkOwner, sageLinkZone;
    private ulong sageObservedLink;
    private PvpSageLinkTiming sageTiming;
    private long nextSageTimingLog;

    private void ResetSageTiming()
    {
        sageTiming = default;
        sageLinkedAt = sageMovedAt = nextSageTimingLog = 0;
        sageObservedLink = sageLinkOwner = sageLinkZone = 0;
    }

    private bool TimeSageLink(ActionManager* manager, Field f, Sge.Recipient next, bool hasLink)
    {
        if (!AutomaticOffense || !Preferences.Current.PvpSageLinkTiming || InDuel) return true;
        var priority = next.Selected || next.Hp <= 35;
        if (!hasLink || priority) return true;

        var barrier = sageObservedLink != 0 &&
            objects.SearchById(sageObservedLink) is IPlayerCharacter holder &&
            SageTime(holder, Sge.Barrier, f.Player.EntityId) >= 11.1f;
        var target = f.AttackOpenTarget;
        var trigger = f.Gcd <= 1.1f && target is { Address: not 0 } &&
            DirectedEdge(f.Player, target) <= Math.Min(25f, RotationRange(25)) &&
            ActionManager.MemberFunctionPointers.GetActionInRangeOrLoS != null &&
            ActionManager.GetActionInRangeOrLoS(Sge.Dosis, (GameObject*)f.Player.Address,
                (GameObject*)target.Address) == 0;
        if (trigger)
        {
            var action = AdjustJobAction(manager, Sge.Job, Sge.Dosis);
            trigger = action == Sge.EukrasianDosis && SageAllowed(action) ||
                action == Sge.Dosis && (SummonerStationary() ||
                    SageAllowed(Sge.Eukrasia) && manager->GetActionStatus(ActionType.Action, Sge.Eukrasia) == 0);
        }
        var reason = sageTiming.Check(f.Now, sageLinkedAt, hasLink, priority, trigger, barrier);
        if (reason == PvpSageLinkTiming.Delay.None) return true;
        if (Preferences.Current.PvpOffenseDiagnostics && f.Now >= nextSageTimingLog)
        {
            nextSageTimingLog = f.Now + 1500;
            var why = reason switch
            {
                PvpSageLinkTiming.Delay.Barrier => "等待本人均衡诊断护盾",
                PvpSageLinkTiming.Delay.Heal => "等待注药效果",
                PvpSageLinkTiming.Delay.NoTrigger => "暂时没有可衔接的注药",
                _ => "上次换人后尚未确认新注药"
            };
            log.Information("[贤者循环] 暂缓自动换心关，{Why}，候选体力 {Hp}%，公共冷却 {Gcd:F2} 秒。继续检查其他技能。",
                why, next.Hp, f.Gcd);
        }
        return false;
    }

    private Sge.Recipient SageRecipient(ActionManager* manager, IPlayerCharacter player, Skill row,
        ReadOnlySpan<uint> self, ulong preferred, long now)
    {
        if (!InPvpFight || row.RowId != Sge.Kardia || !row.IsPvP || row.ClassJob.RowId != Sge.Job ||
            player.ClassJob.RowId != Sge.Job || !SageAllowed(Sge.Kardia)) return default;
        if (sageLinkOwner != player.EntityId || sageLinkZone != client.TerritoryType)
        {
            ResetSageTiming();
            sageLinkOwner = player.EntityId;
            sageLinkZone = client.TerritoryType;
            sageObservedLink = 0;
            sageLinkedAt = 0;
        }
        Span<Sge.Recipient> members = stackalloc Sge.Recipient[9];
        Span<uint> storage = stackalloc uint[64];
        var count = 0;
        var hasLink = self.Contains(Sge.KardiaBuff);
        if (!hasLink) sageObservedLink = 0;
        for (var i = -1; i < Math.Min(8, party.Length); ++i)
        {
            var mine = i == -1;
            if (PartyMember(player, i) is not { } ally || !mine && !InParty(ally)) continue;
            var mark = Sge.Link.None;
            foreach (var status in ally.StatusList)
            {
                if (status.StatusId != Sge.Kardion) continue;
                mark = Sge.Source(player.EntityId, status.SourceId);
                if (mark == Sge.Link.Mine) break;
            }
            var hp = Health(ally);
            if (mark == Sge.Link.Mine && hasLink && !previewing && sageObservedLink != ally.GameObjectId)
            {
                sageObservedLink = ally.GameObjectId;
                log.Information("[贤者循环] 观察到本人施加的关心，目标{Recipient}，当前生命 {Hp}%。",
                    mine ? "自己" : "小队成员", hp);
            }
            var edge = mine ? 0 : Edge(player, ally);
            var ready = mine ? row.CanTargetSelf : row.CanTargetParty && edge <= row.Range && CanAid(player, ally, row);
            // A holder is used for comparison even if recasting onto the same
            // person is forbidden. Other links and unknown sources stay intact.
            if (ready && mark == Sge.Link.None)
                ready = PvpHealerSupport.Allow(Sge.Kardia, Health(player), hp, mine, 0, 0, edge, self,
                    storage[..CopyStatuses(ally, storage)], offset: ActiveOffset) &&
                    manager->GetActionStatus(ActionType.Action, Sge.Kardia, ally.GameObjectId) == 0;
            members[count++] = new(ally.GameObjectId, hp, mine, !mine, ready,
                !mine && ally.GameObjectId == preferred, mark);
        }
        return Sge.SelectLink(members[..count], hasLink, InPvpFight, InDuel,
            sageLinkedAt == 0 ? long.MaxValue : now - sageLinkedAt);
    }

    // Submit exactly the selected player and never turn an absent ally into a
    // self cast. Recommendations have already stopped at TravelAllowsSubmission.
    private bool? SendSageKardia(ActionManager* manager, Plan plan)
    {
        if (!Driving || previewing || !InPvpFight || completed || hasSoftTarget() ||
            manager->ActionQueued || manager->AnimationLock > 0 || plan.Action != Sge.Kardia ||
            objects.LocalPlayer is not { Address: not 0, IsDead: false, CurrentHp: > 0 } player ||
            data.GetExcelSheet<Skill>().GetRowOrDefault(Sge.Kardia) is not { IsPvP: true, TargetArea: false } row ||
            ActionManager.MemberFunctionPointers.UseActionLocation == null) return null;
        var now = Environment.TickCount64;
        var preferred = SelectedAlly(player, visibleTarget())?.GameObjectId ?? 0;
        if (plan.SelectedAid && preferred != plan.Target) return null;
        Span<uint> own = stackalloc uint[64];
        var next = SageRecipient(manager, player, row, own[..CopyStatuses(player, own)], preferred, now);
        if (next.Id == 0 || next.Id != plan.Target) return null;
        var ally = next.Self ? player : objects.SearchById(next.Id) as IPlayerCharacter;
        if (ally == null || ally.GameObjectId != next.Id || !next.Self && (!InParty(ally) || !CanAid(player, ally, row)) ||
            manager->GetActionStatus(ActionType.Action, Sge.Kardia, next.Id) != 0) return null;
        var at = ally.Position;
        var before = manager->LastUsedActionSequence;
        var sent = SendRotationAction(manager, ActionType.Action, Sge.Kardia, next.Id, &at);
        if (sent)
        {
            sageLinkedAt = now;
            var sequence = manager->LastUsedActionSequence;
            log.Information("[贤者循环] 心关本地受理，目标{Recipient}，生命 {Hp}%，新请求序号 {Sequence}，关心状态另行核对。",
                next.Self ? "自己" : next.Selected ? "手选小队成员" : "小队成员", next.Hp,
                sequence == before ? 0u : sequence);
        }
        return sent;
    }

    private bool TrySageField(ActionManager* manager, Field f, Skill row, int range, out Mesotes.Plan plan)
    {
        plan = default;
        if (!InPvpFight || f.Job != Sge.Job || !f.Combat || !row.IsPvP || !row.TargetArea ||
            row.RowId is not (Mesotes.Initial or Mesotes.Relocate) || row.EffectRange == 0 ||
            manager->GetAdjustedActionId(Mesotes.Initial) != row.RowId) return false;
        var origin = f.Player.Position;
        var relocate = row.RowId == Mesotes.Relocate;
        Span<Mesotes.Member> members = stackalloc Mesotes.Member[9];
        var n = 0;
        for (var i = -1; i < Math.Min(8, party.Length); ++i)
        {
            // The action targets the floor, so CanAid and its direct target
            // range would incorrectly reject a teammate 30–35m away.
            if (PartyMember(f.Player, i) is not { } ally || i >= 0 && !InParty(ally)) continue;
            var protectedByUs = relocate && SageTime(ally, Mesotes.Protected, f.Player.EntityId) > 0;
            members[n++] = new(ally.GameObjectId, ally.Position, ally.CurrentHp, ally.MaxHp,
                f.SelectedAlly?.GameObjectId == ally.GameObjectId, protectedByUs);
        }
        if (!Mesotes.TryPick(origin, range, row.EffectRange, members[..n], TryPvpGround, GroundLineClear,
                out plan)) return false;

        // A moving target may have left the footprint during placement.
        // Cancel this attempt; never substitute the caster's feet.
        var id = plan.Primary.Id;
        var mine = id == f.Player.GameObjectId;
        var live = mine ? f.Player : objects.SearchById(id) as IPlayerCharacter;
        return live is { Address: not 0, IsDead: false, CurrentHp: > 0 } && live.GameObjectId == id &&
            (mine || !InDuel && live.IsTargetable && InParty(live)) &&
            Mesotes.Covers(plan.Center, live.Position, row.EffectRange) &&
            Vector3.DistanceSquared(f.Player.Position, plan.Center) <= range * range &&
            GroundLineClear(f.Player.Position, plan.Center) && GroundLineClear(plan.Center, live.Position) &&
            manager->GetAdjustedActionId(Mesotes.Initial) == row.RowId &&
            manager->GetActionStatus(ActionType.Action, row.RowId) == 0;
    }

    private bool SageAllowed(uint id)
    {
        var cfg = Preferences.Current;
        return Sge.Allowed(id, cfg.PvpAutoAbilities, cfg.PvpSageEukrasia, cfg.PvpSageToxikon,
            cfg.PvpSagePhlegma, cfg.PvpSagePneuma, cfg.PvpSageKardia);
    }

    private static float SageTime(IBattleChara target, uint status, uint source = 0)
    {
        foreach (var effect in target.StatusList)
            if (effect.StatusId == status && (source == 0 || effect.SourceId == source))
                return Math.Max(0, effect.RemainingTime);
        return 0;
    }

    private bool SageStationary(long now)
    {
        if (SummonerStationary()) return Sge.Stable(now, sageMovedAt);
        sageMovedAt = now;
        return false;
    }

    private int SageActions(ActionManager* manager, Field f, ReadOnlySpan<uint> self, Span<uint> actions)
    {
        var cfg = Preferences.Current;
        var owner = f.Player;
        if (!SummonerStationary()) sageMovedAt = f.Now;
        var dosis = AdjustJobAction(manager, Sge.Job, Sge.Dosis);
        if (!SageAllowed(dosis)) dosis = 0;
        var phlegma = cfg.PvpSagePhlegma ? AdjustJobAction(manager, Sge.Job, Sge.Phlegma) : 0;
        var toxikon = SageAllowed(Sge.Toxikon) ? AdjustJobAction(manager, Sge.Job, Sge.Toxikon) : 0;
        var prepare = cfg.PvpSageEukrasia && !self.Contains(Sge.EukrasiaBuff) &&
            AdjustJobAction(manager, Sge.Job, Sge.Eukrasia) == Sge.Eukrasia;
        var pneuma = cfg.PvpSagePneuma && AdjustJobAction(manager, Sge.Job, Sge.Pneuma) == Sge.Pneuma;
        var window = new Sge.Window(f.Gcd, SageTime(owner, Sge.EukrasiaBuff),
            manager->Combo.Action == Sge.Phlegma ? manager->Combo.Timer : 0,
            SageTime(owner, Sge.Addersting),
            toxikon == Sge.Toxikon && ActionManager.MemberFunctionPointers.GetCurrentCharges != null
                ? manager->GetCurrentCharges(Sge.Toxikon) : null,
            cfg.PvpSmartBurst && HasBurstTarget(f, false),
            f.Focused || f.Hp <= 60 || f.Hurt >= 2);
        return Sge.Order(actions, window, dosis, phlegma, toxikon, prepare, pneuma);
    }

    private bool SageBarrierNeeded(Field f)
    {
        // Both Kardion and the barrier must be traced back to this Sage.
        // A second Sage's shield must not be mistaken for an intact own link.
        for (var i = -1; i < Math.Min(8, party.Length); ++i)
        {
            if (PartyMember(f.Player, i) is not { } ally ||
                !(Health(ally) <= 70 || i == -1 && f.Focused) ||
                !ally.StatusList.Any(s => s.StatusId == Sge.Kardion && s.SourceId == f.Player.EntityId)) continue;
            return SageTime(ally, Sge.Barrier, f.Player.EntityId) <= 1.5f;
        }
        return false;
    }

    private bool SageTargetReady(Field f, IBattleChara target, uint id, bool lethal = false)
    {
        if (!SageAllowed(id)) return false;
        if (id == Sge.Toxikon)
            return Sge.SpendToxikon(SageTime(target, Sge.ToxikonDebuff, f.Player.EntityId), lethal);
        if (id != Sge.Eukrasia) return true;

        // Eukrasia is cast on self. Validate the intended attack instead of
        // spending a charge merely because a contact was present on the radar.
        if (target.IsDead || !target.IsTargetable || target.CurrentHp == 0 || target.Address == 0 ||
            DirectedEdge(f.Player, target) > Math.Min(25f, RotationRange(25)) ||
            !ActionManager.CanUseActionOnTarget(Sge.Dosis, (GameObject*)target.Address) ||
            ActionManager.GetActionInRangeOrLoS(Sge.Dosis, (GameObject*)f.Player.Address,
                (GameObject*)target.Address) != 0) return false;
        Span<uint> buffer = stackalloc uint[64], own = stackalloc uint[64];
        var effects = buffer[..CopyEnemyStatuses(target, buffer)];
        if (effects.Contains(3180u) || Preferences.Current.PvpAvoidGuarded && PvpGuardPolicy.Guarded(effects) ||
            PvpMitigation.DamageTaken(Sge.EukrasianDosis, effects, own[..CopyStatuses(f.Player, own)]) <= 0)
            return false;
        var dot = SageTime(target, Sge.DosisDot, f.Player.EntityId);
        return Sge.Prepare(dot, dot > 2.5f && SageBarrierNeeded(f));
    }

    private IBattleChara? SageSetupTarget(Field f)
    {
        var basic = data.GetExcelSheet<Skill>().GetRow(Sge.Dosis);
        // Check line of sight, range, preferred target and protection with
        // the basic spell. Its own cast time does not apply to the instant DoT.
        return Choose(f.Player, basic, f.Visible, false, probe: true, opening: true, fullAttack: true);
    }
}
