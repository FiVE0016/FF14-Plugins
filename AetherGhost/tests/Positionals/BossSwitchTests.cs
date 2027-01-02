using System.Reflection;
using LocalToolkit;

internal static class BossSwitchTests
{
    private sealed class Plugin(string name, bool loaded, List<string> calls)
    {
        internal string State = loaded ? "Loaded" : "Unloaded";
        internal bool Wanted = loaded;
        internal bool FailLoad, FailUnload, FailSave;
        internal BossEndpoint Endpoint => new(name, () => State, () => Wanted,
            value =>
            {
                calls.Add($"{name} save {value}");
                if (FailSave && value) throw new IOException("save");
                Wanted = value;
                return Task.CompletedTask;
            },
            async () =>
            {
                calls.Add($"{name} unload");
                await Task.Yield();
                State = FailUnload ? "UnloadError" : "Unloaded";
                if (FailUnload) throw new IOException("unload");
            },
            async () =>
            {
                calls.Add($"{name} load");
                await Task.Yield();
                if (State != "Unloaded" || !Wanted) throw new InvalidOperationException("unsafe load");
                State = FailLoad ? "LoadError" : "Loaded";
                if (FailLoad) throw new IOException("load");
            });
    }

    // Exercise both API 15 layouts without loading or saving user profiles.
    private sealed class LegacyProfile(Guid id)
    {
        public bool? Temporary;
        public object[] Plugins { get; set; } = [new { WorkingPluginId = id, IsEnabled = true }];
        public bool? WantsPlugin(Guid key) => key == id ? Temporary ?? true : null;
        public Task AddOrUpdateAsync(Guid key, string name, bool state, bool apply = true) =>
            key == id && !apply ? Task.CompletedTask : throw new InvalidOperationException("profile-wide apply");
    }

    private sealed class LegacyManager(Guid id)
    {
        public LegacyProfile DefaultProfile { get; set; } = new(id);
        public LegacyProfile[] Profiles { get; set; } = [];
    }

    private sealed class CurrentManager(Guid id)
    {
        public bool? Saved = false;
        public bool InCollection;
        public Guid[] Ids = [id];
        public bool IsInAnyCustomProfile(Guid key) => key == id && InCollection;
        public IReadOnlyList<Guid> GetStoredPluginStateIds() => Ids;
        public bool? TryGetPluginEnabledState(Guid key) => key == id ? Saved : null;
        public Task SetPluginEnabledStateAsync(Guid key, string name, bool enabled, bool apply = false)
        {
            if (apply || key != id) throw new InvalidOperationException("unexpected plugin or profile-wide apply");
            Saved = enabled;
            return Task.CompletedTask;
        }
    }

    private sealed class FolderManager(Guid id)
    {
        public object ActiveProfile { get; set; } = new();
        public bool InFolder;
        public bool Enabled;
        public bool IsInAnyCustomFolder(Guid key) => key == id && InFolder;
        public IReadOnlyList<Guid> GetStoredPluginStateIDs() => [id];
        public bool? TryGetPluginEnabledState(Guid key) => key == id ? Enabled : null;
        public Task SetPluginEnabledStateAsync(Guid key, string name, bool enabled, bool apply)
        {
            if (apply || key != id) throw new InvalidOperationException("unexpected change");
            Enabled = enabled;
            return Task.CompletedTask;
        }
    }

    private static async Task ProfileChecks(Type loader, Action<bool, string> check)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var contract = loader.GetMethod("StateMethods", flags)!
            .CreateDelegate<Func<Type, (MethodInfo Save, MethodInfo Wants)>>();
        var owner = loader.GetMethod("StateOwner", flags)!.CreateDelegate<Func<object, object>>();
        var snapshot = loader.GetMethod("StateSnapshot", flags)!
            .CreateDelegate<Func<object, object, MethodInfo, Func<Guid, bool?>>>();
        var id = Guid.NewGuid();
        var old = new LegacyManager(id);
        var legacy = contract(old.GetType());
        var profile = owner(old);
        bool? Prior() => snapshot(old, profile, legacy.Wants)(id);
        check(ReferenceEquals(profile, old.DefaultProfile) && Prior() == true, "15.0.4 default profile");
        await (Task)legacy.Save.Invoke(profile, [id, "Example", true, false])!;
        old.DefaultProfile.Temporary = false;
        check(Prior() == null, "15.0.4 temporary override");
        old.DefaultProfile.Temporary = null;
        old.Profiles = [old.DefaultProfile, new LegacyProfile(id)];
        check(Prior() == null, "15.0.4 custom collection");
        old.Profiles = [old.DefaultProfile];
        old.DefaultProfile.Plugins = [.. old.DefaultProfile.Plugins, .. old.DefaultProfile.Plugins];
        check(Prior() == null, "15.0.4 duplicate entry");
        old.DefaultProfile = new LegacyProfile(id);
        old.Profiles = [old.DefaultProfile];
        check(Prior() == null, "15.0.4 replaced default profile");
        var current = new CurrentManager(id);
        var modern = contract(current.GetType());
        var store = owner(current);
        bool? Now() => snapshot(current, store, modern.Wants)(id);
        check(ReferenceEquals(store, current) && Now() == false, "15.0.5 explicit disabled state");
        await (Task)modern.Save.Invoke(store, [id, "Example", true, false])!;
        check(Now() == true, "15.0.5 individual setting");
        current.InCollection = true;
        check(Now() == null, "15.0.5 custom collection protected");
        current.InCollection = false;
        current.Ids = [id, id];
        check(Now() == null, "15.0.5 duplicate entry");
        current.Ids = [];
        check(Now() == null, "15.0.5 missing entry");
        current.Ids = [id];
        current.Saved = null;
        check(Now() == null, "15.0.5 removed after snapshot");

