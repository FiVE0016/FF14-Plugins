using Dalamud.Plugin;

namespace LocalToolkit.WinMan;

// Only the two verified settings windows and their AI panels have different
// ImGui identities. A shared radar uses the same key but a different owner.
internal sealed class BossWindowLink(string owner, string name)
{
    internal const string Settings = "Boss Mod Settings";
    internal const string RebornSettings = "BossMod Reborn###BMRConfig";
    internal const string Movement = "Multibox settings###AI";
    internal const string RebornMovement = "Automovement###AI debug window";
    internal const string RebornSettingsId = "###BMRConfig";
    internal const string RebornMovementId = "###AI debug window";

    internal string Owner { get; } = owner;
    internal string Name { get; set; } = name;

    internal static bool IsAuxiliary(ManagedMember member) =>
        member.LiveOwner is "BossMod" or "BossModReborn" &&
        (member.LiveName == Movement || member.LiveName.EndsWith(RebornMovementId, StringComparison.Ordinal) ||
         member.LiveName.EndsWith(BossRadarTabTitle.WindowId, StringComparison.Ordinal));

    internal static string? SoleProvider(IEnumerable<IExposedPlugin> installed)
    {
        string? active = null;
        foreach (var plugin in installed)
        {
            if (plugin == null || plugin.InternalName is not ("BossMod" or "BossModReborn") || !plugin.IsLoaded) continue;
            if (active != null) return null;
            active = plugin.InternalName;
        }
        return active;
    }

    internal static void Refresh(Configuration config, IEnumerable<IExposedPlugin> installed)
    {
        var active = SoleProvider(installed);
        foreach (var group in config.Groups)
        foreach (var member in group.Members)
        {
            var name = member.NativeName;
            var target = active == null || member.OwnerInternalName is not ("" or "BossMod" or "BossModReborn")
                ? null : Target(name, active);
            // Explicitly grouped windows take precedence, even in a closed group.
            var before = member.LiveName;
            if (target == null || (!SameWindow(target, name) && AlreadyGrouped(config, target)))
                member.BossLink = null;
            else if (member.BossLink?.Owner != active)
                member.BossLink = new(active!, target);
            if (!ReferenceEquals(before, member.LiveName) && !SameWindow(before, member.LiveName))
            {
                member.Attached = false;
                member.UndockedFrames = 0;
                member.MissingLogged = false;
            }
        }
    }

    private static string? Target(string name, string active)
    {
        var reborn = active == "BossModReborn";
        if (name.EndsWith(BossRadarTabTitle.WindowId, StringComparison.Ordinal)) return name;
        if (name == Settings || name.EndsWith(RebornSettingsId, StringComparison.Ordinal))
            return reborn ? RebornSettings : Settings;
        if (name == Movement || name.EndsWith(RebornMovementId, StringComparison.Ordinal))
            return reborn ? RebornMovement : Movement;
        return null;
    }

    private static bool SameWindow(string left, string right) =>
        RestoreMatch.WindowKey(left).SequenceEqual(RestoreMatch.WindowKey(right));

    private static bool AlreadyGrouped(Configuration config, string name)
    {
        var id = RestoreMatch.WindowKey(name);
        foreach (var group in config.Groups)
        foreach (var member in group.Members)
            if (RestoreMatch.WindowKey(member.NativeName).SequenceEqual(id)) return true;
        return false;
    }
}
