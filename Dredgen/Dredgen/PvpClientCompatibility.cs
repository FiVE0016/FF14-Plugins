using System.Reflection;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace LocalToolkit;

// Both features depend on the same CN client layout. Keep the exact game and
// interop builds together, then verify each feature's own layout at the call site.
internal static class PvpClientCompatibility
{
    internal static bool SupportsLayout(string? game, Version? structs) =>
        game == "2026.11.25.0000.0000" && IntPtr.Size == 8 &&
        structs is { Major: 7, Minor: 58, Build: 1, Revision: 9744 or 9794 or 9870 or 9871 };

    // Match the loaded interop assembly, not the one used at compile time.
    // Explicit offsets describe the game layout even for one-byte bool fields.
    internal static unsafe bool Matches<T>(int size, params ReadOnlySpan<(string Name, int Offset)> fields)
        where T : unmanaged
    {
        if (sizeof(T) != size || !typeof(T).IsExplicitLayout) return false;
        foreach (var (name, offset) in fields)
        {
            var field = typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field?.GetCustomAttribute<FieldOffsetAttribute>()?.Value != offset) return false;
        }
        return true;
    }

    internal static readonly bool LimitLayout =
        Matches<AddonLimitBreak>(680) &&
        Matches<LimitBreakController>(16, (nameof(LimitBreakController.BarCount), 8),
            (nameof(LimitBreakController.CurrentUnits), 10), (nameof(LimitBreakController.BarUnits), 12),
            (nameof(LimitBreakController.IsPvP), 15));

    internal static bool SupportsWheel(Version? dalamud) =>
        dalamud is { Major: 15, Minor: 0, Build: 4, Revision: 3 } or
                   { Major: 15, Minor: 0, Build: 5, Revision: 0 };
}
