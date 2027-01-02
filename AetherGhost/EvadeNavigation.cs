using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace LocalToolkit;

// Read only after BMR's RunAutomovement. RunPlan precedes it, so reading here
// from inside RunPlan would mix this frame's hazards with the old decision.
internal static class EvadeNavigation
{
    private static readonly ConditionalWeakTable<Assembly, Bridge> Bridges = new();
    internal static void ClearCache() => Bridges.Clear();

    internal static bool Available(Assembly assembly)
    {
        try { return Bridges.GetValue(assembly, static a => new(a)).Active(out _, out _); }
        catch (Exception) { return false; }
    }

    internal static bool ProtectMechanic(Assembly assembly, Vector3 position)
    {
        try { return Bridges.GetValue(assembly, static a => new(a)).Protect(position); }
        catch (Exception) { return false; }
    }

    internal static bool TryCastDanger(Assembly assembly, ulong playerId, Vector3 position, out float seconds) =>
        ReadCastDanger(assembly, playerId, position, out seconds, out _);

    internal static bool ReadCastDanger(Assembly assembly, ulong playerId, Vector3 position,
        out float seconds, out string reason)
    {
        seconds = 0;
        try
        {
            var refusal = Bridges.GetValue(assembly, static a => new(a)).CastDanger(playerId, position, out seconds);
            reason = refusal ?? "脚下危险且避险路线有效";
            return refusal == null;
        }
        catch (NotSupportedException) { reason = "BMR 版本不匹配"; }
        catch (Exception) { reason = "BMR 避险数据读取异常"; }
        return false;
    }

    internal static bool CastLocksMovement(Assembly assembly)
    {
        try { return Bridges.TryGetValue(assembly, out var bridge) && bridge.CastLocksMovement(); }
        catch (Exception) { return false; }
    }

    internal static bool TryRead(Assembly assembly, ulong playerId, Vector3 position, bool allowReturn, out Frame frame, out string reason)
    {
        frame = default;
        try
        {
            reason = Bridges.GetValue(assembly, static a => new(a)).Read(playerId, position, allowReturn, out frame);
            return reason.Length == 0;
        }
        catch (Exception e)
        {
            reason = "BMR 避险接口未就绪或不兼容 " + e.GetType().Name;
            return false;
        }
    }

    // Points to BMR's current read buffer. Never retain beyond the synchronous callback.
    internal readonly record struct Frame(Vector2 Destination, float LeewaySeconds, float TimeToGoal,
        float DangerIn, float Speed, DateTime Timestamp, Geometry Area, bool Returning)
    {
        internal bool Safe(Vector2 landing, float margin = .75f)
        {
            try { return Area != null && Area.Safe(landing, margin); }
            catch (Exception) { return false; }
        }

        internal bool SafePath(Vector2 from, Vector2 to)
        {
            try { return Area != null && Area.SafePath(from, to, Returning); }
            catch (Exception) { return false; }
        }
    }

    internal abstract class Geometry
    {
        internal abstract bool Safe(Vector2 point, float margin);
        internal abstract bool SafePath(Vector2 from, Vector2 to, bool returning);
    }

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.Instance | BindingFlags.Static;

    private static FieldInfo Field(Type type, string name) =>
        type.GetField(name, All) ?? throw new MissingFieldException(type.FullName, name);

    private static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

    private sealed class Bridge
    {
        private readonly RebornAiSettings config;
        private readonly FieldInfo instance, master, controller, world, hints, behaviour,
            forbid, following, zones, directions, noDash, special, wantJump, spin, source, movement,
            forcedPoint, goals, party, client, flying, speed, identity, pos, knock, mount, cast,
            inCombat, dead, target, targetLeeway, decision, destination, leeway, timeToGoal, ready, map, mapCenter,
            bounds, obstacles, mapWidth, mapHeight, cells, mapResolution, x, z, modeItem, presetMovement,
            interact, teleporters, amex, manual, manualEntries, automatic, autoAction, raw;
        private readonly MethodInfo player;
        private readonly FieldInfo? moveInterrupts;
        private DateTime lastFrame;
        private long lastFrameAt;
        private bool clockAdvancing;
        private readonly PropertyInfo currentTime, movementDestination;
        private readonly object full, normal, automovement, disabled, explicitGoal;
        private readonly CheckShapes checks;

