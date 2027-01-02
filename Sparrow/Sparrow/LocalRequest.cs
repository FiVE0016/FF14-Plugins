namespace Sparrow;

internal sealed class LocalRequest
{
    internal readonly string[] Parts;
    internal readonly string Destination;
    internal bool Preview => Parts[0] == "preview";
    internal bool Fly => Parts[0] == "fly";

    private LocalRequest(string[] parts)
    {
        Parts = parts;
        Destination = Preview || Fly ? parts.ElementAtOrDefault(1) ?? "target" : parts[0];
    }

    // Old macros may ask to walk or fly to a flag. Never forward them to
    // AETHER GHOST, which can choose paid transport according to its settings.
    internal static LocalRequest? Parse(string text)
    {
        var parts = text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var request = new LocalRequest(parts);
        return request.Destination == "flag" && !request.Preview ? null : request;
    }
}
