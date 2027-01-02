using FFXIVClientStructs.FFXIV.Client.Game;

namespace LocalToolkit;

// Only actual sends initiated here use this helper. Forwarded player casts,
// wrappers for external rotations and native queue replays keep their origin.
internal static unsafe class OwnedGameAction
{
    internal static bool Submit(ActionManager* manager,ActionType kind,uint id,ulong target,uint extra=0)
    {
        using var send=PluginActionScope.Enter((uint)kind,id);
        return manager->UseAction(kind,id,target,extra);
    }

    internal static bool Location(ActionManager* manager,uint id,ulong target,System.Numerics.Vector3* point)
    {
        using var send=PluginActionScope.Enter((uint)ActionType.Action,id);
        return manager->UseActionLocation(ActionType.Action,id,target,point,0,0);
    }
}
