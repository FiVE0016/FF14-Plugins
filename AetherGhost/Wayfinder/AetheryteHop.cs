using System.Numerics;
using TownRow = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentTelepotTownData.AetheryteEntry;
using Shard = Wayfinder.AetheryteTravel.Shard;

namespace Wayfinder;

// Map coordinates rank routes. Only the current town menu can supply an index.
internal readonly record struct AetheryteHop(uint From, uint To, ushort Area)
{
    internal static AetheryteHop? Best(ReadOnlySpan<Shard> sources, ReadOnlySpan<Shard> destinations,
        ushort here, ushort area, Vector3 player, Vector3 target)
    {
        if (here == 0 || area == 0 || !float.IsFinite(player.LengthSquared()) ||
            !float.IsFinite(target.LengthSquared())) return null;
        var a = new Vector2(player.X, player.Z);
        var b = new Vector2(target.X, target.Z);
        var cost = here == area ? Vector2.Distance(a, b) : float.PositiveInfinity;
        AetheryteHop? best = null;
        foreach (var source in sources)
        foreach (var dest in destinations)
        {
            if (source.Group == 0 || source.Id == 0 || dest.Id == 0 ||
                source.Group != dest.Group || source.Id == dest.Id) continue;
            var via = Vector2.Distance(a, source.Point) + 18 + Vector2.Distance(dest.Point, b);
            if (!float.IsFinite(via) || via >= cost) continue;
            cost = via;
            best = new(source.Id, dest.Id, area);
        }
        return best;
    }

    // CurrentAetheryte is the source row, not an aetheryte ID. The separate
    // row display flag can be absent or set on a different destination.
    internal int Index(ReadOnlySpan<TownRow> entries, int current, ushort origin, out bool source, out string reason)
    {
        source = false;
        reason = "列表或起终点无效";
        if (entries.Length is < 1 or > 64 || From == 0 || To == 0 || From == To || origin == 0 || Area == 0)
            return -1;
        reason = "当前站行号越界";
        if ((uint)current >= (uint)entries.Length) return -1;
        reason = "当前站编号或来源区域不符";
        if (entries[current].AetheryteId != From || entries[current].TerritoryTypeId != origin) return -1;
        reason = "来源站重复";
        for (var i = 0; i < entries.Length; i++)
            if (i != current && entries[i].AetheryteId == From) return -1;
        source = true;
        var result = -1;
        for (var i = 0; i < entries.Length; i++)
        {
            ref readonly var node = ref entries[i];
            if (node.AetheryteId != To) continue;
            if (result != -1) { reason = "目标站重复"; return -1; }
            if (node.TerritoryTypeId != Area) { reason = "目标站区域不符"; return -1; }
            if (node.IsLocked || node.IsUnusable) { reason = "目标站锁定或不可用"; return -1; }
            result = i;
        }
        reason = result < 0 ? "列表缺少目标站" : "";
        return result;
    }
}

internal enum TownAction { Wait, Submit, Reopen, Stop }

// One trip owns at most one open list and one replacement. Store IDs and
// order only, never retain live entries across framework updates.
internal sealed class TownSelection
{
    private (uint Id, nint Address) window;
    private readonly uint[] order = new uint[64];
    private int length, from, to;
    private long since, last, ownedSince;
    private bool manual;
    internal bool Submitted { get; private set; }
    internal bool Reopened { get; private set; }
    internal bool Bound => window.Id != 0;

    internal void Interrupt(bool userInput = false)
    {
        length = 0;
        manual |= userInput;
    }

    internal TownAction Inspect(AetheryteHop hop, ushort origin, uint addon, nint address,
        ReadOnlySpan<TownRow> rows, int current, long now, bool allowReopen, out int index, out string reason)
    {
        index = -1;
        reason = "窗口归属变化";
        if (Submitted || addon == 0 || address == 0 || Bound && window != (addon, address)) return TownAction.Stop;
        if (!Bound)
        {
            window = (addon, address);
            ownedSince = now;
        }
        index = hop.Index(rows, current, origin, out var source, out reason);
        if (index < 0)
        {
            Interrupt();
            if (!source) ownedSince = now;
            if (source && allowReopen && !manual && !Reopened && now - ownedSince >= 2000)
            {
                Reopened = true;
                window = default;
                return TownAction.Reopen;
            }
            return TownAction.Wait;
        }
        bool stable = length == rows.Length && from == current && to == index && now - last <= 1000;
        for (int i = 0; i < rows.Length; i++)
        {
            stable &= order[i] == rows[i].AetheryteId;
            order[i] = rows[i].AetheryteId;
        }
        last = now;
        if (!stable)
        {
            length = rows.Length;
            from = current;
            to = index;
            since = now;
        }
        if (now - since < 250) { reason = "等待列表行序稳定"; return TownAction.Wait; }
        // Claim before native dispatch. A synchronous callback cannot submit twice.
        Submitted = true;
        return TownAction.Submit;
    }
}