        var folders = new FolderManager(id);
        var latest = contract(folders.GetType());
        var bind = loader.GetMethod("BindState", flags)!
            .CreateDelegate<Func<object, object, MethodInfo, Func<Guid, bool?>>>();
        var active = bind(folders, owner(folders), latest.Wants);
        check(active(id) == false && active(Guid.Empty) == null, "active profile reads individual state");
        await (Task)latest.Save.Invoke(folders, [id, "Example", true, false])!;
        check(active(id) == true, "active profile updates only one plugin");
        folders.InFolder = true;
        check(active(id) == null, "custom folder remains protected");
        folders.InFolder = false;
        folders.ActiveProfile = new();
        check(active(id) == null && bind(folders, owner(folders), latest.Wants)(id) == true,
            "profile switch invalidates old operation even with identical plugin state");
    }

    internal static async Task Run(Assembly toolkit, Assembly api, Action<bool, string> check)
    {
        var loader = toolkit.GetType("LocalToolkit.BossPluginLoader", true)!;
        var method = loader.GetMethod("Contract", BindingFlags.NonPublic | BindingFlags.Static)!;
        check(method.Invoke(null, [api]) != null, "Dalamud loader and profile method contracts");
        void Properties(string type, params string[] names)
        {
            foreach (var name in names) check(api.GetType("Dalamud.Plugin.Internal." + type, true)!
                .GetProperty(name)?.GetMethod != null, type + "." + name);
        }
        Properties("Types.LocalPlugin", "InternalName", "State", "EffectiveWorkingPluginId", "Manifest",
            "IsOutdated", "IsBanned", "IsDev", "IsDecommissioned", "IsWantedByAnyProfile");
        Properties("Types.Manifest.LocalPluginManifest", "ScheduledForDeletion");
        Properties("PluginManager", "InstalledPlugins", "PluginsReady", "SafeMode");
        Properties("Profiles.ProfileManager", "Profiles", "IsBusy");
        await ProfileChecks(loader, check);
        var calls = new List<string>();
        var a = new Plugin("A", true, calls);
        var b = new Plugin("B", false, calls);
        var errors = new List<Exception>();
        bool Normal() => a.State == "Loaded" || b.State == "Loaded";
        async Task<string> Switch(bool reverse = false, bool stale = false)
        {
            calls.Clear();
            errors.Clear();
            return await BossSwitchPlan.Switch(reverse ? b.Endpoint : a.Endpoint, reverse ? a.Endpoint : b.Endpoint,
                () => stale || Normal(), errors.Add);
        }
        await Switch();
        check(calls.SequenceEqual(["A unload", "A save False", "B save True", "B load"]) &&
            !a.Wanted && b.Wanted && b.State == "Loaded" && a.State == "Unloaded", "unload before load");
        await Switch(true);
        check(a.Wanted && !b.Wanted && a.State == "Loaded" && b.State == "Unloaded", "switch back");
        b.FailLoad = true;
        await Switch();
        check(calls.SequenceEqual(["A unload", "A save False", "B save True", "B load", "B unload", "B save False",
            "A save True", "A load"]) && errors.Count == 1 && a.State == "Loaded" && !b.Wanted, "rollback failed load");
        b.FailLoad = false;
        b.FailSave = true;
        await Switch();
        check(!calls.Contains("B load") && a.Wanted && a.State == "Loaded" && !b.Wanted, "rollback failed save");
        b.FailSave = false;
        b.State = "Loading";
        await Switch();
        check(calls.Count == 0, "busy plugin left alone");
        b.State = "Unloaded";
        a.FailUnload = true;
        await Switch();
        check(calls.SequenceEqual(["A unload"]) && !b.Wanted && a.Wanted, "unload failure never loads second plugin");
        a.FailUnload = false;
        a.State = "Loaded";
        check((await Switch(stale: true)).Contains("重启") && !a.Wanted && b.Wanted && !Normal(), "stale IPC deferred");
        await Switch();
        check(!a.Wanted && b.Wanted && b.State == "Loaded" && calls.SequenceEqual(["B load"]), "start from neither");
        a.Wanted = true;
        a.State = "Loaded";
        await Switch();
        check(calls.SequenceEqual(["A unload", "A save False"]) && !a.Wanted && b.Wanted, "resolve conflicting loads");
        Console.WriteLine("OK BossMod switch, rollback, IPC and loader contract");
    }
}
