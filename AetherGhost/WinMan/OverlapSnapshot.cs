using System.Text.Json;

namespace LocalToolkit.WinMan;

// A configured switch is not a record of the action having fired. Only project known booleans,
// never return or log a path, profile, character, credential, or the input document.
internal static class OverlapSnapshot
{
    // WrathCombo.Combos.Preset 1.0.4.29. Each entry includes the parent combo, not
    // just a checkbox left behind by a job whose parent preset is now disabled.
    internal static readonly (int Parent, int Preset)[] Lucid =
    [
        (1004, 1008), (1041, 1042), (1023, 1098), (1010, 1099), // AST
        (70030, 70054), (70031, 70065), (70032, 70069), (70033, 70072), // BLU
        (20005, 20034), (20040, 20067), (13001, 13023), (13201, 13220), // PCT, RDM
        (14001, 14002), (14009, 14012), (14014, 14063), (14026, 14064), // SGE
        (16001, 16002), (16010, 16011), (16023, 16024), (16018, 16019), // SCH
        (17000, 17031), (17049, 17060), // SMN
        (19099, 19006), (19190, 19191), (19300, 19308), (19007, 19204), // WHM
    ];
    internal static readonly (int Parent, int Preset)[] TankInterrupt =
    [
        (100099, 100000), (5120, 5121), (7003, 7084), (7200, 7222),
        (11002, 11058), (11015, 11059), (18002, 18066), (18016, 18067),
    ];
    internal static readonly (int Parent, int Preset)[] OtherInterrupt =
    [
        (100095, 100041), (3009, 3020), (3015, 3043), (4010, 4014), (4040, 4042),
        (8100, 8113), (8300, 8311), (6100, 6196), (6201, 6296), (9005, 9044), (9027, 9045),
        (10002, 10045), (10003, 10044), (12001, 12096), (12101, 12118), (15003, 15096),
        (15103, 15196), (30001, 30096), (30101, 30196),
    ];

