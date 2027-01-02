using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Strike = LocalToolkit.CombatRangePolicy.Strike;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

// Resolution and distance probes stay independent of action execution. This never
// runs a combo, chooses a target or makes an action request.
internal static unsafe class CombatNextStrike
{
    internal static Strike Read(IDataManager data, uint action, byte level)
    {
        if (action is <= 8 or >= 1_000_000 || data.GetExcelSheet<LuminaAction>().GetRowOrDefault(action) is not
            { IsPvP: false, CanTargetHostile: true, CanTargetSelf: false, TargetArea: false } row ||
            row.ClassJobLevel > level || row.ActionCategory.RowId is not (2 or 3) && action is not (2258 or 2265 or 2271))
            return default;
        var reach = ActionManager.GetActionRange(action);
        if (!(reach > 0) && row.Range > 0) reach = row.Range;
        return reach is > 0 and <= 30 ? new(action, reach) : default;
    }

    internal static Strike DistanceProbe(IDataManager data, uint job, byte level, uint last, out string source)
    {
        var previous = Read(data, last, level);
        if (previous.Known && CombatRangePolicy.ReturnAction(job, last) == 0)
        {
            source = "同目标近期战技或魔法";
            return previous;
        }
        source = "职业主循环";
        return Read(data, CombatRangePolicy.Primary(job), level);
    }

    internal static Strike Resolve(IDataManager data, WrathTankTargetAdapter? wrath, IPlayerCharacter player,
        uint zone, ulong target, long now, uint lastAction)
    {
        if (wrath == null) return default;
        var job = player.ClassJob.RowId;
        var (button, resolved) = wrath.NextStrike(now, target, player.GameObjectId, zone, job);
        var next = Read(data, resolved, player.Level);
        if (next.Known && CombatRangePolicy.ReturnAction(job, next.Id) == 0) return next;
        var normal = button == resolved ? next : Read(data, button, player.Level);
        var restore = CombatRangePolicy.ReturnAction(job, resolved);
        if (restore == 0) restore = CombatRangePolicy.ReturnAction(job, button);
        if (restore == 0 && !normal.Known) restore = CombatRangePolicy.ReturnAction(job, lastAction);
        return CombatRangePolicy.Choose(job, normal, next, Read(data, restore, player.Level));
    }
}