        internal Bridge(Assembly assembly)
        {
            if (!BossProvider.IsReborn39Or40(assembly))
                throw new NotSupportedException();
            Type B(string s) => assembly.GetType("BossMod." + s, true)!;
            var ai = B("AI.AIManager");
            instance = Field(ai, "Instance");
            config = new RebornAiSettings(assembly);
            master = Field(ai, "MasterSlot");
            controller = Field(ai, "Controller");
            behaviour = Field(ai, "Beh");
            amex = Field(ai, "_amex");
            moveInterrupts = amex.FieldType.GetField("MoveMightInterruptCast", All);
            manual = Field(amex.FieldType, "_manualQueue");
            manualEntries = Field(manual.FieldType, "_queue");
            automatic = Field(amex.FieldType, "AutoQueue");
            autoAction = Field(automatic.FieldType, "Action");
            raw = Field(autoAction.FieldType, "Raw");
            world = Field(ai, "WorldState");
            hints = Field(ai, "_hints");
            var settings = config.ConfigType;
            forbid = Field(settings, "ForbidMovement");
            following = Field(settings, "FollowTarget");
            full = Enum.Parse(config.ModeType, "Full");

            var ht = hints.FieldType;
            zones = Field(ht, "ForbiddenZones");
            directions = Field(ht, "ForbiddenDirections");
            noDash = Field(ht, "ForbidDashes");
            special = Field(ht, "ImminentSpecialMode");
            modeItem = Field(special.FieldType, "Item1");
            normal = Enum.Parse(modeItem.FieldType, "Normal");
            interact = Field(ht, "InteractWithTarget");
            teleporters = Field(ht, "Teleporters");
            wantJump = Field(ht, "WantJump");
            spin = Field(ht, "SpinDirection");
            source = Field(ht, "_forcedMovementSource");
            automovement = Enum.Parse(source.FieldType, "Automovement");
            movement = Field(ht, "_forcedMovement");
            forcedPoint = Field(ht, "_forcedDestination");
            goals = Field(ht, "GoalZonesEnabled");
            mapCenter = Field(ht, "PathfindMapCenter");
            bounds = Field(ht, "PathfindMapBounds");
            obstacles = Field(ht, "TemporaryObstacles");

            party = Field(world.FieldType, "Party");
            player = party.FieldType.GetMethod("Player", Type.EmptyTypes)!;
            currentTime = world.FieldType.GetProperty("CurrentTime")!;
            client = Field(world.FieldType, "Client");
            flying = Field(client.FieldType, "Flying");
            speed = Field(client.FieldType, "MoveSpeed");
            var actor = player.ReturnType;
            identity = Field(actor, "InstanceID");
            pos = Field(actor, "PosRot");
            knock = Field(actor, "PendingKnockbacks");
            mount = Field(actor, "MountId");
            cast = Field(actor, "CastInfo");
            dead = Field(actor, "IsDead");
            inCombat = Field(actor, "InCombat");

            target = Field(controller.FieldType, "NaviTargetPos");
            targetLeeway = Field(controller.FieldType, "NaviLeewaySeconds");
            presetMovement = Field(behaviour.FieldType, config.UsesModules ? "_moduleMovement" : "_presetMovement");
            if (config.UsesModules && presetMovement.FieldType != B("AI.ModuleMovement"))
                throw new NotSupportedException("BMR ModuleMovement");
            movementDestination = presetMovement.FieldType.GetProperty("Destination")!;
            var goalType = Nullable.GetUnderlyingType(movementDestination.PropertyType)!;
            disabled = Enum.Parse(goalType, "None");
            explicitGoal = Enum.Parse(goalType, "Explicit");
            decision = Field(behaviour.FieldType, "_naviDecision");
            destination = Field(decision.FieldType, "Destination");
            leeway = Field(decision.FieldType, "LeewaySeconds");
            timeToGoal = Field(decision.FieldType, "TimeToGoal");
            // _buildCtx can be in use on a worker thread. Only _readyCtx is safe.
            ready = Field(behaviour.FieldType, "_readyCtx");
            map = Field(ready.FieldType, "Map");
            mapWidth = Field(map.FieldType, "Width");
            mapHeight = Field(map.FieldType, "Height");
            cells = Field(map.FieldType, "PixelMaxG");
            mapResolution = Field(map.FieldType, "Resolution");
            x = Field(mapCenter.FieldType, "X");
            z = Field(mapCenter.FieldType, "Z");
            checks = (CheckShapes)Activator.CreateInstance(typeof(Checks<,,,,>).MakeGenericType(
                B("ShapeDistance"), B("WPos"), B("WDir"), bounds.FieldType, map.FieldType))!;
        }

