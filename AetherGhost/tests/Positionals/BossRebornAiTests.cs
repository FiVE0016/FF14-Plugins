using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

// Packaged BMR data objects only. No plugin construction, native calls or Harmony patches.
internal static class BossRebornAiTests
{
    private const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private delegate bool CastDanger(Assembly assembly, ulong playerId, Vector3 position, out float seconds);
    private delegate bool CastReport(Assembly assembly, ulong playerId, Vector3 position, out float seconds, out string reason);

    internal static void Run(Assembly boss, Assembly toolkit, Action<bool, string> check)
    {
        Type B(string name) => boss.GetType("BossMod." + name, true)!;
        Type K(string name) => toolkit.GetType("LocalToolkit." + name, true)!;
        object Blank(string name) => RuntimeHelpers.GetUninitializedObject(B(name));
        static FieldInfo Field(object o, string name) => o.GetType().GetField(name, Instance)
            ?? throw new MissingFieldException(o.GetType().FullName, name);
        static void Set(object o, string name, object? value) => Field(o, name).SetValue(o, value);
        static object? Read(object o, string name) => Field(o, name).GetValue(o);

        var configRoot = B("Service").GetField("Config", Static)!.GetValue(null)!;
        var nodes = (IDictionary)Read(configRoot, "_nodes")!;
        foreach (var name in new[] { "AI.AIConfig", "BossModuleConfig", "Autorotation.PlannerConfig",
            "ActionTweaksConfig", "PartyRolesConfig" })
            if (!nodes.Contains(B(name))) nodes.Add(B(name), Blank(name));
        var config = nodes[B("AI.AIConfig")]!;
        // Check the installed method and field layout without initializing native input hooks.
        var guardBinding = Activator.CreateInstance(K("FieldMovementGuard+Binding"), Instance, null, [boss], null)!;
        check(Read(guardBinding, "Execute") is MethodInfo { Name: "Execute" } &&
            Read(guardBinding, "Direction") is FieldInfo { Name: "DesiredDirection" }, "BMR ordinary steering binding");
        var watch = Activator.CreateInstance(K("FieldMovementGuard+IdleWatch"), true)!;
        var observe = watch.GetType().GetMethod("Block", Instance)!
            .CreateDelegate<Func<long, Vector3, bool, bool>>(watch);
        var point = new Vector3(10, 3, 12);
        check(!observe(100, point, false) && !observe(600, point, false) &&
            !observe(1100, point, false) && !observe(1599, point, false) &&
            observe(1600, point, false), "BMR stationary steering yields after 1.5 seconds");
        check(observe(1650, point + new Vector3(.05f, 0, 0), false) &&
            !observe(1666, point + Vector3.UnitX, false), "BMR guard releases after real displacement");
        check(observe(1700, point, true) && !observe(1720, point, false),
            "exclusive task steering expires as soon as the owner releases it");
        for (int i = 0; i < 20; i++)
            check(!observe(1750 + i * 250, point + Vector3.UnitZ * i, false), "normal BMR motion is preserved");
        check(!observe(8200, point, false) && !observe(8800, point, false),
            "missing observations do not count as running in place");
        var targetAdapter = K("BossTargetPriorityAdapter");
        check(targetAdapter.GetMethod("Supports", Static)!.Invoke(null, [boss]) is true, "BMR hard target writer");
        var adapter = K("BossRotationTargetAdapter");
        var binding = K("BossRotationTargetAdapter+Bindings").GetMethod("Create", Static)!.Invoke(null, [boss])!;
        var bt = binding.GetType();
        object Value(string name) => bt.GetProperty(name, Instance)!.GetValue(binding)!;
        check(Value("Reborn") is true && Value("ManualIndex") is 8 &&
            bt.GetMethod("QueueAccessVerified", Instance)!.Invoke(binding, null) is true, "BMR live plan and queue");
        var update = (MethodInfo)Value("Update");
        check(update.DeclaringType == B("Autorotation.PlanManager") &&
            adapter.GetMethod("CreateUpdateCall", Static)!.Invoke(null, [update.DeclaringType]) is Delegate,
            "BMR update wrapper signature");
        var matches = K("PluginCompatibility").GetMethod("MatchesMethods", Static)!;
        MethodBase[] required = [B("FrameUpdate").GetMethod("RunPlan", Instance)!, update, (MethodInfo)Value("Push"),
            (MethodInfo)Value("Execute"), (MethodInfo)Value("Find"), (MethodInfo)Value("Resolve"),
            B("AI.AIManager").GetMethod("SwitchToFollow")!, B("ActionQueue").GetMethod("FindBest")!];
        check(matches.Invoke(null, [boss, required]) is true, "BMR verified live frame and native queue");
        check(Value("Invulnerability") != null, "BMR can reserve tank invulnerability");

        var manager = Blank("Autorotation.PlanManager");
        var modules = Blank("BossModuleManager");
        var world = Blank("WorldState");
        var party = Blank("PartyState");
        var actors = Blank("ActorState");
        Set(actors, "Actors", Activator.CreateInstance(Field(actors, "Actors").FieldType));
        var members = Array.CreateInstance(B("Actor"), 64);
        const ulong playerId = 0x10000001, enemyId = 0x40000001;
        var player = Blank("Actor");
        Set(player, "InstanceID", playerId);
        Set(player, "InCombat", true);
        Set(player, "TargetID", enemyId);
        Set(player, "PendingKnockbacks", Activator.CreateInstance(Field(player, "PendingKnockbacks").FieldType));
        members.SetValue(player, 0);
        Set(party, "_actors", members);
        Set(world, "Party", party);
        Set(world, "Actors", actors);
        Set(modules, "WorldState", world);
        Set(manager, "<Bossmods>k__BackingField", modules);
        var hints = Activator.CreateInstance(B("AIHints"))!;
        Set(manager, "<Hints>k__BackingField", hints);
        var resolver = Blank("Autorotation.TargetResolver");
        Set(resolver, "<ws>P", world);
        Set(resolver, "<hints>P", hints);
        Set(resolver, "<playerSlot>P", (Func<int>)(() => 0));
        Set(manager, "_targets", resolver);
        var ai = Blank("AI.AIManager");
        Set(ai, "_hints", hints);
        var modular = boss.GetName().Version?.Revision == 40;
        object? liveSettings = null;
        if (modular)
        {
            liveSettings = Blank("AI.AISettings");
            Set(liveSettings, "<Current>k__BackingField", config);
            Set(ai, "_settings", liveSettings);
            check(boss.GetType("BossMod.Autorotation.Preset") == null &&
                B("IPCProvider").GetField("Prefix", Static)?.GetRawConstantValue() as string == "BossModReborn.",
                "BMR .40 module movement and separate IPC namespace");
        }
        var aiInstance = B("AI.AIManager").GetField("Instance", Static)!;
        var originalAi = aiInstance.GetValue(null);
        var sheathed = K("SheathedAutomationAdapters");
        var obj = RuntimeHelpers.GetUninitializedObject(sheathed);
        Set(obj, "rebornAi", sheathed.GetMethod("RebornFields", Static)!.Invoke(null, [boss]));
        var aiControlsMovement = sheathed.GetMethod("RebornControlsMovement", Instance)!.CreateDelegate<Func<bool>>(obj);
        var enemies = (IList)Read(hints, "PotentialTargets")!;
        object AddEnemy(ulong id, float x)
        {
            var actor = Blank("Actor");
            Set(actor, "InstanceID", id);
            Set(actor, "IsTargetable", true);
            Set(actor, "InCombat", true);
            Set(actor, "PosRot", new Vector4(x, 0, 0, 0));
            Set(actor, "HitboxRadius", 1f);
            enemies.Add(Activator.CreateInstance(B("AIHints+Enemy"), [actor, 0, false]));
            return actor;
        }
        var enemy = AddEnemy(enemyId, 0);
        ((IDictionary)Read(actors, "Actors")!).Add(enemyId, enemy);
        var activeRotation = adapter.GetField("activeAdapter", Static)!;
        var previousRotation = activeRotation.GetValue(null);
        var rotation = RuntimeHelpers.GetUninitializedObject(adapter);
        Set(rotation, "active", (Func<bool>)(() => true));
        Set(rotation, "lockedId", (Func<ulong>)(() => enemyId));
        Set(rotation, "bound", binding);
        var originalSource = Read(hints, "_forcedTargetSource");
        object?[] scope = [manager, null];
        try
        {
            activeRotation.SetValue(null, rotation);
            check(adapter.GetMethod("BeginRotation", Static)!.Invoke(null, scope) is true && scope[1] != null &&
                ReferenceEquals(Read(hints, "_forcedTarget"), enemy), "BMR manual priority inside plan tick");
        }
        finally
        {
            adapter.GetMethod("EndRotation", Static)!.Invoke(null, [scope[1]]);
            activeRotation.SetValue(null, previousRotation);
        }
        check(Read(hints, "_forcedTarget") == null && Equals(Read(hints, "_forcedTargetSource"), originalSource),
            "BMR target and source survive the temporary plan override");
        var budget = K("MovementCast.RebornCastBudget").GetMethod("Evaluate", Static)!
            .CreateDelegate<Func<float, bool, bool, float>>();
        check(budget(0, false, false) == float.MaxValue && budget(0, false, true) == 0 &&
            budget(float.MaxValue, true, false) == 0 && budget(.75f, false, false) == .75f,
            "BMR movement and mechanic cast budgets distinguish instant-only mode");
        var goalType = K("BossPositionalGoal");
        var goal = Activator.CreateInstance(goalType, Instance, null, [binding], null)!;
        var goals = (IList)Read(hints, "GoalZones")!;
        var submitted = (string)goalType.GetField("Submitted", Static)!.GetRawConstantValue()!;
        bool Apply(bool solo = false) => Equals(goalType.GetMethod("Apply", Instance)!.Invoke(goal, [manager,
            playerId, enemyId, Enum.Parse(K("MeleeSide"), "Rear"), .5f, false, solo]), submitted);
        var probe = goalType.GetMethod("CanPrepareDirectional", Instance)!;
        void Probe(bool expected, string label, bool solo = false, bool confirmed = true)
        {
            var selected = Read(player, "TargetID");
            var forced = Read(hints, "_forcedTarget");
            var prior = Read(hints, "RecommendedPositional");
            var before = goals.Cast<object>().ToArray();
            var result = probe.Invoke(goal, [manager, playerId, enemyId, false, solo, confirmed]);
            check(Equals(result, expected) && Equals(selected, Read(player, "TargetID")) &&
                ReferenceEquals(forced, Read(hints, "_forcedTarget")) && Equals(prior, Read(hints, "RecommendedPositional")) &&
                ReferenceEquals(goals, Read(hints, "GoalZones")) && before.SequenceEqual(goals.Cast<object>()),
                "BMR read-only True North probe: " + label);
        }
        bool Area(int kind) => Equals(goalType.GetMethod("ApplyArea", Instance)!.Invoke(goal, [manager, playerId,
            enemyId, false, 2, 3f, kind, 5f, kind == 3 ? 45f : 1f, (Func<ulong, bool>)(_ => true)]), submitted);
        bool Keep(float radius = 2.6f) => Equals(goalType.GetMethod("ApplyRange", Instance)!.Invoke(goal,
            [manager, playerId, enemyId, false, radius]), submitted);
        bool Melee(ulong ally = 0, float radius = 2.64f) =>
            Equals(goalType.GetMethod("ApplyMeleeRange", Instance)!.Invoke(goal,
                [manager, playerId, enemyId, false, radius, ally]), submitted);
        float Score(float x, float z) => (float)((Delegate)goals[0]!).DynamicInvoke(Activator.CreateInstance(B("WPos"), [x, z]))!;
        try
        {
            aiInstance.SetValue(null, ai);
            check(!aiControlsMovement(), "BMR idle allows combat approach");
            Probe(false, "inactive AI");
            check(!Apply() && !Keep(), "BMR inactive AI does not accept goals");
            Set(ai, "Beh", Blank("AI.AIBehaviour"));
            check(aiControlsMovement(), "BMR following prevents competing combat approach");
            Set(config, "ForbidMovement", true);
            Probe(false, "paused movement");
            check(!Apply(), "BMR respects movement pause");
            Set(config, "ForbidMovement", false);
            Set(hints, "_forcedMovement", Vector3.UnitX);
            Probe(false, "forced movement");
            check(!Apply() && !Keep() && !Melee(), "BMR respects forced movement");
            Set(hints, "_forcedMovement", null);
            Set(config, "FollowTarget", false);
            var forbidden = (IList)Read(hints, "ForbiddenZones")!;
            void Circle(float x, float radius)
            {
                var center = Activator.CreateInstance(B("WPos"), [x, 0f])!;
                var circle = Activator.CreateInstance(B("SDCircle"), [center, radius])!;
                forbidden.Add(Activator.CreateInstance(forbidden.GetType().GetGenericArguments()[0],
                    [circle, DateTime.MaxValue, 0UL]));
            }
            Circle(0, 4);
            Probe(false, "standing in danger");
            check(!Keep() && !Apply() && goals.Count == 0 && forbidden.Count == 1,
                "BMR danger underneath suppresses both range and positionals even before detonation");
            var hazard = forbidden[0];
            check(Melee() && !Melee() && goals.Count == 1 && forbidden.Count == 1 && Equals(forbidden[0], hazard),
                "even a fully covered ring does not remove hazards, stack goals or force movement");
            Probe(false, "soft reach is not a True North authorization in danger");
            goals.Clear();
            forbidden.Clear();
            Circle(4.6f, 4);
            check(!Keep() && !Apply() && goals.Count == 0, "BMR standing at unsafe grid edge yields");
            forbidden.Clear();
            Circle(4.6f, 4);
            check(Melee() && Score(-3.63f, 0) == .0625f && Score(-3.65f, 0) == 0 && forbidden.Count == 1 &&
                Read(hints, "_forcedMovement") == null, "safe side of a partial ring is a weak direction-free preference");
            Set(enemy, "PosRot", new Vector4(10, 0, 0, 0));
            check(Score(0, 0) == .0625f && Score(10, 0) == 0, "async navigation retains immutable enemy snapshot");
            goals.Clear();
            check(Melee() && Score(10, 0) == .0625f && Score(0, 0) == 0, "moving boss refreshes the next snapshot");
            goals.Clear();
            Set(enemy, "PosRot", Vector4.Zero);
            forbidden.Clear();
            Set(hints, "GoalZonesEnabled", false);
            check(!Melee(), "disabled BMR goals reject melee even near hazards");
            Set(hints, "GoalZonesEnabled", true);
            Circle(15, 4);
            Probe(true, "distant hazards permit preparation without a submitted goal");
            check(Keep(5.5f) && Score(6.49f, 0) > 0 && Score(6.51f, 0) == 0,
                "BMR distant danger preserves dynamic six-metre reach with target hitbox");
            forbidden.Clear();
            goals.Clear();
            check(Keep() && goals.Count == 1 && Score(3.59f, 0) > 0 && Score(3.61f, 0) == 0 && !Keep(),
                "BMR melee range and a single target hitbox, never double score");
            goals.Clear();
            check(Keep(24.5f) && Score(25.49f, 0) > 0 && Score(25.51f, 0) == 0, "BMR ranged buffer");
            goals.Clear();
            Set(config, "FollowTarget", true);
            Probe(false, "native target following");
            check(!Keep() && !Melee(), "BMR active native follow yields");
            Set(config, "FollowTarget", false);
            Set(ai, "MasterSlot", 2);
            Probe(false, "party member following");
            check(!Keep() && !Melee(), "BMR does not interrupt explicit party following");
            Set(ai, "MasterSlot", 0);
            Set(player, "TargetID", playerId + 1);
            Probe(false, "different selected target");
            check(!Keep() && !Melee() && !Melee(playerId + 2), "BMR does not chase a previous target");
            check(Melee(playerId + 1) && Equals(Read(player, "TargetID"), playerId + 1) &&
                Read(hints, "_forcedTarget") == null, "verified ally remains selected while positioning on actual damage");
            goals.Clear();
            Set(hints, "_forcedTarget", player);
            check(!Melee(playerId + 1), "conflicting forced target beats ally exception");
            Set(hints, "_forcedTarget", null);
            Set(player, "TargetID", enemyId);
            Set(enemy, "IsAlly", true);
            check(!Keep() && !Melee(), "BMR ally is never a range goal");
            Set(enemy, "IsAlly", false);
            Set(enemy, "InCombat", false);
            Probe(false, "unengaged enemy");
            check(!Keep() && !Melee(), "BMR unengaged enemy is never a range goal");
            Set(enemy, "InCombat", true);
            Probe(true, "selected enemy before a directional preference");
            check(Apply() && goals.Count == 1 && Score(0, -3) > Score(3, 0) && !Apply(), "BMR native rear score and goal ownership");
            Probe(false, "existing directional goal preserved");
            var directional = goals[0];
            check(Melee() && !Melee() && goals.Count == 2 && ReferenceEquals(directional, goals[0]) &&
                Score(0, -3) > Score(3, 0), "keep higher priority directional score and add only one soft ring");
            goals.Clear();
            if (modular)
            {
                var temporary = Blank("AI.AIConfig");
                Set(liveSettings!, "<Current>k__BackingField", temporary);
                foreach (var key in new[] { "StayNearTarget", "AlwaysGoToPositional", "MoveToFixedSpot", "ForbidMovement" })
                {
                    Set(temporary, key, true);
                    Probe(false, "hotkey override " + key);
                    check(!Apply() && !Melee() && !Area(2) && goals.Count == 0, "BMR yields to " + key);
                    Set(temporary, key, false);
                }
                Set(liveSettings!, "<Current>k__BackingField", null);
                Probe(false, "unavailable current settings");
                Set(liveSettings!, "<Current>k__BackingField", config);
                Probe(true, "restore current settings after override");
            }
            else
            {
                var preset = Activator.CreateInstance(B("Autorotation.Preset"), ["Movement Only"])!;
                var tracks = (IList)Read(preset, "Modules")!;
                foreach (var track in new[] { "StayCloseToTarget", "GoToPositional" })
                    tracks.Add(Activator.CreateInstance(B("Autorotation.Preset+ModuleSettings"),
                        [B("Autorotation.MiscAI." + track), null, null])!);
                Set(ai, "<Preset>k__BackingField", preset);
                Probe(true, "empty movement preset");
                check(Apply(), "BMR shipped Movement Only placeholders are compatible");
                goals.Clear();
                foreach (var item in tracks)
                foreach (var field in new[] { "SerializedSettings", "TransientSettings" })
                {
                    var choices = (IList)Read(item!, field)!;
                    choices.Add(Blank("Autorotation.Preset+ModuleSetting"));
                    Probe(false, "configured " + field + " track");
                    check(!Apply() && !Melee() && goals.Count == 0, "BMR yields to a configured " + field + " track");
                    choices.Clear();
                }
                Set(ai, "<Preset>k__BackingField", null);
            }
            Set(player, "TargetID", 0UL);
            Probe(true, "permitted virtual target", solo: true);
            check(Equals(goalType.GetMethod("SoloCandidate", Instance)!.Invoke(goal, [manager]), enemyId) && Apply(true) &&
                Equals(Read(player, "TargetID"), 0UL), "BMR virtual solo target avoids changing selection");
            goals.Clear();
            Set(player, "TargetID", playerId + 1);
            check(ReferenceEquals(adapter.GetMethod("AutomaticTarget", Static)!.Invoke(null, [binding, manager, null, true]), enemy) &&
                Equals(Read(player, "TargetID"), playerId + 1), "BMR party support preserves selection");
            Set(player, "TargetID", enemyId);
            Set(config, "MovementMode", Enum.Parse(B("AI.AIMovementMode"), "PositionalOnly"));
            Probe(true, "positional-only before native recommendation");
            check(Apply() && goals.Count == 0 && Read(hints, "RecommendedPositional") is ITuple tuple &&
                ReferenceEquals(tuple[0], enemy) && tuple[1]?.ToString() == "Rear", "BMR PositionalOnly uses the native recommendation");
            Probe(false, "existing native recommendation preserved");
            Set(hints, "RecommendedPositional", null);
            Set(player, "TargetID", 0UL);
            Probe(false, "positional-only needs selection", solo: true);
            Set(player, "TargetID", enemyId);
            AddEnemy(enemyId + 1, 1);
            check(!Area(2) && !Keep() && !Melee(), "BMR positional-only mode excludes range and AoE movement");
            Set(config, "MovementMode", Enum.Parse(B("AI.AIMovementMode"), "Full"));
            Probe(false, "ambiguous targets", confirmed: false);
            Probe(true, "confirmed attack on selected enemy among several");
            Circle(0, 2);
            check(!Area(2) && !Keep() && !Apply() && goals.Count == 0, "BMR avoid hazards before AoE");
            forbidden.Clear();
            check(Equals(goalType.GetMethod("ApplyArea", Instance)!.Invoke(goal, [manager, playerId,
                enemyId, false, 2, 0f, 2, 5f, 0f, (Func<ulong, bool>)(_ => true)]), submitted) &&
                Score(0, -2) >= 3 && Score(12, 0) == 0 && goals.Count == 1,
                "BMR unknown next skill never invents a single-target distance");
            Probe(false, "existing AoE goal preserved");
            goals.Clear();
            foreach (var kind in new[] { 2, 3, 4 })
            {
                check(Area(kind) && !Keep() && goals.Count == 1 && Score(0, -2) >= 3 && Score(15, 15) == 0,
                    "BMR native AoE score " + kind);
                goals.Clear();
            }
            Set(enemies[1]!, "_priority", -4);
            check(!Area(2) && goals.Count == 0, "BMR forbidden enemy guard");
            if (boss.GetName().Version is { Major: 7, Minor: 5, Build: 8, Revision: 39 or 40 })
                CheckCastDanger();
        }
        finally
        {
            aiInstance.SetValue(null, originalAi);
            Set(config, "ForbidMovement", false);
            Set(config, "MovementMode", Enum.Parse(B("AI.AIMovementMode"), "Full"));
        }

        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(K("TargetHarmonyPatch")))!;
        sheathed.GetMethod("Bind", Instance)!.Invoke(obj, ["BossModReborn", boss, list]);
        BossCountdownTests.CheckHooks(boss, list, check);
        var active = sheathed.GetField("current", Static)!;
        var saved = active.GetValue(null);
        try
        {
            Set(obj, "isPaused", (Func<bool>)(() => true));
            active.SetValue(null, obj);
            var queue = Activator.CreateInstance(B("ActionQueue"))!;
            var entries = (IList)Read(queue, "Entries")!;
            var spell = Activator.CreateInstance(B("ActionID"), [0x1000001u]);
            object?[] spellArgs = [spell, null];
            check(bt.GetMethod("TrySpellId", Instance)!.Invoke(binding, spellArgs) is true && Equals(spellArgs[1], 1u),
                "BMR spell decoding uses the upper byte of ActionID.Raw");
            foreach (var manual in new[] { false, true })
                ((MethodInfo)Value("Push")).Invoke(queue, [spell, enemy, 2000f, 60f, 0f, 0f, Vector3.Zero, null, manual, false]);
            sheathed.GetMethod("PauseBossQueue", Static)!.Invoke(null, [queue]);
            check(entries.Count == 1 && Read(entries[0]!, "Manual") is true, "BMR sheathed preserves manual actions");
            // MovementOverride's static initializer requires a live sig scanner, so check its layout only.
            var movement = B("MovementOverride");
            check(B("HintExecutor").GetField("_movementOverride", Instance)?.FieldType == movement &&
                movement.GetField("DesiredDirection")?.FieldType == typeof(Vector3?) &&
                Nullable.GetUnderlyingType(movement.GetField("DesiredSpinDirection")!.FieldType) == B("Angle") &&
                movement.GetField("MisdirectionThreshold")?.FieldType == B("Angle"), "BMR sheathed movement fields");
        }
        finally { active.SetValue(null, saved); }

