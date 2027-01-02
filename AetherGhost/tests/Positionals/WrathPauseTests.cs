using System.Reflection;

// Exercise the real lease state machine with inert delegates. No loaded game,
// Wrath instance, HTTP status check, callback registration or config write.
internal static class WrathPauseTests
{
    private sealed record Entry(string InternalPluginName, string IPCPrefixForCallback);
    private sealed class Registry
    {
        internal readonly Dictionary<Guid, Entry> Registrations = [];
    }
    private sealed class Provider
    {
        internal readonly Registry Leasing = new();
    }

    internal static void Run(Assembly dredgen, Action<bool, string> check)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic;
        var type = dredgen.GetType("LocalToolkit.PvpWrathPause", true)!;
        var supported = type.GetMethod("Supported", statics)!.CreateDelegate<Func<Assembly, bool>>();
        check(!supported(dredgen), "unrelated assemblies never get a Wrath pause");
        var leaseType = type.GetNestedType("Lease", BindingFlags.NonPublic)!;
        var acquire = leaseType.GetMethod("Acquire", instance)!;
        var release = leaseType.GetMethod("Release", instance)!;
        var cancel = leaseType.GetMethod("Cancel", instance)!;
        var token = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var ownership = type.GetMethod("Owns", statics)!.CreateDelegate<Func<object, Guid, bool>>();
        var provider = new Provider();
        var registrations = provider.Leasing.Registrations;
        registrations.Add(token, new("Dredgen", "Dredgen.PvpPause"));
        registrations.Add(foreign, new("LocalToolkit", "LocalToolkit.TargetPriority"));
        check(ownership(provider, token) && !ownership(provider, foreign) && !ownership(provider, Guid.Empty),
            "identify only the Dredgen PvP lease, leaving AG and missing tokens alone");
        registrations[token] = new("Dredgen", "Other");
        check(!ownership(provider, token), "the same plugin name cannot authorize a different callback");

        void Scenario(string label, int safeChecks = 2, int result = 0, bool own = true,
            bool effective = true, bool empty = false, bool success = false)
        {
            var lease = Activator.CreateInstance(leaseType, true)!;
            int probes = 0, requests = 0, writes = 0, reads = 0, returns = 0;
            Func<bool> safe = () => ++probes <= safeChecks;
            Func<Guid?> register = () => { ++requests; return empty ? Guid.Empty : own ? token : foreign; };
            Func<Guid, bool> owns = value => value == token;
            Func<Guid, bool, int> set = (value, state) =>
            {
                ++writes;
                check(value == token && !state, label + " only the Dredgen lease can pause rotation");
                return result;
            };
            Func<bool> enabled = () => { ++reads; return !effective; };
            Action<Guid> giveBack = value =>
            {
                check(value == token, label + " must not release another owner's lease");
                ++returns;
            };
            var actual = (bool)acquire.Invoke(lease, [safe, register, owns, set, enabled])!;
            check(success == actual, label + " activation requires a successful set and confirmed pause");
            var rented = own && !empty && safeChecks > 0;
            check(requests == (safeChecks > 0 ? 1 : 0) && writes == (rented && safeChecks >= 2 ? 1 : 0) &&
                reads == (writes == 1 && result is 0 or 13 ? 1 : 0), label + " bounded provider calls");
            if (rented)
                check(acquire.Invoke(lease, [safe, register, owns, set, enabled]) is false && requests == 1,
                    label + " no duplicate lease");
            release.Invoke(lease, [giveBack]);
            release.Invoke(lease, [giveBack]);
            check(returns == (rented ? 1 : 0), label + " release once even when activation fails");
        }

        Scenario("cold IPC cache", safeChecks: 0);
        Scenario("cache invalidated during registration", safeChecks: 1);
        Scenario("empty lease", empty: true);
        Scenario("foreign lease", own: false);
        Scenario("IPC disabled", result: 10);
        Scenario("lease revoked", result: 11);
        Scenario("overridden by another provider", effective: false);
        Scenario("acknowledged duplicate", result: 13, success: true);
        Scenario("normal", success: true);

        foreach (var reason in new[] { 0, 1, 2, 3, 4, 5 })
        {
            var lease = Activator.CreateInstance(leaseType, true)!;
            Func<bool> safe = () => true, enabled = () => false;
            Func<Guid?> register = () => token;
            Func<Guid, bool> owns = id => id == token;
            Func<Guid, bool, int> set = (_, _) => 0;
            check(acquire.Invoke(lease, [safe, register, owns, set, enabled]) is true, "live test lease");
            cancel.Invoke(lease, [reason, ""]);
            check(leaseType.GetProperty("Ended", instance)!.GetValue(lease) is true &&
                Equals(leaseType.GetProperty("Revoked", instance)!.GetValue(lease), reason == 0),
                "user cancellation is distinct from a job change or provider unload");
            var released = false;
            Action<Guid> giveBack = _ => released = true;
            release.Invoke(lease, [giveBack]);
            check(!released && acquire.Invoke(lease, [safe, register, owns, set, enabled]) is false,
                "never release a terminated lease to a replacement provider or reuse the expired token");
        }
    }
}