        internal bool Active(out object ai, out object beh) => InactiveReason(out ai, out beh) == null;

        private string? InactiveReason(out object ai, out object beh)
        {
            ai = instance.GetValue(null)!;
            beh = ai != null ? behaviour.GetValue(ai)! : null!;
            if (ai == null || beh == null) return "BMR 自动移动未启动";
            if (config.Current(ai) is not { } cfg) return "BMR 设置未就绪";
            if (forbid.GetValue(cfg) is not false) return "BMR 移动已暂停";
            if (master.GetValue(ai) is not 0 || following.GetValue(cfg) is not false) return "BMR 未跟随自己";
            if (!full.Equals(config.Mode(cfg))) return "BMR 未启用完整移动";
            var requested = movementDestination.GetValue(presetMovement.GetValue(beh));
            return disabled.Equals(requested) || explicitGoal.Equals(requested) ? "BMR 移动策略限制移动" : null;
        }

        private Vector2 Point(object value) => new((float)x.GetValue(value)!, (float)z.GetValue(value)!);

        // Yield instant support to avoidance even while a dash is unavailable
        // (cooldown, route already selected, no eligible dash on this job).
        internal bool Protect(Vector3 position)
        {
            if (!Active(out var ai, out _)) return false;
            var h = hints.GetValue(ai)!;
            if (forcedPoint.GetValue(h) != null || wantJump.GetValue(h) is true ||
                directions.GetValue(h) is IList { Count: > 0 } ||
                !normal.Equals(modeItem.GetValue(special.GetValue(h)))) return true;
            var ws = world.GetValue(ai)!;
            var me = player.Invoke(party.GetValue(ws), null);
            if (me != null && knock.GetValue(me) is IList { Count: > 0 }) return true;
            return zones.GetValue(h) is IList { Count: > 0 } danger &&
                currentTime.GetValue(ws) is DateTime now &&
                checks.Danger(danger, new(position.X, position.Z), now, out _);
        }

        internal bool CastLocksMovement() => instance.GetValue(null) is { } ai &&
            amex.GetValue(ai) is { } actions && moveInterrupts?.GetValue(actions) is true;

