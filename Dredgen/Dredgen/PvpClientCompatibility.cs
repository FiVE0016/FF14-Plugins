namespace LocalToolkit;

// Both features depend on the same CN client layout. Keep the exact game and
// interop builds together, then verify each feature's own layout at the call site.
internal static class PvpClientCompatibility
{
    internal static bool SupportsLayout(string? game, Version? structs) =>
        game == "2026.11.25.0000.0000" && IntPtr.Size == 8 &&
        structs is { Major: 7, Minor: 58, Build: 1, Revision: 9744 or 9794 or 9870 };

    internal static bool SupportsWheel(Version? dalamud) =>
        dalamud is { Major: 15, Minor: 0, Build: 4, Revision: 3 } or
                   { Major: 15, Minor: 0, Build: 5, Revision: 0 };
}
