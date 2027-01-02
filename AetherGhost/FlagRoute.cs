using System.Numerics;
using System.Reflection;

namespace LocalToolkit;

internal static class FlagRoute
{
    internal const int Fastest = 0, Cheapest = 1, FreeOnly = 2;
    internal const int Inherit = 0, Roulette = -1;
    internal const float Radius = 1f;
    internal const float SpatialRadius = 1.5f;
    internal const float SafeStopRadius = 5f;

    // 2D pins have no elevation. The route owner must also confirm the actual
    // map layer and (for a flagged safe stop) the ground receipt of its own ticket.
    internal static bool Within(Vector2 pin, Vector3 position, float radius) =>
        float.IsFinite(position.Y) && Vector2.DistanceSquared(pin, new(position.X, position.Z)) <= radius * radius;

    // Estimates for local legs only. Compare the two approaches and the transfer overhead,
    // then let the game re-quote any paid request before submitting it.
    internal static float MoveSeconds(float meters, bool ride, bool fly, bool mounted)
    {
        if (meters <= Radius) return 0;
        if (!ride || !mounted && !fly && meters <= 35) return meters / 6f;
        return (mounted ? 0f : 1.5f) + (fly ? .8f + meters / 20f : meters / 10f);
    }

    internal static bool LocalCrystal(Wayfinder.AetheryteQuote quote, uint origin, int fare) =>
        origin != 0 && quote.Origin == origin && quote.Territory == origin && quote.Id != 0 &&
        quote.SubIndex == 0 && quote.EstateId == 0 && float.IsFinite(quote.Position.LengthSquared()) &&
        (fare == Fastest || fare is Cheapest or FreeOnly && quote.Cost == 0);

    internal static string FareName(int fare) => fare switch
    {
        Fastest => "最短耗时",
        Cheapest => "最低费用",
        _ => "不许付款",
    };

    // Without a travel provider use just one native direct teleport. Never
    // substitute a house or a different map layer. Recheck the live quote at dispatch.
    internal static Wayfinder.AetheryteQuote? Direct(IEnumerable<Wayfinder.AetheryteQuote> quotes,
        uint area, Vector2 target, int fare, uint hub = 0)
    {
        if (fare is < Fastest or > FreeOnly || area == 0 || !float.IsFinite(target.LengthSquared())) return null;
        var eligible = quotes.Where(x => x.Territory == area && x.Origin != area && x.SubIndex == 0 &&
            (hub == 0 || x.Id == hub) && (fare != FreeOnly || x.Cost == 0) &&
            float.IsFinite(x.Position.LengthSquared()));
        float Distance(Wayfinder.AetheryteQuote x) => Vector2.DistanceSquared(new(x.Position.X, x.Position.Z), target);
        return (fare == Cheapest ? eligible.OrderBy(x => x.Cost).ThenBy(Distance)
            : eligible.OrderBy(Distance).ThenBy(x => x.Cost)).ThenBy(x => x.Id).FirstOrDefault();
    }

    // Compare only ordinary crystals whose zone can reach the destination on
    // foot. Coordinates in different zones cannot be compared for distance.
    internal static Wayfinder.AetheryteQuote? Relay(IEnumerable<Wayfinder.AetheryteQuote> quotes,
        uint origin, uint area, Vector2 target, int fare, uint hub, int walk, Func<uint, uint, int> hops)
    {
        if (fare is < Fastest or > FreeOnly || area == 0 || origin == 0 || area == origin ||
            !float.IsFinite(target.LengthSquared()) || walk == -2 || walk >= 0 && fare != Fastest) return null;
        var options = quotes.Where(q => q.Origin == origin && q.Territory != 0 && q.Territory != origin &&
                q.Id != 0 && q.SubIndex == 0 && q.EstateId == 0 && (fare != FreeOnly || q.Cost == 0) &&
                (hub == 0 || q.Id == hub) && float.IsFinite(q.Position.LengthSquared()) &&
                Wayfinder.AetheryteTravel.HouseKind(q.Id, q.SubIndex, q.Territory) == Wayfinder.Residence.None)
            .Select(q => (Quote: q, Hops: q.Territory == area ? 0 : hops(q.Territory, area)))
            .Where(x => x.Hops >= 0 && (walk < 0 || x.Hops < walk));
        float Distance(Wayfinder.AetheryteQuote q) => q.Territory != area ? 0 :
            Vector2.DistanceSquared(new(q.Position.X, q.Position.Z), target);
        return options.OrderBy(x => fare == Cheapest ? x.Quote.Cost : 0).ThenBy(x => x.Hops)
            .ThenBy(x => Distance(x.Quote)).ThenBy(x => x.Quote.Cost).ThenBy(x => x.Quote.Id)
            .Select(x => x.Quote).FirstOrDefault();
    }

