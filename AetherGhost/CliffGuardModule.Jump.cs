using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
using InputManager = FFXIVClientStructs.FFXIV.Client.Game.Control.InputManager;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;

namespace LocalToolkit;

internal sealed unsafe partial class CliffGuardModule
{
    private CliffJumpRoute? requestedJump, activeJump;
    private bool requestedManual, airborne;
    private long requestedAt, launchedAt, nextJumpTry, nextJumpTrace, nextLandingCheck;
    private long groundedAt;
    private Vector3 groundedPosition;
    private bool NativeJump => condition[ConditionFlag.Jumping] || condition[ConditionFlag.Jumping61];

    private void ResetJump()
    {
        requestedJump = activeJump = null;
        requestedAt = launchedAt = groundedAt = nextJumpTry = nextLandingCheck = 0;
        airborne = false;
    }

    private bool AboveKnownDeck(Vector3 p, long now) =>
        Preferences.Current.CliffGuardJump && groundedAt > 0 && now - groundedAt <= 1450 &&
        p.Y - groundedPosition.Y is >= -.15f and <= 2.1f &&
        (NativeJump || p.Y - groundedPosition.Y > .08f && activeJump.HasValue);

    // This branch only validates movement that was already requested. No keys,
    // camera changes, target changes or synthetic directional inputs.
    private bool JumpBlocks(Vector3 p, Vector2 step, bool manual, bool wouldLeave, out Vector2 correction)
    {
        correction = default;
        var now = Environment.TickCount64;
        var from = new Vector2(p.X, p.Z);
        var grid = lowerDeck && ShinryuFloor.HasGrid(territory);
        var above = AboveKnownDeck(p, now);
        if (activeJump is { } active && above)
        {
            if (CliffJumpPolicy.InCorridor(active, from, step)) return false;
            // Inside a known hole normal edge detection allows escape in any
            // direction. Block lateral steering farther into an adjacent void.
            if (OverGap(active, p))
            {
                if (TowardsTakeoff(active, from, step)) return false;
                return !CliffJumpPolicy.Correct(active, from, step, out correction);
            }
        }
        if (above)
        {
            // A manual jump can start before our input callback first sees
            // the edge. Use the last grounded sample, never the high point.
            if (activeJump == null && now - groundedAt < 380 && now >= nextLandingCheck &&
                (wouldLeave || grid) && step.LengthSquared() is >= .81f and <= 2.1f)
            {
                nextLandingCheck = now + 90;
                if (PlanJump(groundedPosition, step, grid, wouldLeave, out var route) &&
                    CliffJumpPolicy.InCorridor(route, from, step))
                {
                    activeJump = route;
                    launchedAt = groundedAt;
                    airborne = true;
                    return false;
                }
            }
            if (!wouldLeave && sample != null && step.LengthSquared() > .0001f)
            {
                var ahead = from + Vector2.Normalize(step) * .55f;
                return sample(new(ahead.X, groundedPosition.Y, ahead.Y)) == GroundSample.Empty;
            }
            return wouldLeave;
        }
        if (NativeJump || !(step.LengthSquared() is >= .81f and <= 2.1f)) return wouldLeave;
        var corner = grid && CliffJumpPolicy.Corner(arena, from, Vector2.Normalize(step), out _);
        if (!wouldLeave && !corner) return false;
        if (activeJump != null || requestedJump != null) return true;
        var mustStop = wouldLeave || corner && Math.Min(MathF.Abs(MathF.Abs(p.X) - 10), MathF.Abs(MathF.Abs(p.Z) - 10)) < .34f;
        if (now < nextJumpTry || !(grid || probeRequested && sample != null)) return mustStop;
        nextJumpTry = now + 125;
        if (!PlanJump(p, step, grid, wouldLeave, out var candidate)) return mustStop;
        requestedJump = candidate;
        requestedManual = manual;
        requestedAt = now;
        return true;
    }

    private bool OverGap(CliffJumpRoute route, Vector3 p) => route.Grid
        ? ShinryuFloor.InHole(holes, new(p.X - arena.X, p.Z - arena.Z))
        : ReadGround(new(p.X, route.Y, p.Z)) == GroundSample.Empty;

    private static bool TowardsTakeoff(CliffJumpRoute route, Vector2 at, Vector2 step)
    {
        var back = route.Start - at;
        return back.LengthSquared() > .01f && step.LengthSquared() > .01f &&
            Vector2.Dot(Vector2.Normalize(back), Vector2.Normalize(step)) > .985f;
    }

