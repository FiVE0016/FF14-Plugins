using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

internal sealed partial class BossDutyMovement
{
    internal static BossDutyMovement Create(IDalamudPluginInterface pi, IPluginLog log, bool alreadyLoggedIn)
    {
        var enabled = pi.GetIpcSubscriber<bool>("BossModReborn.AI.IsEnabled");
        var paused = pi.GetIpcSubscriber<bool>("BossModReborn.AI.IsMovementPaused");
        var set = pi.GetIpcSubscriber<bool, bool>("BossModReborn.AI.SetEnabled");
        var roster = pi.GetIpcSubscriber<string>("BossModReborn.PartyRoles.GetAll");
        var follow = pi.GetIpcSubscriber<ulong, bool>("BossModReborn.AI.Follow");
        var endpoint = new NavigationChannel(enabled);
        var followEndpoint = new NavigationChannel(follow);
        var pauseEndpoint = new NavigationChannel(paused);
        var bindings = new ConditionalWeakTable<Delegate, Reader>();
        Reader? Resolve()
        {
            if (endpoint.Handler is not { } handler) return null;
            if (bindings.TryGetValue(handler, out var current)) return current;
            var provider = handler.Method.Module.Assembly;
            if (provider.GetName().Version?.Revision != 40 || !BossProvider.IsRebornBuild(provider) ||
                !BossProvider.IsLoaded(pi, provider) || !followEndpoint.Matches(provider) || !pauseEndpoint.Matches(provider))
                return null;
            current = new Reader(provider, target => BossProvider.IsLoaded(pi, provider) &&
                endpoint.Handler == handler && followEndpoint.Matches(provider) && pauseEndpoint.Matches(provider) &&
                follow.InvokeFunc(target));
            bindings.Add(handler, current);
            return current;
        }
        return new(alreadyLoggedIn,
            () => enabled.HasFunction && paused.HasFunction && set.HasFunction && roster.HasFunction
                ? enabled.InvokeFunc() : null,
            () => paused.InvokeFunc(),
            player => ContainsSelf(roster.InvokeFunc(), player),
            // SetEnabled reports whether the switch changed. Only a later IsEnabled confirms the result.
            () => set.InvokeFunc(true),
            message => log.Information("[进本自动移动] {Status}", message)) { resolve = Resolve };
    }

    private Func<Reader?>? resolve;
    private long nextProbe;

    internal void ObserveLife(Scene current, bool dead, bool ready, long now)
    {
        if (now < nextProbe) return;
        try
        {
            var source = current == default ? null : resolve?.Invoke();
            Observe(source, current, dead, ready);
            if (source == null && current != default) nextProbe = now + 1000;
        }
        catch (Exception ex)
        {
            Observe(null, default, false, false);
            nextProbe = now + 5000;
            report("无法核对 BMR 复活前后的移动状态，保留当前设置。" + ex.GetType().Name);
        }
    }

    // Bind once per live IPC provider. Never serialize a roster, scan
    // assemblies or retain actors on the normal frame path.
    private sealed class Reader : IRecovery
    {
        private readonly Func<Follow?> read;
        private readonly Func<ulong, bool> resume;
        private readonly FieldInfo instance, config, selection, world, zone, party, members, content, id;
        private readonly FieldInfo dead, job, actorId, cutscene;
        private readonly PropertyInfo actor;
        public object Generation { get; } = new();
        public int Selected => selection.GetValue(config.GetValue(null)) is int slot ? slot : -1;

        internal Reader(Assembly provider, Func<ulong, bool> resume)
        {
            this.resume = resume;
            var ai = provider.GetType("BossMod.AI.AIManager", true)!;
            if (!PluginCompatibility.MatchesMethods(provider, ai.GetMethod("Update")!,
                ai.GetMethod("SwitchToFollow", [typeof(int)])!)) throw new NotSupportedException();
            instance = ai.GetField("Instance")!;
            config = ai.GetField("_config", BindingFlags.NonPublic | BindingFlags.Static)!;
            selection = config.FieldType.GetField("FollowSlot")!;
            world = ai.GetField("WorldState")!;
            zone = world.FieldType.GetField("CurrentZone")!;
            party = world.FieldType.GetField("Party")!;
            members = party.FieldType.GetField("Members")!;
            var member = members.FieldType.GetElementType()!;
            content = member.GetField("ContentId")!;
            id = member.GetField("InstanceId")!;
            cutscene = member.GetField("InCutscene")!;
            actor = party.FieldType.GetProperty("Item", [typeof(int)])!;
            actorId = actor.PropertyType.GetField("InstanceID")!;
            dead = actor.PropertyType.GetField("IsDead")!;
            job = actor.PropertyType.GetField("Class")!;

            var manager = Expression.Field(null, instance);
            var slot = Expression.Field(manager, "MasterSlot");
            var entries = Expression.Field(Expression.Field(Expression.Field(manager, world), party), members);
            var current = Expression.Property(Expression.Field(manager, "_settings"), "Current");
            var saved = Expression.Field(null, config);
            var value = Expression.New(typeof(Follow).GetConstructors().Single(), slot,
                Expression.Field(Expression.ArrayIndex(entries, slot), id), Expression.Field(saved, selection),
                Expression.OrElse(Expression.Field(saved, "ForbidMovement"), Expression.Field(current, "ForbidMovement")));
            read = Expression.Lambda<Func<Follow?>>(Expression.Condition(
                Expression.Equal(Expression.Field(manager, "Beh"), Expression.Constant(null)),
                Expression.Default(typeof(Follow?)), Expression.Convert(value, typeof(Follow?)))).Compile();
        }

        public Follow? Read() => read();

        public bool SlotEmpty(int slot) =>
            members.GetValue(party.GetValue(world.GetValue(instance.GetValue(null)))) is Array entries &&
            entries.GetValue(slot) is { } old && content.GetValue(old) is 0UL && id.GetValue(old) is 0UL;

        public bool Ready(Scene scene, Follow prior)
        {
            if (world.GetValue(instance.GetValue(null)) is not { } ws || zone.GetValue(ws) is not ushort here ||
                here != scene.Zone || party.GetValue(ws) is not { } group ||
                members.GetValue(group) is not Array entries || entries.GetValue(0) is not { } me ||
                id.GetValue(me) is not ulong local || local != scene.Player || cutscene.GetValue(me) is not false ||
                actor.GetValue(group, [0]) is not { } player || dead.GetValue(player) is not false ||
                actorId.GetValue(player) is not ulong self || self != scene.Player ||
                Convert.ToUInt32(job.GetValue(player)) != scene.Job) return false;
            // Follow resolves the live slot by actor ID. It never edits the saved FollowSlot.
            for (int slot = 0; slot < 8; ++slot)
                if (id.GetValue(entries.GetValue(slot)) is ulong target && target == prior.Target)
                    return actor.GetValue(group, [slot]) is { } master &&
                        actorId.GetValue(master) is ulong actual && actual == target;
            return false;
        }

        public bool Resume(ulong target) => resume(target);
    }
}