    internal static int ResolveMount(int mount, bool unlocked) =>
        mount > 0 && !unlocked ? Roulette : mount;

    // Omitted settings inherit the MTR profile. Do not submit a second
    // aetheryte transfer when resuming a leg that already used Telepo.
    internal static bool ConfigureTeleport(Dictionary<string, object> options, bool teleportIssued)
    {
        if (teleportIssued) options["UseAetherytes"] = false;
        return !options.TryGetValue("UseAetherytes", out var value) || value is not false;
    }

    // PathToMapFlag cannot carry a policy. PathToArea with includeHeight=false
    // resolves the floor in the destination zone, but would silently pick ward 1.
    internal static bool NeedsWard(bool sameZone, uint intendedUse) => !sameZone && intendedUse == 13;
    internal static Vector3 Center(Vector2 target) => new(target.X, 100f, target.Y);

    internal static Dictionary<string, object> Options(int fare, int mount, bool sameZone)
    {
        if (fare is < Fastest or > FreeOnly) throw new ArgumentOutOfRangeException(nameof(fare));
        if (mount is < Roulette or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(mount));
        Dictionary<string, object> options = new(StringComparer.Ordinal)
        {
            ["QueueIfBusy"] = false,
            ["ReplaceOwnRoute"] = false,
            ["LandAndDismount"] = false,
            ["StayInZone"] = sameZone,
            ["PreferFastest"] = fare != Cheapest,
            ["PreferCheapest"] = fare == Cheapest,
        };
        // Unset keys inherit the user's transport, flight, reserve and mount preferences.
        if (mount != Inherit)
        {
            options["UseMount"] = true;
            options["UseMountRoulette"] = mount == Roulette;
            options["MountId"] = (uint)Math.Max(0, mount);
        }
        if (fare == FreeOnly)
        {
            // Even a same-zone route can spend gil. Do not trust quotes or tickets.
            options["UseAetherytes"] = false;
            options["UseWarps"] = false;
            options["UseChocoboPorter"] = false;
            options["MinimumGilReserve"] = 999_999_999;
        }
        return options;
    }

    // Dalamud converts the dictionary to the provider's record. Unknown keys
    // are silently dropped, so validate the full contract before any submission.
    internal static bool Compatible(Assembly provider, Type options)
    {
        if (options.Assembly != provider || options.FullName != "MappingTheRealm.Ipc.MovementOptions") return false;
        foreach (var (key, value) in Options(FreeOnly, 1, true))
        {
            var property = options.GetProperty(key);
            if (property?.SetMethod is not { IsPublic: true } ||
                Nullable.GetUnderlyingType(property.PropertyType) != value.GetType()) return false;
        }
        return true;
    }

    internal static bool Accepts(Assembly provider, MethodInfo method) =>
        method.Module.Assembly == provider && method.ReturnType == typeof(Task) &&
        method.GetParameters() is [var zone, var point, var radius, var height, var options] &&
        zone.ParameterType == typeof(uint) && point.ParameterType == typeof(Vector3) &&
        radius.ParameterType == typeof(float) && height.ParameterType == typeof(bool) &&
        Compatible(provider, options.ParameterType);
}