    private bool PlanJump(Vector3 p, Vector2 step, bool grid, bool drop, out CliffJumpRoute route)
    {
        route = default;
        if (!grid && (!probeRequested || sample == null)) return false;
        if (!CliffJumpPolicy.Create(arena, grid, observedTiles, p, step, drop,
            sampler ??= ReadGround, out route)) return false;
        var bg = Collision();
        if (bg == null) return false;
        var filter = new RaycastMaterialFilter { Mask = 0x2000, Value = 0x2000 };
        var vector = new Vector3(route.Heading.X, 0, route.Heading.Y);
        RaycastHit hit = default;
        ReadOnlySpan<float> heights = [.35f, 1.35f, 2.1f];
        foreach (var h in heights)
        {
            var ray = p + h * Vector3.UnitY;
            if (bg->RaycastMaterialFilter(&hit, &ray, &vector, CliffJumpPolicy.Far, 1, (int*)&filter)) return false;
        }
        return true;
    }

    // Never call ActionManager from the movement detour. Recheck the candidate
    // on the framework thread; a successful request is not proof of takeoff.
    private void UpdateJump(IPlayerCharacter player, long now)
    {
        if (!Preferences.Current.CliffGuardJump)
        {
            ResetJump();
            return;
        }
        var pos = player.Position;
        var up = AboveKnownDeck(pos, now);
        if (!up && !NativeJump)
        {
            groundedAt = now;
            groundedPosition = pos;
        }
        if (activeJump is { } active)
        {
            if (now - launchedAt > 1450 || !up && (airborne || now - launchedAt > 280) ||
                active.Grid && (observedTiles != 9 || (holes & 1 << active.Tile) != 0) ||
                !active.Grid && now >= nextLandingCheck &&
                    !CliffJumpPolicy.Supported(arena, active, sampler ??= ReadGround))
            {
                activeJump = null;
                airborne = false;
            }
            else if (up && !airborne)
            {
                airborne = true;
                log.Information("[悬崖保护] 已观测到起跳，沿已核实落地方向放行。");
            }
            if (now >= nextLandingCheck) nextLandingCheck = now + 100;
        }
        if (requestedJump is not { } route) return;
        requestedJump = null;
        if (activeJump != null || now - requestedAt > 100 || up || NativeJump || player.IsCasting ||
            condition[ConditionFlag.Casting] || condition[ConditionFlag.Casting87] ||
            condition[ConditionFlag.RidingPillion] || Preferences.WaitingForCountdown ||
            Vector2.DistanceSquared(new(pos.X, pos.Z), route.Start) > .04f || MathF.Abs(route.Y - pos.Y) > .1f)
            return;
        var manual = CombatApproach.ManualMovement(includeInterrupts: false) || InputManager.IsAutoRunning();
        var input = UIInputData.Instance();
        if (manual != requestedManual || manual && !Preferences.Current.CliffGuardManual || input == null ||
            input->IsInputIdDownIgnoreGamepadModifier(InputId.JUMP) ||
            input->IsInputIdDownIgnoreGamepadModifier(InputId.ESC) ||
            input->IsInputIdDownIgnoreGamepadModifier(InputId.PAD_CANCEL)) return;
        var manager = ActionManager.Instance();
        if (manager == null || ActionManager.MemberFunctionPointers.UseAction == null ||
            manager->ActionQueued || manager->QueuedActionId != 0 || manager->AreaTargetingActionId != 0 ||
            manager->AnimationLock > 0 || !PlanJump(pos, route.Heading, route.Grid, true, out var live) ||
            live.Tile != route.Tile) return;
        nextJumpTry = now + 1450;
        // CN GeneralAction 2 is the ordinary jump. Same call as BMR HintExecutor.
        var accepted = OwnedGameAction.Submit(manager, ActionType.GeneralAction, 2, 0xE0000000);
        if (accepted)
        {
            activeJump = live;
            launchedAt = now;
            airborne = false;
        }
        if (now >= nextJumpTrace)
        {
            nextJumpTrace = now + 2500;
            log.Information("[悬崖保护] {Source}移动跳跃请求 {Accepted}，区域 {Zone}，落点格 {Tile}，地板缺口 {Mask}。",
                manual ? "手动" : "自动", accepted, territory, live.Tile, holes);
        }
    }
}
