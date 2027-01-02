using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Blm = LocalToolkit.PvpBlackMagePolicy;
using Tactics = LocalToolkit.PvpBlackMageTactics;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly HashSet<uint> blackMageSubmitted = [];

    // A real PvP button can be affected by another combo preset. Read the
    // native transformation when available, and verify the parent again at send.
    private uint BlackMageButton(ActionManager* manager, uint button)
    {
        return AdjustJobAction(manager, Blm.Job, button);
    }

    private static uint? BlackMageCharges(ActionManager* manager) =>
        ActionManager.MemberFunctionPointers.GetCurrentCharges == null ? null : manager->GetCurrentCharges(Blm.Xenoglossy);

    private bool BlackMagePressure(Field f) => f.Focused || f.Hp <= 65 || Awareness.Active && Awareness.Attackers >= 2;

    private bool BlackMageClose(Field f, bool pressure)
    {
        var radius = data.GetExcelSheet<Skill>().GetRow(Blm.Burst).EffectRange;
        bool Inside(IPlayerCharacter? pc) => pc != null &&
            Vector3.Distance(f.Player.Position, pc.Position) <= radius + pc.HitboxRadius;
        return Blm.UseBurst(f.SelectedEnemy != null, Inside(f.SelectedEnemy), Inside(f.OpenTarget), pressure);
    }

    // The shared LB pass runs before job actions. Don't lock out recovery
    // throughout all six casts of Soul Resonance.
    private bool BlackMageBeforeLimit(ActionManager* manager, Field f, ReadOnlySpan<uint> self)
    {
        if (f.Gcd > 0 || f.AttackTarget == null) return false;
        var recovery = blackMagePlan.Drain == Tactics.Drain.Recover;
        if (!recovery && !BlackMagePressure(f)) return false;
        var limitWindow = f.FullGauge || self.Contains(3222u) || self.Contains(4317u);
        if (!limitWindow && !f.Focused && !recovery) return false;
        var (first, second) = Blm.RecoveryOrder(f.Focused, limitWindow, BlackMageClose(f, true),
            self.Contains(3221u), f.Hp, f.Player.CurrentMp, BlackMageCharges(manager));
        if (recovery && first != Blm.Xenoglossy && second != Blm.Xenoglossy)
        {
            if (first == Blm.Burst) second = Blm.Xenoglossy;
            else first = Blm.Xenoglossy;
        }
        return first != 0 && (TryOffensiveButton(manager, f, self, first) || waitingForTurn) ||
            second != 0 && (TryOffensiveButton(manager, f, self, second) || waitingForTurn);
    }

    private int BlackMageActions(ActionManager* manager, IPlayerCharacter player, ReadOnlySpan<uint> self,
        Span<uint> actions, float gcd, bool close, bool pressure, bool focus, uint recommendation = 0)
    {
        var window = new Blm.Window(!SummonerStationary(), close, pressure, focus, Health(player), BlackMageCharges(manager),
            gcd, Preferences.Current.PvpAutoAbilities, recommendation, recommendation == 0 ? blackMagePlan : default);
        return Blm.Order(actions, self, window, BlackMageButton(manager, Blm.Fire),
            BlackMageButton(manager, Blm.Blizzard), BlackMageButton(manager, Blm.Weave));
    }

    // Practice remains gated by a real Wrath single-target recommendation.
    // A dummy isn't a player. Never run the match's ally, dash or LB search here.
    private bool PlanBlackMagePractice(ActionManager* manager, IPlayerCharacter player, IBattleChara dummy,
        ulong preferred, uint recommendation, out Plan plan)
    {
        plan = default;
        if (dummy is not IBattleNpc { NameId: PvpTargetPolicy.Dummy } || DuelBlocksPractice ||
            !Preferences.Current.PvpPractice || !Blm.PracticeRecommendation(recommendation)) return false;
        Span<uint> buffer = stackalloc uint[64], route = stackalloc uint[8];
        var self = buffer[..CopyStatuses(player, buffer)];
        if (PvpAbilityPolicy.Incapacitated(self)) return false;
        var now = Environment.TickCount64;
        var sheet = data.GetExcelSheet<Skill>();
        var distance = Vector3.Distance(player.Position, dummy.Position);
        var count = BlackMageActions(manager, player, self, route, GcdRemaining(manager),
            distance <= sheet.GetRow(Blm.Burst).EffectRange + dummy.HitboxRadius, false, false, recommendation);
        foreach (var id in route[..count])
        {
            if (id == rejectedAction && now < retryRejected ||
                sheet.GetRowOrDefault(id) is not { IsPvP: true, ClassJob.RowId: Blm.Job, IsRoleAction: false,
                    TargetArea: false, AffectsPosition: false } row) continue;
            if (row.CanTargetSelf && !row.CanTargetHostile)
            {
                if (!PvpTargetPolicy.OffensiveSelf(id) ||
                    manager->GetActionStatus(ActionType.Action, id, player.GameObjectId) != 0 ||
                    !InPvpSight(dummy) || row.EffectRange > 0 && distance > row.EffectRange + dummy.HitboxRadius)
                    continue;
                plan = new(id, player.GameObjectId, dummy.GameObjectId);
                return true;
            }
            if (!IsHostile(row, Blm.Job, true) ||
                manager->GetActionStatus(ActionType.Action, id, dummy.GameObjectId) is not (0 or 565)) continue;
            if (Choose(player, row, preferred, true, only: dummy.GameObjectId) != null)
            {
                plan = new(id, dummy.GameObjectId, dummy.GameObjectId);
                return true;
            }
            if (waitingForTurn) return false;
        }
        state = "黑魔法师等待可用魔法或穿插时机。";
        return false;
    }
}
