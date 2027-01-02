using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using static FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureHotbarModule;

namespace LocalToolkit;

// Never identify a macro by name or icon. Only a dedicated one-line command
// opts in. A second line (including /micon) belongs to the user's own macro.
internal sealed unsafe class MapButtonSlots
{
    internal const string Command = "/dredgen mapToggle";
    internal const uint OriginalIcon = 7;   // MainCommand[16] 地图
    internal const uint TacticalIcon = 53;  // MainCommand[56] 对战资料
    internal const uint EditorIcon = 66329; // MacroIcon[101] circular arrows
    private const int Count = 100;
    private readonly bool[] matches = new bool[Count * 2];
    internal int Existing { get; private set; } = -1;
    internal int Empty { get; private set; } = -1;

    internal void Clear()
    {
        Existing = Empty = -1;
        Array.Clear(matches);
    }

    private static bool IsCommand(ReadOnlySpan<byte> text)
    {
        while (!text.IsEmpty && text[0] is 9 or 32) text = text[1..];
        while (!text.IsEmpty && text[^1] is 9 or 32) text = text[..^1];
        return System.Text.Ascii.EqualsIgnoreCase(text, "/dredgen mapToggle"u8);
    }

    internal static bool Dedicated(ref RaptureMacroModule.Macro macro)
    {
        var lines = macro.Lines;
        if (lines[0].Length <= 0 || !IsCommand(lines[0].AsSpan())) return false;
        for (var i = 1; i < lines.Length; i++)
            if (lines[i].Length > 0) return false;
        return true;
    }

    internal static bool Blank(ref RaptureMacroModule.Macro macro)
    {
        if (macro.Name.Length > 0 || macro.MacroIconRowId != 0 || macro.IconId is not (0 or 66001)) return false;
        foreach (ref var line in macro.Lines)
            if (line.Length > 0) return false;
        return true;
    }

    internal void Scan(RaptureMacroModule* macros)
    {
        Clear();
        if (macros == null) return;
        for (var page = 0; page < 2; page++)
        {
            var list = page == 0 ? macros->Individual : macros->Shared;
            for (var i = 0; i < Math.Min(Count, list.Length); ++i)
            {
                ref var macro = ref list[i];
                if (Dedicated(ref macro))
                {
                    var key = page * Count + i;
                    matches[key] = true;
                    if (Existing == -1) Existing = key;
                }
                else if (page == 0 && Empty == -1 && Blank(ref macro)) Empty = i;
            }
        }
    }

    // Hotbar macro IDs use the low byte for the zero-based index and
    // the next byte for the individual/shared macro page.
    internal bool Filter(RaptureHotbarModule* module, HotbarSlot* slot, HotbarUIIntermediate* output, bool tactical)
    {
        if (Existing < 0 || module == null || !module->ModuleReady || slot == null || output == null ||
            slot->CommandType != HotbarSlotType.Macro || slot->UsesGeneralDragDropType) return false;
        var page = (int)(slot->CommandId >> 8);
        var i = (int)(slot->CommandId & 255);
        if (page > 1 || i >= Count || !matches[page * Count + i]) return false;

        // Exclude scratch slots, the macro palette, pet hotbars and duty actions.
        var bars = module->Hotbars;
        var offset = (byte*)slot - (byte*)bars[0].GetHotbarSlot(0);
        if (offset < 0 || offset >= (long)bars.Length * sizeof(Hotbar)) return false;
        var bar = (int)(offset / sizeof(Hotbar));
        var local = (int)(offset % sizeof(Hotbar));
        if (local % sizeof(HotbarSlot) != 0 || local / sizeof(HotbarSlot) >= (bar < 10 ? 12 : 16)) return false;
        output->IconId = tactical ? TacticalIcon : OriginalIcon;
        return true;
    }
}
