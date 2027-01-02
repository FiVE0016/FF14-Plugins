using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using Dash = LocalToolkit.PvpDisplacementPolicy;
using Kind = LocalToolkit.PvpDisplacementKind;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    internal enum DashInput { Other, Native, Refused, Placed }

    // Route before the ordinary lowest-effective-HP pass, including before its
    // basic-combo reservation. Do not consume non-movement replacements.
    internal DashInput RouteDashInput(ActionManager* manager, uint button, ref ulong target)
    {
        if (disposed || submitting || routing || manager == null || !framework.IsInFrameworkUpdateThread ||
            !PvpDisplacementCatalog.CanResolve(button) || !client.IsPvP || !InPvp() ||
            completed || !CanQueryActions() ||
            objects.LocalPlayer is not { Address: not 0, IsDead: false, CurrentHp: > 0 } player) return DashInput.Other;
        routing = true;
        try
        {
            var id = manager->GetAdjustedActionId(button);
            var spec = PvpDisplacementCatalog.Get(id);
            if (!spec.IsMovement || data.GetExcelSheet<Skill>().GetRowOrDefault(id) is not { IsPvP: true } row ||
                row.ClassJob.RowId != player.ClassJob.RowId) return DashInput.Other;
            var now = Environment.TickCount64;
            // A manual dash press can sit in a queue before the actual movement.
            // Give up any previous automatic return even if this press is later rejected.
            departure = default;
            pursuitControl.ReleaseFor(PvpPursuitInput.OtherAction, now);
            if (manager->ActionQueued && dashIntents.TryGetValue(id, out var queued) &&
                queued.Active(player.EntityId, client.TerritoryType, now))
                return DashInput.Refused;
            holdUntil = Math.Max(holdUntil, now + 500);
            restWindow.Reset();
            cometWindow.Reset();
            sprintWindow.Reset();
            if (!Preferences.Current.PvpSmartDash) return DashInput.Native;
            if (DuelBlocksPractice && !DuelTargetValid(0)) return DashInput.Refused;
            var selected = DashSelection();
            var pinned = Dash.Pinned(0, selected, target, player.GameObjectId);
            if (spec.Kind == Kind.Return)
            {
                if (pinned != 0) return DashInput.Refused;
                dashIntents[id] = new(id, player.EntityId, client.TerritoryType, 0, 0, now + DashQueueMs);
                return DashInput.Native;
            }

            Span<Vector3> threats = stackalloc Vector3[MaxDashContacts];
            if (spec.FreeAim)
            {
                if (spec.Kind != Kind.Ground)
                {
                    // Let the game's normal queue accept the key. Aim at the
                    // execution callback, after possible camera-facing tweaks.
                    dashIntents[id] = new(id, player.EntityId, client.TerritoryType, pinned, 0, now + DashQueueMs);
                    return DashInput.Native;
                }
                var count = pinned == 0 ? DashThreats(player, threats, out _) : 0;
                if (count == 0 && pinned == 0) return DashInput.Native;
                if (ActionManager.MemberFunctionPointers.UseActionLocation == null ||
                    manager->ActionQueued || manager->AreaTargetingActionId != 0 ||
                    manager->GetActionStatus(ActionType.Action, id) != 0 ||
                    !TryDashPoint(player, spec, pinned, threats[..count], false, out var point) ||
                    DashSelection() != selected || manager->GetAdjustedActionId(button) != id) return DashInput.Refused;
                var ok = manager->UseActionLocation(ActionType.Action, id, NoDashTarget, &point, 0, 0);
                if (ok) nextMove = now + 1250;
                return ok ? DashInput.Placed : DashInput.Refused;
            }

            ulong victim;
            if (spec.EnemyTargeted)
            {
                // A manual direct press can queue while its recast is still running.
                // The native action still makes the final cooldown decision.
                var chosen = Choose(player, row, pinned, false, only: pinned, smartDashPick: pinned == 0);
                if (chosen == null || !DuelTargetValid(chosen.GameObjectId)) return DashInput.Refused;
                victim = chosen.GameObjectId;
            }
            else if (pinned != 0)
            {
                // 神翼、蛇行、轻身步法、以太步 also accept hostile units when explicitly selected.
                if (!DashUnit(manager, player, id, pinned, out var unit) ||
                    InDuel && !IsDuelOpponent(unit.EntityId)) return DashInput.Refused;
                victim = pinned;
            }
            else
            {
                var count = spec.Kind == Kind.Ally ? DashThreats(player, threats, out _) : 0;
                if (DashAlly(player, id, spec, 0, threats[..count], false) is not { } ally ||
                    !DashUnit(manager, player, id, ally.GameObjectId, out _))
                    return DashInput.Refused;
                victim = ally.GameObjectId;
            }
            if (DashSelection() != selected || !Dash.AllowsTarget(pinned, victim)) return DashInput.Refused;
            if (target != victim) ++redirected;
            target = victim;
            dashIntents[id] = new(id, player.EntityId, client.TerritoryType, pinned, victim, now + DashQueueMs);
            return DashInput.Native;
        }
        catch (Exception error) { Report(error); return DashInput.Refused; }
        finally { routing = false; }
    }

    // Revalidate queued requests. A changed or incompatible target cancels the
    // action instead of transferring it to an unrelated unit at execution.
    internal bool AllowDashExecution(ActionManager* manager, uint id, ulong target)
    {
        if (disposed || submitting || routing || manager == null || !framework.IsInFrameworkUpdateThread ||
            !PvpDisplacementCatalog.Get(id).IsMovement || !client.IsPvP || !Preferences.Current.PvpSmartDash)
            return true;
        try
        {
            if (!dashIntents.TryGetValue(id, out var intent) || Environment.TickCount64 > intent.Until) return true;
            if (objects.LocalPlayer is not { Address: not 0, IsDead: false, CurrentHp: > 0 } player ||
                player.EntityId != intent.Owner || client.TerritoryType != intent.Zone || !InPvp() || completed ||
                DuelBlocksPractice && !DuelTargetValid(0)) return false;
            var selected = DashSelection();
            var spec = PvpDisplacementCatalog.Get(id);
            if (!intent.Accepts(selected, target)) return false;
            if (intent.Target != 0)
            {
                if (!DashUnit(manager, player, id, target, out var unit)) return false;
                if (!spec.EnemyTargeted) return true;
                return DuelTargetValid(target) && (intent.Pinned != 0 ||
                    GuardianLinkFor(player, id, true).Allows(player.Position, unit.Position,
                        player.HitboxRadius + unit.HitboxRadius));
            }
            if (spec.Kind == Kind.Return) return selected == 0;
            Span<Vector3> threats = stackalloc Vector3[MaxDashContacts];
            var count = intent.Pinned == 0 ? DashThreats(player, threats, out _) : 0;
            if (count == 0 && intent.Pinned == 0) return true;
            if (!TryDashPoint(player, spec, intent.Pinned, threats[..count], false, out var landing)) return false;
            if (FaceDash(manager, player, spec.Kind, landing)) return true;
            state = "无法确认位移朝向，已取消本次位移。请检查游戏自动面向设置。";
            return false;
        }
        catch (Exception error) { Report(error); return false; }
    }

    internal void ObserveExternalAction(uint id, bool dash, bool sent, string? owner)
    {
        if (disposed || submitting || !framework.IsInFrameworkUpdateThread || !client.IsPvP) return;
        // This also covers direct location calls and delayed native queue executions.
        // They may come from another plugin. Do not issue IPC or another action inside the hook.
#if JOURNAL
        if (journalZone != 0) journalExternal.Add(Environment.TickCount64, id, dash, sent, routing, owner);
#endif
        if (pursuitId != 0) pursuitControl.ReleaseFor(PvpPursuitInput.OtherAction, Environment.TickCount64);
        if (!dash) return;
        departure = default;
        if (!sent || objects.LocalPlayer is not { } player) return;
        var now = Environment.TickCount64;
        dashIntents.Remove(id);
        nextMove = now + 1250;
        ObserveGuardianRequest(id, player, now);
    }
}