    internal static Dictionary<string, bool> Read(string configDirectory, Dictionary<string, string> versions)
    {
        if (!Path.IsPathFullyQualified(configDirectory)) return [];
        return Collect(versions, file => new FileStream(Path.Combine(configDirectory, file),
            FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
    }

    private static JsonElement Field(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    private static bool? Flag(JsonElement parent, string name) => Field(parent, name).ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    // Keep each source independent. A config locked for writing or a changed schema
    // must neither disable the other sources nor cause us to invent "off" values.
    private static Dictionary<string, bool> Collect(Dictionary<string, string> versions, Func<string, Stream> open)
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        void Source(string id, string version, Action<JsonElement, Action<string, bool?>> scan, string? file = null)
        {
            if (!versions.TryGetValue(id, out var installed) || installed != version) return;
            try
            {
                using var data = open(file ?? id + ".json");
                if (data.Length is <= 0 or > 8 * 1024 * 1024) return;
                using var doc = JsonDocument.Parse(data, new JsonDocumentOptions { AllowDuplicateProperties = false });
                if (doc.RootElement.ValueKind != JsonValueKind.Object || data.Position != data.Length) return;
                scan(doc.RootElement, (key, value) =>
                {
                    if (value.HasValue) result[id + "." + key] = value.Value;
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                // A later scan can retry after the host finishes its save.
            }
        }

        // The inspected builds use Nodes -> config key -> Values and the
        // same eight boolean fields. Other builds remain unknown.
        static void Reborn(JsonElement root, Action<string, bool?> add)
        {
            JsonElement Values(string key) => Field(Field(Field(root, "Nodes"), key), "Values");
            var tweaks = Values("actions.tweaks");
            foreach (var key in new[] { "AutoAutos", "PreventMovingWhileCasting", "CancelCastOnDeadTarget", "PreferMouseover", "SmartTargeting" })
                add(key, Flag(tweaks, key));
            add("AlignDashToCamera", Flag(Values("actions.shared"), "AlignDashToCamera"));
            var outdoors = Values("actions.outofcombat");
            add("AutoPeloton", Flag(outdoors, "Enabled") & Flag(outdoors, "AutoPeloton"));
        }
        Source("BossModReborn", "7.5.8.37", Reborn);
        Source("BossModReborn", "7.5.8.39", Reborn);
        Source("BossModReborn", "7.5.8.40", Reborn);
        Source("WrathCombo", "1.0.4.29", Wrath);
        Source("Questionable", "16.1.0.1", (root, add) =>
        {
            var general = Field(root, "General");
            foreach (var key in new[] { "ClearTimeManeuvers", "SkipSniping", "RepairGear", "ConfigureTextAdvance" })
                add(key, Flag(general, key));
        });
        Source("AutoDuty", "0.0.0.409", AutoDuty, "AutoDuty/AutoDutyConfigV2.json");
        Source("AutoHook", "6.1.1.7", (root, add) => add("ResetAfkTimer", Flag(root, "ResetAfkTimer")));
        Source("LazyLoot", "5.4.0.0", (root, add) => add("FulfEnabled", Flag(root, "FulfEnabled")));
        Source("TextAdvance", "3.3.0.1", (root, add) =>
        {
            var main = Field(root, "MainConfig");
            add("QuestAccept", Flag(main, "EnableQuestAccept"));
            add("QuestComplete", Flag(main, "EnableQuestComplete"));
            add("ItemSubmit", Flag(main, "EnableRequestHandin"));
            add("TalkSkip", Flag(main, "EnableTalkSkip"));
            add("CutsceneSkip", Flag(main, "EnableCutsceneEsc") & Flag(main, "EnableCutsceneSkipConfirm"));
        }, "TextAdvance/DefaultConfig.json");
        static void Navigation(JsonElement root, Action<string, bool?> add)
        {
            add("EnableDTR", Flag(root, "EnableDTR"));
            add("ShowWaypoints", Flag(root, "ShowWaypoints"));
        }
        // These additional builds were verified for the disk fields only. Keep the
        // runtime and write allow-list in NavigationFeatureAccess independent.
        Source("Navex", "1.0.4.0", Navigation);
        Source("Navex", "1.0.6.0", Navigation);
        Source("Navex", "1.0.7.0", Navigation);
        Source("Navex", "1.0.8.0", Navigation);
        Source("vnavmesh", "0.9.5.0", Navigation);
        static void Travel(JsonElement root, Action<string, bool?> add) => add("UseSprint", Flag(root, "UseSprint"));
        Source("MappingTheRealm", "2.0.0.0", Travel);
        Source("MappingTheRealm", "2.0.0.5", Travel);
        Source("MappingTheRealm", "2.0.0.6", Travel);
        return result;
    }

    private static void Wrath(JsonElement root, Action<string, bool?> add)
    {
        var rotation = Field(root, "RotationConfig");
        add("Enabled", Flag(rotation, "Enabled"));
        add("EnableInInstance", Flag(rotation, "EnableInInstance"));
        var heal = Field(rotation, "HealerSettings");
        add("AutoCleanse", Flag(heal, "AutoCleanse"));
        add("AutoRez", Flag(heal, "AutoRez"));
        add("AutoRezOutOfParty", Flag(heal, "AutoRez") & Flag(heal, "AutoRezOutOfParty"));
        add("RetargetHealingActionsToStack", Flag(root, "RetargetHealingActionsToStack"));

        var presets = Field(root, "EnabledActionsV6");
        if (presets.ValueKind != JsonValueKind.Array || presets.GetArrayLength() > 16384) return;
        var on = new HashSet<int>();
        foreach (var entry in presets.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Number || !entry.TryGetInt32(out var value)) return;
            on.Add(value);
        }
        bool Any((int Parent, int Preset)[] pairs) => Array.Exists(pairs, p => on.Contains(p.Parent) && on.Contains(p.Preset));
        // DRK has an extra cooldown group between the job preset and the interrupt.
        var tank = Any(TankInterrupt) || (on.Contains(5010) && on.Contains(5013) && on.Contains(5014))
            || (on.Contains(5050) && on.Contains(5051) && on.Contains(5052));
        add("Lucid", Any(Lucid));
        add("TankInterrupt", tank);
        add("Interrupt", tank || Any(OtherInterrupt));
    }

    private static void AutoDuty(JsonElement root, Action<string, bool?> add)
    {
        var profiles = Field(root, "profileData");
        // Don't guess which character-specific profile is active.
        if (profiles.ValueKind != JsonValueKind.Array || profiles.GetArrayLength() != 1) return;
        var config = Field(profiles[0], "Config");
        var duty = Field(config, "DutyConfig");
        add("LootTreasure", Flag(duty, "LootTreasure"));
        add("AutoManageBossModAISettings", Flag(duty, "AutoManageBossModAISettings"));
        var loop = Field(config, "Loop");
        bool? Enabled(string stage, string kind)
        {
            var phase = Field(loop, stage);
            if (Flag(phase, "Enabled") is not true) return Flag(phase, "Enabled");
            var actions = Field(phase, "Actions");
            if (actions.ValueKind != JsonValueKind.Array) return null;
            var expected = "AutoDuty.Configurations." + kind + "LoopActionConfig";
            bool? enabled = false;
            foreach (var action in actions.EnumerateArray())
            {
                var type = Field(action, "$type");
                if (type.ValueKind != JsonValueKind.String)
                {
                    if (enabled != true) enabled = null;
                    continue;
                }
                if (type.GetString()!.Split(',', 2)[0] == expected) enabled |= Flag(action, "Enabled");
            }
            return enabled;
        }
        foreach (var kind in new[] { "AutoEquip", "Repair" })
            add(kind, Enabled("Pre", kind) | Enabled("Between", kind));
    }
}