        // While a cast locks movement the controller can already have a valid
        // route even though no movement vector has been sent. Do not use the
        // dash eligibility checks (including the no-cast rule) for walking.
        internal string? CastDanger(ulong playerId, Vector3 position, out float seconds)
        {
            seconds = 0;
            if (InactiveReason(out var ai, out var beh) is { } inactive) return inactive;
            var ws = world.GetValue(ai)!;
            if (ws == null || currentTime.GetValue(ws) is not DateTime now || now == default)
                return "BMR 战斗时间未就绪";
            var tick = Environment.TickCount64;
            if (now != lastFrame)
            {
                // Reborn updates on Draw. At low FPS a new draw can arrive
                // more than 200 ms after the last one. Accept a matching pair
                // of advancing clocks but never extend a frozen sample's age.
                var interval = tick - lastFrameAt;
                var delta = (now - lastFrame).TotalMilliseconds;
                clockAdvancing = lastFrame != default && delta is > 0 and <= 1000 &&
                    interval is >= 0 and <= 1000 && Math.Abs(delta - interval) <= 200;
                lastFrame = now;
                lastFrameAt = tick;
            }
            if (!clockAdvancing || tick - lastFrameAt > 200) return "等待 BMR 更新战斗帧";

            var h = hints.GetValue(ai)!;
            var src = new Vector2(position.X, position.Z);
            if (!Finite(src) || !float.IsFinite(position.Y)) return "角色位置无效";
            if (h == null || zones.GetValue(h) is not IList { Count: > 0 } hazards) return "BMR 未报告危险区";
            if (!checks.Danger(hazards, src, now, out var due)) return "本人不在 BMR 危险区";
            if (!normal.Equals(modeItem.GetValue(special.GetValue(h))) ||
                wantJump.GetValue(h) is not false || spin.GetValue(h) != null) return "BMR 正在处理特殊机制";
            if (forcedPoint.GetValue(h) != null || interact.GetValue(h) != null ||
                teleporters.GetValue(h) is not IList { Count: 0 }) return "BMR 有指定移动或交互";

            var actor = player.Invoke(party.GetValue(ws), null);
            if (actor == null || playerId == 0 || identity.GetValue(actor) is not ulong id || id != playerId)
                return "BMR 玩家身份未同步";
            if (dead.GetValue(actor) is not false ||
                inCombat.GetValue(actor) is not true || knock.GetValue(actor) is not IList { Count: 0 } ||
                mount.GetValue(actor) is not 0u) return "BMR 角色状态不适合走位";
            if (pos.GetValue(actor) is not Vector4 p || !(MathF.Abs(position.Y - p.Y) <= .75f) ||
                !(Vector2.DistanceSquared(src, new(p.X, p.Z)) <= 1.44f)) return "BMR 角色位置未同步";
            var state = client.GetValue(ws);
            if (state == null || flying.GetValue(state) is not false ||
                speed.GetValue(state) is not float speedNow || !(speedNow is > 0 and <= 30))
                return "BMR 步行速度无效";
            if (controller.GetValue(ai) is not { } ctrl || target.GetValue(ctrl) is not { } end)
                return "BMR 尚无步行目标";
            var nav = decision.GetValue(beh);
            var dest = Point(end);
            var old = new Vector2(p.X, p.Z);
            if (!Finite(dest) || Vector2.DistanceSquared(src, dest) <= .001f ||
                Vector2.DistanceSquared(old, dest) <= .001f) return "BMR 无有效步行距离";
            if (destination.GetValue(nav) is not { } planned || Point(planned) != dest)
                return "BMR 步行目标未同步";
            if (timeToGoal.GetValue(nav) is not float walk || !(walk is > 0 and < 60))
                return "BMR 步行时间无效";
            if (leeway.GetValue(nav) is not float slack || !(slack is >= 0 and < 60))
                return "BMR 无有效避险时限";
            if (targetLeeway.GetValue(ctrl) is not float published || published != slack)
                return "BMR 避险时限未同步";
            // The controller publishes the waypoint and budget even when
            // casting suppresses its vector. Only veto a conflicting command.
            if (movement.GetValue(h) is Vector3 move && (!automovement.Equals(source.GetValue(h)) ||
                !(Vector2.DistanceSquared(dest, old + new Vector2(move.X, move.Z)) < .01f)))
                return "BMR 移动指令与路线冲突";
            // The async path may predate the current hazard list. Its leeway
            // already includes walking. Clamp to the latest local deadline
            // with the same 1 s cushion as NavigationDecision.ActivationToG.
            seconds = due > 0 ? Math.Min(Math.Max(0, due - 1f), slack) : slack;
            return null;
        }

