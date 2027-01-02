using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skill = Lumina.Excel.Sheets.Action;
using Full = LocalToolkit.PvpFullRotation;
using AttackPass = LocalToolkit.PvpTargetPolicy.AttackPass;
using War = LocalToolkit.PvpWarriorPolicy;
using Smn = LocalToolkit.PvpSummonerPolicy;
using Ast = LocalToolkit.PvpAstrologianPolicy;
using Blm = LocalToolkit.PvpBlackMagePolicy;
using Mesotes = LocalToolkit.PvpSageField;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private IPlayerCharacter? PartyMember(IPlayerCharacter player, int i)
    {
        if (i < 0) return player;
        if (InDuel) return null;
        if (party[i] is not { EntityId: > 0 and not 0xE0000000 } info || info.EntityId == player.EntityId) return null;
        return objects.SearchById(info.EntityId) is IPlayerCharacter
            { IsDead: false, IsTargetable: true, CurrentHp: > 0, Address: not 0 } ally ? ally : null;
    }

    private int HurtParty(IPlayerCharacter player, int radius)
    {
        var count = 0;
        for (var i = -1; i < Math.Min(8, party.Length); ++i)
            if (PartyMember(player, i) is { } ally && Health(ally) is > 0 and <= 70 &&
                Vector3.DistanceSquared(player.Position, ally.Position) <= radius * radius) ++count;
        return count;
    }

    private readonly record struct Aid(uint Action, ulong Target, int Priority);

    private static bool OwnDeployment(IBattleChara target, uint owner, bool friendly)
    {
        foreach (var s in target.StatusList)
            if (PvpJobTiming.CanSpread(friendly, owner, s.SourceId, s.StatusId, s.RemainingTime)) return true;
        return false;
    }

    private Aid SelectSupport(ActionManager* manager, Field f, ReadOnlySpan<uint> self, ReadOnlySpan<uint> actions)
    {
        var ast = f.Job == Ast.Job;
        if (f.Now < nextSupport || !ast && !f.Combat && f.Distance > 30 && f.Hurt == 0 && f.Job is not (38 or 40))
            return default;
        var sheet = data.GetExcelSheet<Skill>();
        Span<uint> storage = stackalloc uint[64];
        Aid best = default;
        var preferred = f.SelectedAlly?.GameObjectId ?? 0;
        foreach (var id in actions)
        {
            if (sheet.GetRowOrDefault(id) is not { } row || !CanTry(manager, f, row) ||
                !row.IsRoleAction && !Preferences.Current.PvpAutoAbilities ||
                (ast && !row.IsRoleAction ? AstButton(manager, Full.Parent(id)) :
                    manager->GetAdjustedActionId(Full.Parent(id))) != id || row.TargetArea ||
                ast && id is Ast.Benefic or Ast.DoubleBenefic && ActionManager.MemberFunctionPointers.UseActionLocation == null ||
                id == 43255 && f.Player.CurrentMp < 2000) continue;
            if (id == PvpSagePolicy.Kardia)
            {
                var next = SageRecipient(manager, f.Player, row, self, preferred, f.Now);
                if (next.Id != 0 && TimeSageLink(manager, f, next, self.Contains(PvpSagePolicy.KardiaBuff)))
                    return new(id, next.Id, next.Hp);
                continue;
            }
            if (id == PvpWhiteMageHeal.CureIII)
            {
                var center = WhiteMageCureTarget(manager, f, row, self, preferred);
                if (center.Id != 0) return new(id, center.Id, center.Hp);
                continue;
            }
            var hurt = ast ? row.EffectRange == 20 ? f.Group.Hurt20 : f.Group.Hurt15 :
                row.EffectRange is > 0 and < 25 ? HurtParty(f.Player, row.EffectRange) : f.Hurt;
            if (id == 29429 && AutomaticOffense && f.Combat && f.Hp > 75 && hurt < 2 &&
                self.Contains(2026u) && PartnerNeedsWaltz(f.Player))
                return manager->GetActionStatus(ActionType.Action, id, f.Player.GameObjectId) == 0
                    ? new(id, f.Player.GameObjectId, f.Hp) : default;
            // Try the selected ally first. Failed checks leave normal triage intact.
            for (var i = preferred != 0 ? -2 : -1; i < Math.Min(8, party.Length); ++i)
            {
                var mine = i == -1;
                if (mine ? !row.CanTargetSelf : !row.CanTargetParty) continue;
                var ally = i == -2 ? f.SelectedAlly : PartyMember(f.Player, i);
                if (ally == null || i >= 0 && ally.GameObjectId == preferred) continue;
                bool? ownDeployment = id == 29234 && AutomaticOffense ?
                    OwnDeployment(ally, f.Player.EntityId, true) : null;
                if (ownDeployment == false) continue;
                var hp = Health(ally);
                var edge = mine ? 0 : Edge(f.Player, ally);
                var rank = ast ? Ast.Priority(id, hp, mine, f.Group) :
                    id == 29431 ? (mine ? 200 : 100 - hp) : hp;
                if (!PvpHealerSupport.BetterRecipient(preferred, ally.GameObjectId, rank, best.Target, best.Priority) ||
                    edge > RotationRange(row.Range) ||
                    !PvpHealerSupport.Allow(id, f.Hp, hp, mine, hurt, f.Enemies, edge, self,
                        storage[..CopyStatuses(ally, storage)], f.Group, preferred: i == -2, offset: ActiveOffset, ownDeployment: ownDeployment)) continue;
                if (!mine && !CanAid(f.Player, ally, row)) continue;
                if (manager->GetActionStatus(ActionType.Action, id, ally.GameObjectId) != 0) continue;
                best = new(id, ally.GameObjectId, rank);
                if (i == -2) break;
            }
        }
        return best;
    }

    private bool SendSupport(ActionManager* manager, Field f, Aid aid)
    {
        var before = submitted;
        var id = aid.Action;
        if (!SendFull(manager, f, new(id, aid.Target, 0, SupportOnly: true,
                ExactHeal: f.Job == Ast.Job && id is Ast.Benefic or Ast.DoubleBenefic,
                SelectedAid: aid.Target == f.SelectedAlly?.GameObjectId))) return false;
        if (submitted == before) return true; // Rejection consumes this tick, not the other heals.
        nextSupport = f.Now + 650;
        retryFull[id] = f.Now + (id == PvpSagePolicy.Kardia ? PvpSagePolicy.KardiaRecastMs :
            id is 29234 or 29431 ? 12000 : 1200);
        return true;
    }

    private bool TryLimits(ActionManager* manager, Field f, ReadOnlySpan<uint> self)
    {
        var sheet = data.GetExcelSheet<Skill>();
        Span<uint> orderedLimits = stackalloc uint[9];
        scoped ReadOnlySpan<uint> candidates = PvpAllLimits.Actions(f.Job);
        if (f.Job == Blm.Job && AutomaticOffense)
            candidates = orderedLimits[..PvpBlackMageTactics.Limits(orderedLimits, self, blackMagePlan)];
        else if (ViperEnabled(f.Job) && self.Contains(4094u))
            candidates = orderedLimits[..ViperLimits(manager, f, self, orderedLimits)];
        foreach (var id in candidates)
        {
            if (!f.Combat && id != Ast.Oracle && !PvpTacticalPolicy.OpeningLimit(id) &&
                !ViperContinuation(f.Job, id, self)) continue;
            if (PvpAllLimits.IsLimit(id) && !f.FullGauge || sheet.GetRowOrDefault(id) is not { } row ||
                !CanTry(manager, f, row)) continue;
            // Seraphic Halo replaces Broil for 20s. Leave the real filler to
            // JobActions so Adloquium and Biolysis can still use the GCD.
            if (id == 41500 && AutomaticOffense && AdjustJobAction(manager, f.Job, 29231) == id) continue;
            if (HoldOffensiveLimit(f.Player, id, f.Now)) continue;
            if (id == PvpDancerPolicy.Limit && AutomaticOffense && Preferences.Current.PvpSmartLimit &&
                !DancerLimitReady(f)) continue;
            if (f.Job == Blm.Job)
            {
                if (id is Blm.Flare or Blm.Freeze && !self.Contains(3222u) ||
                    id is Blm.FlareStar or Blm.FrostStar && !self.Contains(4317u) ||
                    BlackMageButton(manager, Blm.Parent(id)) != id) continue;
            }
            else
            {
                var parent = Full.Parent(id);
                if (parent != id && (f.Job == Ast.Job ? AstButton(manager, parent) : manager->GetAdjustedActionId(parent)) != id) continue;
            }
            if (id == 29516 && HoldNinjaChain(f.Player, id)) continue;
            if (id is 29554 or 39173 or 29469)
            {
                var buff = id == 29554 ? 2863u : id == 39173 ? 4094u : 3052u;
                var effect = f.Player.StatusList.FirstOrDefault(s => s.StatusId == buff);
                if (effect == null || !PvpAllLimits.Finish(id, effect.Param & 255, effect.RemainingTime)) continue;
            }
            if (id == 41498 && row.CanTargetSelf && (f.Hurt >= 2 || f.Hp <= 45) &&
                PvpAllLimits.Allow(id, f.Hp, 0, f.Enemies, f.Hurt, f.Distance, self, []))
            {
                if (f.SelectedAlly is { } ally && CanAid(f.Player, ally, row) &&
                    SendFull(manager, f, new(id, ally.GameObjectId, 0, SupportOnly: true, SelectedAid: true))) return true;
                if (f.SelectedEnemy != null && (TryOffensiveButton(manager, f, self, id, limit: true,
                        selectedOnly: true) || waitingForTurn)) return true;
                if (SendFull(manager, f, new(id, f.Player.GameObjectId, 0, SupportOnly: true))) return true;
            }
            if (TryOffensiveButton(manager, f, self, id, limit: true)) return true;
            if (waitingForTurn) return true;
        }
        return false;
    }

    // A transformed combo step can expire before the statuses or combo timer
    // catch up. Give the real base chain a chance on the nearest clear contact,
    // including before combat starts and with no visible target selected.
    private bool TryOpeningStrike(ActionManager* manager, Field f, ReadOnlySpan<uint> self)
    {
        if (!AutomaticOffense || f.Gcd > 0 || waitingForTurn ||
            (f.OpenTarget ?? f.AttackOpenTarget) is not { } contact) return false;
        var basic = PvpTargetPolicy.BasicAttack(f.Job);
        var step = Full.Step(f.Job, manager->Combo.Action, manager->Combo.Timer);
        var first = AdjustJobAction(manager, f.Job, step == 0 ? basic : step);
        if (TryContactAttack(manager, f, self, first, contact) || waitingForTurn) return true;
        if (step == 0 || step == basic) return false;
        var starter = AdjustJobAction(manager, f.Job, basic);
        return starter != first && TryContactAttack(manager, f, self, starter, contact);
    }

    private bool TryContactAttack(ActionManager* manager, Field f, ReadOnlySpan<uint> self, uint id,
        IPlayerCharacter contact)
    {
        if (!Full.IsBasic(f.Job, id) || data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not
                { ActionCategory.RowId: 2 or 3, IsRoleAction: false } row ||
            !DirectHostile(row) || DirectedEdge(f.Player, contact) > ProbeRange(row.Range)) return false;
        return TryOffensiveButton(manager, f, self, id, openingOn: contact.GameObjectId);
    }

    private bool TryOffensiveButton(ActionManager* manager, Field f, ReadOnlySpan<uint> self, uint id,
        bool limit = false, ulong executeOn = 0, bool selectedOnly = false, AttackPass pass = AttackPass.Normal, ulong buildOn = 0,
        IPlayerCharacter? danceOn = null, ulong markOn = 0, ulong openingOn = 0)
    {
        if (data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not { } row || !CanTry(manager, f, row) ||
            !limit && (PvpAllLimits.IsLimit(id) || row.ActionCategory.RowId == 15)) return false;
        if (pass != AttackPass.Normal && (!row.CanTargetHostile || row.TargetArea || row.AffectsPosition ||
            PvpDisplacementCatalog.Get(id).IsMovement || Full.Retreat(id) ||
            PvpExecution.Estimate(id, self, client.TerritoryType) <= 0)) return false;
        if (id == PvpPaladinPolicy.Sheltron && !OffensiveSheltronReady(f, self)) return false;
        if (id == PvpMachinistPolicy.Analysis)
            return TryMachinistAnalysis(manager, f, self);
        var elixirOnly = pass == AttackPass.Elixir;
        var pursuitTarget = elixirOnly ? f.Pursuit?.GameObjectId ?? 0 : 0;
        if (pass == AttackPass.Selected)
        {
            if (f.SelectedEnemy == null || f.SelectedEnemy.GameObjectId != f.Visible) return false;
            selectedOnly = true;
        }
        var pull = id == War.Blota;
        if (PvpTacticalPolicy.PauseEngage(ShouldAvoidEngage, row.AffectsPosition, Full.Retreat(id), pull)) return false;
        var openPull = pull && f.ZoneUse == 18 && Preferences.Current.PvpWarriorFrontlinePull;
        var pullTarget = pull && !elixirOnly && f.SelectedEnemy is { } picked && DirectedEdge(f.Player, picked) is > 5 and var pullEdge &&
            pullEdge <= RotationRange(row.Range)
            ? picked : null;
        if (pull && ((!openPull && !f.Combat) || f.Distance <= 5 && pullTarget == null || self.Contains(4284u))) return false;
        if (pull && !openPull && f.ZoneUse == 18 && AllowsOffensiveDash(War.Rend) &&
            manager->GetAdjustedActionId(War.Rend) == War.Rend &&
            (pullTarget ?? f.Nearest) is { } rendTarget &&
            PvpDisplacementPolicy.AllowsTarget(f.Visible, rendTarget.GameObjectId) &&
            manager->GetActionStatus(ActionType.Action, War.Rend, rendTarget.GameObjectId) is 0 or 565)
            return false;
        var reserve = Preferences.Current.PvpBurstAfterGuard && PvpGuardImpact.Reserve(id) &&
            (id != 29483 || PvpGuardPolicy.NeedsEnemy(id, f.Hp, f.Hurt));
        var useContact = id == Blm.Burst || reserve && (!row.CanTargetHostile || row.TargetArea) ||
            Preferences.Current.PvpAvoidGuarded && PvpGuardPolicy.NeedsEnemy(id, f.Hp, f.Hurt);
        var directed = AutomaticOffense && DirectHostile(row);
        var ninjaSetup = NinjaEnabled(f.Job) && id is 29507 or 29511;
        var enemy = (IBattleChara?)(ninjaSetup ? f.AttackOpenTarget : useContact ? f.OpenTarget : f.Nearest);
        var selectedContact = (!row.CanTargetHostile || row.TargetArea) && id != 41457 &&
            (useContact || PvpGuardPolicy.NeedsEnemy(id, f.Hp, f.Hurt)) &&
            SelectedContact(f, row, self);
        if (danceOn != null)
        {
            if (f.Job != PvpDancerPolicy.Job || danceOn.GameObjectId != dancerFollowTarget ||
                SeductionBudget(f.Player, danceOn, Environment.TickCount64) <= 0) return false;
            enemy = danceOn;
        }
        else if (id == 41457 && useContact)
        {
            var marked = MarkedVictim(f.Player.EntityId, 3206);
            if (marked == 0 || !GuardAllowsAction(id, marked)) return false;
            enemy = objects.SearchById(marked) as IBattleChara;
        }
        else if (selectedContact)
            enemy = f.SelectedEnemy;
        else if (id == Smn.Comet && f.ElixirEnemy is { } caster && DrinkingElixir(caster) &&
            Edge(f.Player, caster) <= Math.Min(row.Range, RotationRange(row.Range)) &&
            GuardAllowsAction(id, caster.GameObjectId))
            enemy = caster;
        else if (reserve && (!row.CanTargetHostile || row.TargetArea))
            enemy = BurstContact(f, id, self);
        else if (!reserve && useContact && f.Nearest != null && f.Nearest != f.OpenTarget &&
            CanFinishGuarded(id, f.Nearest)) enemy = f.Nearest;
        if (!directed && useContact && enemy == null && !PvpDisplacementCatalog.Get(id).EnemyTargeted) return false;
        if (row.CanTargetHostile && !row.TargetArea)
        {
            if (directed ? f.AttackTarget == null || f.AttackDistance > ProbeRange(row.Range) :
                    f.Nearest == null || f.Distance > ProbeRange(row.Range)) return false;
            // Probe without turning until the resolved action is actually usable.
            enemy = Choose(f.Player, row, f.Visible, true, probe: true, opening: true,
                skipGuard: !limit && !PvpMitigation.BypassesGuard(id), frontlinePull: pull, fullAttack: true,
                only: openingOn != 0 ? openingOn : pursuitTarget != 0 ? pursuitTarget : danceOn?.GameObjectId ??
                    (markOn != 0 ? markOn : selectedOnly || pullTarget != null ? f.Visible : buildOn != 0 ? buildOn : executeOn),
                limitField: limit ? f : null,
                elixirOnly: elixirOnly);
            if (enemy == null && openingOn == 0 && danceOn == null && markOn == 0 && executeOn == 0 && buildOn == 0 && !pull && !limit && !PvpMitigation.BypassesGuard(id) && !row.AffectsPosition)
                enemy = Choose(f.Player, row, f.Visible, true, probe: true, opening: true, fullAttack: true,
                    only: selectedOnly ? f.Visible : pursuitTarget,
                    elixirOnly: elixirOnly);
            if (enemy == null) return false;
        }
        else if (!row.CanTargetSelf && !row.TargetArea) return false;
        if (f.Job == PvpSagePolicy.Job && id is PvpSagePolicy.Eukrasia or PvpSagePolicy.Toxikon)
        {
            if (id == PvpSagePolicy.Eukrasia)
            {
                if (manager->GetActionStatus(ActionType.Action, id, f.Player.GameObjectId) != 0 ||
                    AdjustJobAction(manager, f.Job, PvpSagePolicy.Dosis) != PvpSagePolicy.Dosis) return false;
                enemy = SageSetupTarget(f);
            }
            if (enemy == null || !SageTargetReady(f, enemy, id, executeOn != 0)) return false;
        }
        var distance = enemy == null ? float.PositiveInfinity :
            directed || ninjaSetup || id == PvpSagePolicy.Eukrasia ? DirectedEdge(f.Player, enemy) : Edge(f.Player, enemy);
        Span<uint> buffer = stackalloc uint[64];
        var effects = buffer[..(enemy == null ? 0 : CopyEnemyStatuses(enemy, buffer))];
        if (buildOn != 0 && (enemy == null || enemy.GameObjectId != buildOn || HasActiveGuard(enemy) ||
            !OwnWildfire(f.Player.EntityId, enemy, out _, out _))) return false;
        if (executeOn != 0 && (enemy == null || enemy.GameObjectId != executeOn ||
            !Preferences.Current.PvpAvoidGuarded && !PvpMitigation.CanFocus(id, effects) ||
            !CanExecuteAtImpact(enemy, f.Now, id, PvpTargetPolicy.EffectiveHp(enemy.CurrentHp, enemy.MaxHp,
                enemy.ShieldPercentage, PvpMitigation.DamageTaken(id, effects, self)),
                FocusVotes(enemy.EntityId, f.Now), self, client.TerritoryType))) return false;
        if (id == 29537 && enemy != null && !enemy.StatusList.Any(s =>
                s.StatusId == 3202 && s.SourceId == f.Player.EntityId))
            for (var i = 0; i < effects.Length; ++i) if (effects[i] == 3202) effects[i] = 0;
        if (markOn != 0 && (id != 29549 || enemy?.GameObjectId != markOn ||
            manager->GetAdjustedActionId(29549) != 29549)) return false;
        var targetHp = enemy == null ? 0 : Health(enemy);
        if (limit)
        {
            if (!PvpAllLimits.Allow(id, f.Hp, targetHp, f.Enemies, f.Hurt, distance, self, effects,
                    lethalGuard: Preferences.Current.PvpAvoidGuarded && row.CanTargetHostile &&
                        PvpGuardPolicy.Guarded(effects), offset: ActiveOffset)) return false;
        }
        else
        {
            if (enemy == null) return false;
            if (AutomaticOffense && id is 29091 or 29738)
            {
                if (!PvpJobTiming.Shadowbringer(f.Hp, self)) return false;
            }
            else if (!(NinjaEnabled(f.Job) && id is 29504 or 29512 or 29514
                     ? NinjaAreaReady(f, id, enemy, self)
                     : Full.Utility(id, f.Hp, targetHp, f.Enemies, distance, self, effects))) return false;
            if (AutomaticOffense && id is 29481 or 29483 && !PvpJobTiming.MonkReady(id, f.Hp, self,
                    id == 29483 ? RemainingEffect(f.Player, 3171) : 0)) return false;
            if (AutomaticOffense && id == 41500 && !self.Contains(4327u)) return false;
            if (id == Ast.Macrocosmos && f.Group.Enemies20 < 2 && f.Group.Hurt20 == 0 && targetHp > 35) return false;
            if (id == 41457 && f.Player.StatusList.Any(s => s.StatusId == 4308 && s.RemainingTime > 1.2f) &&
                targetHp > 15) return false;
            if (id == 39189 && manager->GetActionStatus(ActionType.Action, 39185, f.Player.GameObjectId) == 0)
                return false;
            if (id == 39213 && (self.Contains(4102u) || !SummonerStationary() || summonerStand.ElapsedMs < 850))
                return false;
            if (id == 39214 && (SummonerStationary() || !self.Contains(4102u))) return false;
            if (row.CanTargetSelf && !row.CanTargetHostile && !row.TargetArea)
            {
                if (row.EffectRange > 0 && Vector3.Distance(enemy.Position, f.Player.Position) >
                    row.EffectRange + enemy.HitboxRadius) return false;
                if (row.EffectRange == 0 && distance > (ninjaSetup
                        ? 20 : f.Job is 20 or 21 or 30 or 34 or 39 or 41 ? 15 : 25))
                    return false;
                if (id is War.Cyclone or War.Wrath or War.Orogeny &&
                    WarriorMovingOut(enemy.GameObjectId, f.Player.HitboxRadius, id)) return false;
            }
            if ((row.AffectsPosition || Full.Retreat(id)) &&
                !AutoDashMovement(id, distance, f.Hp, targetHp, self.Contains(1345u), Preferences.Current.PvpDash)) return false;
        }
        // A lone melee opponent cannot be replaced by a better victim for
        // Sepulchre. Give a faster ready Holy one pass through the same gates.
        if (id == PvpPaladinPolicy.Sepulchre && executeOn == 0 && enemy != null &&
            f.Job == PvpPaladinPolicy.Job && f.Gcd == 0 && ArrivalRisk(enemy, row, Environment.TickCount64))
        {
            var fast = PvpPaladinPolicy.Holy;
            var slowMs = PvpArrivalPolicy.Delay(id, impactTiming.Typical(id), 0);
            var fastMs = PvpOffensePolicy.Delay(fast, impactTiming.Typical(fast), 0);
            foreach (var status in f.Player.StatusList)
            {
                if (status.StatusId != 4282 ||
                    !PvpArrivalPolicy.PreferHoly(status.RemainingTime, slowMs, fastMs)) continue;
                var sent = submitted;
                if (TryOffensiveButton(manager, f, self, fast, selectedOnly: selectedOnly, pass: pass) || waitingForTurn)
                {
                    if (sent != submitted && Preferences.Current.PvpOffenseDiagnostics)
                        log.Information("[进攻判断] 落点风险，葬送剑预备剩余 {Seconds:F1} 秒，改为自动提交圣灵，预计 {Fast} 毫秒，原候选 {Slow} 毫秒。游戏确认另计。",
                            status.RemainingTime, fastMs, slowMs);
                    return true;
                }
                break;
            }
        }
        if (row.TargetArea) return FullGround(manager, f, row, enemy);
        var target = f.Player.GameObjectId;
        if (row.CanTargetHostile)
        {
            if (enemy == null || manager->GetActionStatus(ActionType.Action, id, enemy.GameObjectId) is not (0 or 565) ||
                Choose(f.Player, row, f.Visible, true, only: enemy.GameObjectId, frontlinePull: pull,
                    fullAttack: true, elixirOnly: elixirOnly) == null) return false;
            if (limit && id == 29515 && HoldNinjaOpener(enemy, id, f.Visible)) return false;
            target = enemy.GameObjectId;
            // Only prime the same, already validated burst victim. A failed
            // mark check must let the original attack proceed on this tick.
            if (id is 29545 or 29546 && AutomaticOffense && Preferences.Current.PvpSmartBurst &&
                Preferences.Current.PvpAutoAbilities && pass != AttackPass.Elixir &&
                PvpJobTiming.MarkFirst(id, f.Hp, f.Focused, enemy.CurrentHp, self.Contains(4308u),
                    executeOn != 0, DrinkingElixir(enemy)) &&
                manager->GetAdjustedActionId(29549) == 29549 &&
                manager->GetActionStatus(ActionType.Action, 29549, target) == 0 &&
                (TryOffensiveButton(manager, f, self, 29549, markOn: target) || waitingForTurn)) return true;
        }
        var before = submitted;
        if (danceOn != null && !PvpDancerPolicy.CanLand(id,
                SeductionBudget(f.Player, danceOn, Environment.TickCount64),
                Preferences.Current.PvpImpactPrediction ? impactTiming.Typical(id) : 0)) return false;
        var support = !row.CanTargetHostile && !useContact && danceOn == null;
        if (pursuitTarget != 0 && (target != pursuitTarget || !DrinkingElixir(enemy))) return false;
        if (!SendFull(manager, f, new(id, target, enemy?.GameObjectId ?? 0, SupportOnly: support))) return false;
        if (before != submitted)
        {
            if (f.Job == Blm.Job && AutomaticOffense) TraceBlackMage(f, id, enemy, self);
            if (ViperEnabled(f.Job) && PvpViperPolicy.Follow(id)) TraceViperSubmission(f, id);
            if (NinjaEnabled(f.Job) && PvpNinjaPolicy.Lockout(id) != 0 && Preferences.Current.PvpOffenseDiagnostics)
                log.Information("[进攻判断] 忍者自动提交忍术 {Action}，体力 {Hp}%，受压 {Pressure}。游戏确认和效果另计。",
                    id, f.Hp, f.Focused);
            if (id == 29234) retryFull[id] = f.Now + 12000;
            if (id == 39214) retryFull[39213] = f.Now + 3500;
            if (limit && PvpAllLimits.IsLimit(id)) retryFull[id] = f.Now + 3000;
        }
        return true;
    }

    private bool FullGround(ActionManager* manager, Field f, Skill row, IBattleChara? enemy)
    {
        var id = row.RowId;
        if (Full.UtilityMovement(id) || ObjectiveBlocksDash(id, affectsPosition: row.AffectsPosition) ||
            ActionManager.MemberFunctionPointers.UseActionLocation == null ||
            manager->GetActionStatus(ActionType.Action, id) != 0 ||
            manager->GetAdjustedActionId(id) != id) return false;
        var origin = f.Player.Position;
        var aim = origin;
        var placement = Math.Min(row.Range, RotationRange(row.Range));
        Mesotes.Plan field = default;
        switch (id)
        {
            case Smn.Comet:
                if (enemy == null || Edge(f.Player, enemy) > placement) return false;
                var offset = enemy.Position - origin;
                aim += offset * Math.Min(1, (placement - .25f) / Math.Max(.1f, offset.Length()));
                break;
            case Mesotes.Initial: case Mesotes.Relocate:
                if (!TrySageField(manager, f, row, placement, out field)) return false;
                break;
            case 29237:
                if (f.SelectedAlly is { } ally && InParty(ally) &&
                    Vector3.DistanceSquared(origin, ally.Position) <= placement * placement)
                    aim = ally.Position;
                break;
            case 39215: case 29094:
                break;
            default: return false;
        }
        var point = field.Center;
        var placed = field.Count > 0 || TryPvpGround(origin, aim, Math.Max(1f, placement), out point);
        if (!placed && aim != origin && id == 29237)
            placed = TryPvpGround(origin, origin, placement, out point);
        if (!placed || !CanSendFull(manager, f) || ChitenGround(f.Player, id, point, f.Now) ||
            !DuelTargetValid(enemy?.GameObjectId ?? 0))
            return false;
        if ((Preferences.Current.PvpAvoidGuarded && PvpGuardPolicy.NeedsEnemy(id, f.Hp, f.Hurt) ||
             Preferences.Current.PvpBurstAfterGuard && PvpGuardImpact.Reserve(id)) &&
            (enemy == null || !GuardAllowsAction(id, enemy.GameObjectId)))
            return false;
        if (id == 29237 && ActionManager.MemberFunctionPointers.GetExtraParamForSummonAction == null) return false;
        var extra = id == 29237 ? ActionManager.GetExtraParamForSummonAction(id) : 0u;
        if (ObjectiveBlocksDash(id, affectsPosition: row.AffectsPosition)) return false;
        if (!TravelAllowsSubmission(manager, id)) return true;
        submitting = true;
        try
        {
            retryFull[id] = f.Now + 1500;
            nextTick = f.Now + 200;
            var seq = manager->LastUsedActionSequence;
            var requestAt = Environment.TickCount64;
            if (!RecordAttempt(manager, id, f.Now, seq,
                SendRotationAction(manager, ActionType.Action, id, 0xE0000000UL, &point, extra),
                enemy?.GameObjectId ?? 0, requestAt, ground: true))
            {
                state = $"「{row.Name}」落点未被接受，继续检查其他技能。";
                return true;
            }
            if (id == 29094) saltedGround = (f.Player.EntityId, client.TerritoryType, f.Now, point);
            if (field.Count > 0)
            {
                if (id == Mesotes.Initial) retryFull[Mesotes.Relocate] = f.Now + 1500;
                log.Information("[贤者循环] 中庸之道{Stage}本地受理，优先保护{Who}，生命 {Hp:F1}%，落点距本人 {Range:F1} 米、距目标 {Gap:F1} 米，预计覆盖 {Count} 人。",
                    id == Mesotes.Initial ? "首放" : "移位",
                    field.Primary.Id == f.Player.GameObjectId ? "自己" : "小队成员",
                    field.Primary.Hp * 100d / field.Primary.MaxHp, Vector3.Distance(origin, point),
                    Vector3.Distance(point, field.Primary.Position), field.Count);
            }
            ++submitted;
            lastCast = f.Now;
            state = $"自动循环中，已提交「{row.Name}」。";
            return true;
        }
        finally { submitting = false; }
    }
}
