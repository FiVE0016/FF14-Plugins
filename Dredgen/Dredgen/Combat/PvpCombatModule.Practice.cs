using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using Full = LocalToolkit.PvpFullRotation;
using Skill = Lumina.Excel.Sheets.Action;
using static LocalToolkit.PvpTargetPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    // Practice never repurposes a real player as a target. Choose and
    // DuelTargetValid both verify the dummy, including on the final frame.
    private void PracticeRotation(ActionManager* manager, IPlayerCharacter player, ulong visible, long now, bool combat)
    {
        if (!Preferences.Current.PvpPractice || DuelBlocksPractice || !DuelTargetValid(0)) return;
        if (!Preferences.Current.PvpAllSkills)
        {
            BasicRotation(manager, player, visible, now);
            return;
        }
        var job = player.ClassJob.RowId;
        if (fullJob != job) { ResetFullRotation(); fullJob = job; }
        var sheet = data.GetExcelSheet<Skill>();
        if (sheet.GetRowOrDefault(BasicAttack(job)) is not { } basic ||
            Choose(player, basic, visible, false, probe: true, opening: true) is not { } dummy)
        {
            state = "等待射程和视线内的狼狱木人。";
            return;
        }
        var f = new Field(player, visible, now, combat, job, 0, 0, GcdRemaining(manager), Health(player),
            null, Edge(player, dummy), 1, 0, false, dummy.CurrentHp, null, default, null, null, false);
        Span<uint> statuses = stackalloc uint[64], buttons = stackalloc uint[17];
        var own = statuses[..CopyStatuses(player, statuses)];
        var ids = buttons[..JobActions(manager, f, own, buttons)];
        foreach (var id in ids)
        {
            if (sheet.GetRowOrDefault(id) is not { } row || !CanTry(manager, f, row) ||
                row.TargetArea || row.AffectsPosition || PvpDisplacementCatalog.Get(id).IsMovement ||
                row.ActionCategory.RowId == 15 || PvpAllLimits.IsLimit(id) ||
                row.ActionCategory.RowId == 4 && !Preferences.Current.PvpAutoAbilities ||
                job == PvpSagePolicy.Job && !SageTargetReady(f, dummy, id)) continue;
            var target = dummy.GameObjectId;
            if (!row.CanTargetHostile)
            {
                // Restrict self actions to Sage preparation and direct offensive
                // area hits. No heal, travel or unrelated buff at a dummy.
                if (!row.CanTargetSelf || id != PvpSagePolicy.Eukrasia &&
                    (row.EffectRange <= 0 || f.Distance > row.EffectRange || PvpExecution.Estimate(id, own, 0) <= 0)) continue;
                target = player.GameObjectId;
            }
            else if (Choose(player, row, visible, true, only: target) == null)
            {
                if (waitingForTurn) return;
                continue;
            }
            if (SendFull(manager, f, new(id, target, dummy.GameObjectId))) return;
        }
        state = "等待木人练习技能就绪。";
    }

    // A small native combo for users who disable the full plan. The expanded
    // controller still owns survival before entry. No virtual key is queried.
    private void BasicRotation(ActionManager* manager, IPlayerCharacter player, ulong visible, long now, ulong drinker = 0)
    {
        var job = player.ClassJob.RowId;
        var step = job == PvpWarriorPolicy.Job ? WarriorAttack(manager, player) :
            Full.Step(job, manager->Combo.Action, manager->Combo.Timer);
        var id = AdjustJobAction(manager, job, step == 0 ? BasicAttack(job) : step);
        if (data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not
            { IsPvP: true, CanTargetHostile: true, TargetArea: false, AffectsPosition: false,
                ActionCategory.RowId: 2 or 3 } row || row.ClassJob.RowId != job ||
            PvpDisplacementCatalog.Get(id).IsMovement || GcdRemaining(manager) > 0 ||
            job == PvpSagePolicy.Job && !SageAllowed(id) ||
            row.Cast100ms > 0 && id is not (29402 or 29391) &&
            !(UseCastSafety && OffensiveCast(row) ? CastReady(row, now) :
                PvpWhiteMagePolicy.HardCast(id) ? WhiteMageCastReady(id, now) :
                job == PvpSagePolicy.Job ? SageStationary(now) : SummonerStationary()) ||
            Choose(player, row, visible, true, only: drinker, elixirOnly: drinker != 0) is not { } enemy)
        {
            if (drinker != 0) return;
            if (!waitingForTurn && TryBasicAdvance(manager, player, visible, now)) return;
            if (TrySprint(manager, player, now)) return;
            state = "基础连击等待技能、目标或站定。";
            return;
        }
        var plan = new Plan(id, enemy.GameObjectId, enemy.GameObjectId);
        if (ReadyToSubmit(manager, plan) && Driving && !manager->ActionQueued && now >= holdUntil &&
            visibleTarget() == visible && !hasSoftTarget()) SubmitPlan(manager, plan, visible, now);
    }
}