        // Last use of this synthetic AI. Keep the caller's restoration of the
        // singleton and config around every probe, including a failing one.
        void CheckCastDanger()
        {
            var read = K("EvadeNavigation").GetMethod("TryCastDanger", Static)!.CreateDelegate<CastDanger>();
            var report = K("EvadeNavigation").GetMethod("ReadCastDanger", Static)!.CreateDelegate<CastReport>();
            var now = DateTime.UnixEpoch.AddDays(1);
            var origin = new Vector3(2, 0, -3);
            var step = new Vector3(6, 0, 0);
            object Point(Vector3 p) => Activator.CreateInstance(B("WPos"), [p.X, p.Z])!;
            var end = Point(origin + step);
            var client = Blank("ClientState");
            Set(client, "MoveSpeed", 6f);
            Set(world, "Client", client);
            Set(world, "Frame", Activator.CreateInstance(B("FrameState"), [now, 0UL, 1u, .016f, .016f, 1f]));
            Set(ai, "WorldState", world);
            var controller = Blank("AI.AIController");
            Set(ai, "Controller", controller);
            var behaviour = Read(ai, "Beh")!;
            var cast = Blank("ActorCastInfo");
            Set(cast, "Action", Activator.CreateInstance(B("ActionID"), [0x01000077u]));
            Set(cast, "TotalTime", 3f);
            Set(cast, "ElapsedTime", .25f);
            Set(player, "CastInfo", cast);
            Set(player, "PosRot", new Vector4(origin, 0));
            var zones = (IList)Read(hints, "ForbiddenZones")!;
            void AddZone(Vector3 center, DateTime activation)
            {
                var circle = Activator.CreateInstance(B("SDCircle"), [Point(center), 2f]);
                zones.Add(Activator.CreateInstance(zones.GetType().GetGenericArguments()[0], [circle, activation, 0UL]));
            }
            void Plan(object? waypoint, float leeway)
            {
                var decision = Blank("Pathfinding.NavigationDecision");
                Set(decision, "Destination", waypoint);
                Set(decision, "LeewaySeconds", leeway);
                Set(decision, "TimeToGoal", 1.5f);
                Set(behaviour, "_naviDecision", decision);
                Set(behaviour, "ForceMovementIn", leeway);
                Set(controller, "NaviLeewaySeconds", leeway);
                Set(controller, "NaviTargetPos", waypoint);
            }
            bool Danger(out float seconds) => read(boss, playerId, origin, out seconds);
            void Reject(object owner, string key, object? value, string reason)
            {
                var previous = Read(owner, key);
                try
                {
                    Set(owner, key, value);
                    check(!report(boss, playerId, origin, out var seconds, out var status) && seconds == 0 &&
                        status.Length > 0 && !status.Any(char.IsDigit) && !status.Contains(',') && !status.Contains('，') &&
                        status != "BMR 避险数据读取异常", "BMR cast danger rejects " + reason);
                }
                finally { Set(owner, key, previous); }
            }

            const float slack = .625f;
            Plan(end, slack);
            check(!Danger(out _), "ordinary movement has no cast deadline");
            AddZone(origin - step, now.AddSeconds(.2));
            check(!Danger(out _), "a distant telegraph cannot interrupt a cast");
            Reject(hints, "ForceCancelCastMechanic", true, "a separate mechanic signal without local danger");
            AddZone(origin, now.AddSeconds(3.225));
            check(!Danger(out _), "a single frozen BMR snapshot is not a fresh route");
            Set(world, "Frame", Activator.CreateInstance(B("FrameState"), [now.AddMilliseconds(16), 0UL, 2u, .016f, .016f, 1f]));
            var initial = zones.Cast<object>().ToArray();
            check(Danger(out var seconds) && seconds == slack && Read(hints, "_forcedMovement") == null,
                "a cast may suppress the movement vector; path leeway already includes travel time");
            check(report(boss, playerId, origin, out seconds, out var status) && seconds == slack &&
                status == "脚下危险且避险路线有效", "a real path has an explanation without an issued movement vector");
            check(!report(boss, playerId, origin + step, out seconds, out status) && seconds == 0 &&
                status == "本人不在 BMR 危险区", "a distant hazard is distinct from an inactive bridge");
            Reject(controller, "NaviLeewaySeconds", 0f, "a controller and planner from different frames");
            Reject(client, "MoveSpeed", float.NaN, "invalid walking speed");
            AddZone(origin, now.AddMilliseconds(1266));
            check(report(boss, playerId, origin, out seconds, out status) && seconds == .25f,
                "a newly added local hazard shortens the async route budget using Reborn's one-second cushion");
            zones.RemoveAt(zones.Count - 1);
            AddZone(origin, now.AddMilliseconds(900));
            check(Danger(out seconds) && seconds == 0, "the newest local deadline can require immediate departure");
            zones.RemoveAt(zones.Count - 1);
            Set(hints, "_forcedMovementSource", Enum.Parse(Field(hints, "_forcedMovementSource").FieldType, "Automovement"));
            Set(hints, "_forcedMovement", step);
            Reject(hints, "_forcedMovement", -step, "a movement override in the opposite direction");
            check(!K("EvadeNavigation").GetMethod("CastLocksMovement", Static)!.CreateDelegate<Func<Assembly, bool>>()(boss),
                "unconfirmed movement lock cannot cancel a cast");
            var am = Blank("ActionManagerEx");
            Set(ai, "_amex", am);
            Set(am, "MoveMightInterruptCast", true);
            var locked = K("EvadeNavigation").GetMethod("CastLocksMovement", Static)!.CreateDelegate<Func<Assembly, bool>>();
            check(locked(boss), "BMR confirms movement would interrupt the current cast");
            Set(am, "MoveMightInterruptCast", false);
            check(!locked(boss), "a cast already released by the server can slide");
            check(Danger(out seconds) && seconds == slack && Equals(Read(hints, "_forcedMovement"), step) &&
                ReferenceEquals(Read(player, "CastInfo"), cast) && initial.SequenceEqual(zones.Cast<object>()),
                "active BMR dodge reports the same seconds without changing hints or the cast");
            Set(hints, "_forcedMovement", null);
            check(!read(toolkit, playerId, origin, out _), "an unrecognized assembly cannot lend the active BMR plan");
            check(!read(boss, playerId + 1, origin, out _), "another actor's plan cannot stop this cast");
            check(!read(boss, playerId, origin + step, out _), "a stale danger no longer contains the player");
            Reject(ai, "Beh", null, "inactive AI");
            Reject(ai, "MasterSlot", 2, "following a party member");
            Reject(config, "FollowTarget", true, "following a target");
            Reject(config, "MovementMode", Enum.Parse(B("AI.AIMovementMode"), "PositionalOnly"), "positional-only movement");
            Reject(config, "ForbidMovement", true, "paused movement");
            if (modular)
            {
                var movement = Blank("AI.ModuleMovement");
                foreach (var strategy in new[] { "None", "Explicit" })
                {
                    Set(movement, "<Destination>k__BackingField",
                        Enum.Parse(B("Autorotation.MiscAI.NormalMovement+DestinationStrategy"), strategy));
                    Reject(behaviour, "_moduleMovement", movement, "module destination " + strategy);
                }
                Reject(liveSettings!, "<Current>k__BackingField", null, "missing live settings");
            }
            Reject(player, "IsDead", true, "a dead player");
            Reject(player, "InCombat", false, "out-of-combat movement");
            Reject(player, "MountId", 1u, "a mounted player");
            var still = Enum.Parse(B("AIHints+SpecialMode"), "NoMovement");
            var special = Activator.CreateInstance(Field(hints, "ImminentSpecialMode").FieldType,
                [still, now, now.AddSeconds(1)]);
            Reject(hints, "ImminentSpecialMode", special, "an active standstill mechanic");
            Reject(controller, "NaviTargetPos", null, "navigation with no active waypoint");
            Reject(controller, "NaviTargetPos", Point(origin - step), "a waypoint from an old decision");
            Plan(null, 0);
            check(!Danger(out _), "zero leeway by itself is not an escape path");
            Reject(controller, "NaviTargetPos", end, "a stale controller waypoint without a navigation plan");
            Plan(Point(origin), 0);
            check(!Danger(out _), "staying in place cannot resolve a hazard");
            Plan(end, float.NaN);
            check(!Danger(out _), "an invalid timing sample must never interrupt a cast");
            Plan(end, 0);
            check(Danger(out seconds) && seconds == 0, "immediate departure has a valid zero-second budget");
            // Simulate low-rate Draw updates without sleeping or changing the
            // process clock. A frozen sample must not regain authority by age.
            var cache = K("EvadeNavigation").GetField("Bridges", Static)!.GetValue(null)!;
            object?[] args = [boss, null];
            check(cache.GetType().GetMethod("TryGetValue", Instance)!.Invoke(cache, args) is true,
                "the current BMR instance owns its frame history");
            var bridge = args[1]!;
            Set(bridge, "lastFrameAt", Environment.TickCount64 - 400);
            check(!report(boss, playerId, origin, out seconds, out status) && status == "等待 BMR 更新战斗帧",
                "a frozen path cannot interrupt even at zero leeway");
            Set(world, "Frame", Activator.CreateInstance(B("FrameState"), [now.AddMilliseconds(416), 0UL, 3u, .4f, .4f, 1f]));
            check(report(boss, playerId, origin, out seconds, out status) && seconds == 0,
                "fresh Reborn draw remains usable when both clocks advance at a reduced frame rate");
            Set(bridge, "lastFrameAt", Environment.TickCount64 - 900);
            Set(world, "Frame", Activator.CreateInstance(B("FrameState"), [now.AddMilliseconds(432), 0UL, 4u, .016f, .016f, 1f]));
            check(!report(boss, playerId, origin, out seconds, out status) && status == "等待 BMR 更新战斗帧",
                "a stale world clock and a long sampling gap require another frame");
        }
    }
}