        internal string Read(ulong playerId, Vector3 position, bool allowReturn, out Frame frame)
        {
            frame = default;
            if (!Active(out var ai, out var beh)) return "等待 BMR 完整移动并跟随自己";
            var h = hints.GetValue(ai)!;
            if (zones.GetValue(h) is not IList hazards || hazards.Count == 0 && !allowReturn)
                return "BMR 未报告危险区";
            if (noDash.GetValue(h) is not false || directions.GetValue(h) is not IList { Count: 0 } ||
                !normal.Equals(modeItem.GetValue(special.GetValue(h))) || wantJump.GetValue(h) is not false ||
                spin.GetValue(h) != null || goals.GetValue(h) is not true || forcedPoint.GetValue(h) != null ||
                interact.GetValue(h) != null || teleporters.GetValue(h) is not IList { Count: 0 })
                return "BMR 禁止位移或有特殊机制";
            if (!automovement.Equals(source.GetValue(h)) || movement.GetValue(h) is not Vector3 move ||
                target.GetValue(controller.GetValue(ai)) is not { } end)
                return "BMR 没有正在执行的自动移动";
            var ws = world.GetValue(ai)!;
            var actor = player.Invoke(party.GetValue(ws), null);
            if (actor == null || playerId == 0 || identity.GetValue(actor) is not ulong id || id != playerId ||
                pos.GetValue(actor) is not Vector4 p || dead.GetValue(actor) is not false ||
                inCombat.GetValue(actor) is not true || knock.GetValue(actor) is not IList { Count: 0 } ||
                mount.GetValue(actor) is not 0u || cast.GetValue(actor) != null)
                return "BMR 玩家状态、读条或击退保护";
            var src = new Vector2(position.X, position.Z);
            var dest = Point(end);
            var old = new Vector2(p.X, p.Z);
            var nav = decision.GetValue(beh);
            if (!Finite(src) || !Finite(dest) || !(Vector2.DistanceSquared(src, old) <= 1.44f) ||
                !(MathF.Abs(p.Y - position.Y) <= .75f) || !(Vector2.DistanceSquared(dest, old + new Vector2(move.X, move.Z)) < .01f) ||
                destination.GetValue(nav) is not { } planned || Point(planned) != dest)
                return "BMR 位置或移动计划已变化";
            var state = client.GetValue(ws);
            if (flying.GetValue(state) is not false || speed.GetValue(state) is not float s || !(s is > 0 and <= 30) ||
                leeway.GetValue(nav) is not float slack || timeToGoal.GetValue(nav) is not float walk ||
                currentTime.GetValue(ws) is not DateTime now || now == default)
                return "BMR 缺少有效的步行时间";
            // Persistent danger also reports due == 0. It must retain full
            // priority over a return, including when the walk looks easy.
            var returning = !checks.Danger(hazards, src, now, out var due);
            if (returning && !allowReturn) return "本人不在 BMR 危险区";
            if (returning ? !(slack >= 0 && walk >= 0) : !float.IsFinite(slack) || !(walk is > 0 and < 60))
                return "BMR 缺少有效的步行时间";
            // Same live ActionManagerEx as the automovement host. Inspect only,
            // never dequeue/expire the player's or the planner's selected action.
            if (amex.GetValue(ai) is not { } actions || manual.GetValue(actions) is not { } input ||
                manualEntries.GetValue(input) is not ICollection { Count: 0 })
                return "让出 BMR 手动队列或队列未就绪";
            if (raw.GetValue(autoAction.GetValue(automatic.GetValue(actions))) is not 0u)
                return "让出 BMR 已选动作";
            var grid = map.GetValue(ready.GetValue(beh))!;
            if (mapWidth.GetValue(grid) is not int w || w <= 0 || mapHeight.GetValue(grid) is not int ht || ht <= 0 ||
                mapResolution.GetValue(grid) is not float res || !(res is >= .05f and <= 3f) ||
                cells.GetValue(grid) is not float[] pixels || pixels.LongLength < (long)w * ht)
                return "BMR 安全地图尚未就绪";
            var geometry = checks.Bind(src, hazards, obstacles.GetValue(h)!, Point(mapCenter.GetValue(h)!),
                bounds.GetValue(h)!, grid, w, ht, pixels, res);
            frame = new(dest, slack, walk, due, s, now, geometry, returning);
            return string.Empty;
        }
    }

    private abstract class CheckShapes
    {
        internal abstract bool Danger(IList hazards, Vector2 p, DateTime now, out float due);
        internal abstract Geometry Bind(Vector2 src, IList hazards, object obstacles, Vector2 center, object bounds,
            object grid, int width, int height, float[] pixels, float resolution);
    }
    private sealed class Checks<TShape, TPoint, TDir, TBounds, TMap> : CheckShapes
        where TShape : class where TPoint : unmanaged where TDir : unmanaged
        where TBounds : class where TMap : class
    {
        private delegate bool Within(TShape shape, in TPoint p, float radius);
        private delegate bool Inside(TBounds bounds, in TDir delta);
        private readonly Within within;
        private readonly Inside inside;
        private readonly Func<TMap, TPoint, (int, int)> cell;

        public Checks()
        {
            // Both verified WPos/WDir structs are two floats (X,Z) in that order.
            if (Unsafe.SizeOf<TPoint>() != 8 || Unsafe.SizeOf<TDir>() != 8) throw new NotSupportedException();
            within = typeof(TShape).GetMethod("WithinDistance", [typeof(TPoint).MakeByRefType(), typeof(float)])!
                .CreateDelegate<Within>();
            inside = typeof(TBounds).GetMethod("Contains", [typeof(TDir).MakeByRefType()])!.CreateDelegate<Inside>();
            cell = typeof(TMap).GetMethod("WorldToGrid", [typeof(TPoint)])!.CreateDelegate<Func<TMap, TPoint, (int, int)>>();
        }

        internal override bool Danger(IList hazards, Vector2 p, DateTime now, out float due)
        {
            var at = Unsafe.BitCast<Vector2, TPoint>(p);
            var found = false;
            due = float.MaxValue;
            foreach (var (shape, activation, _) in (List<(TShape, DateTime, ulong)>)hazards)
            {
                if (!within(shape, in at, 0)) continue;
                found = true;
                if (activation > now && activation != DateTime.MaxValue)
                    due = Math.Min(due, (float)(activation - now).TotalSeconds);
            }
            if (due == float.MaxValue) due = 0;
            return found;
        }

        internal override Geometry Bind(Vector2 src, IList hazards, object obstacles, Vector2 center,
            object bounds, object grid, int width, int height, float[] pixels, float resolution) =>
            new Snapshot(this, src, (List<(TShape, DateTime, ulong)>)hazards, (List<TShape>)obstacles, center,
                (TBounds)bounds, (TMap)grid, width, height, pixels, resolution);

        private sealed class Snapshot(Checks<TShape, TPoint, TDir, TBounds, TMap> check, Vector2 source,
            List<(TShape Shape, DateTime Activation, ulong Id)> zones, List<TShape> obstacles, Vector2 center,
            TBounds bounds, TMap map, int width, int height, float[] pixels, float resolution) : Geometry
        {
            private bool InArena(Vector2 point, bool landing)
            {
                var dir = Unsafe.BitCast<Vector2, TDir>(point - center);
                if (!check.inside(bounds, in dir)) return false;
                var (x, y) = check.cell(map, Unsafe.BitCast<Vector2, TPoint>(point));
                if ((uint)x >= (uint)width || (uint)y >= (uint)height) return false;
                var pixel = pixels[y * width + x];
                // MaxValue = safe. Negative = impassable. Finite positive = timed danger.
                return landing ? pixel == float.MaxValue : pixel >= 0;
            }

            internal override bool Safe(Vector2 point, float margin)
            {
                if (!Finite(point) || !(margin is >= .1f and <= 5f) || !InArena(point, true)) return false;
                var p = Unsafe.BitCast<Vector2, TPoint>(point);
                foreach (var row in zones)
                    if (check.within(row.Shape, in p, margin)) return false;
                foreach (var shape in obstacles)
                    if (check.within(shape, in p, margin)) return false;
                for (var i = 0; i < 8; ++i)
                {
                    var (sin, cos) = MathF.SinCos(i * (MathF.PI / 4));
                    if (!InArena(point + new Vector2(cos, sin) * margin, true)) return false;
                }
                return true;
            }

            internal override bool SafePath(Vector2 from, Vector2 to, bool returning)
            {
                if (!Finite(from) || Vector2.DistanceSquared(source, from) > .04f ||
                    !Safe(to, .75f) || !InArena(from, false)) return false;
                var distance = Vector2.Distance(from, to);
                if (!(distance is > 0 and <= 40)) return false;
                var count = (int)MathF.Ceiling(distance / Math.Min(.28f, resolution * .5f));
                if (returning)
                {
                    // Unlike an escape, allow no orange or timed cells, even
                    // at the origin. Safe also checks walls and arena bounds.
                    for (var i = 0; i < count; ++i)
                        if (!Safe(Vector2.Lerp(from, to, (float)i / count), .5f)) return false;
                    return true;
                }
                for (var i = 1; i < count; ++i)
                {
                    var v = Vector2.Lerp(from, to, (float)i / count);
                    if (!InArena(v, false)) return false;
                    var p = Unsafe.BitCast<Vector2, TPoint>(v);
                    foreach (var obstacle in obstacles)
                        if (check.within(obstacle, in p, .18f)) return false;
                }
                // Leave existing hazards, never enter another one or re-enter a
                // ring already escaped. Compare shapes, not caster IDs (often 0).
                var origin = Unsafe.BitCast<Vector2, TPoint>(from);
                foreach (var row in zones)
                {
                    var leaving = check.within(row.Shape, in origin, 0f);
                    for (var i = 1; i < count; ++i)
                    {
                        var v = Vector2.Lerp(from, to, (float)i / count);
                        var p = Unsafe.BitCast<Vector2, TPoint>(v);
                        if (!check.within(row.Shape, in p, .18f)) leaving = false;
                        else if (!leaving) return false;
                    }
                }
                return true;
            }
        }
    }
}
